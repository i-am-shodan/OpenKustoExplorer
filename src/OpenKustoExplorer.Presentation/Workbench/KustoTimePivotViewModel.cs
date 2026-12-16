using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Owns generic-event timeline slicing and selection over an immutable query result.
/// </summary>
public sealed class KustoTimePivotViewModel : ObservableObject
{
    private const int RowsPerPage = 100;
    private const int MaximumDefaultGroupCount = 12;
    private readonly KustoResultTable table;
    private readonly double[] columnWidths;
    private readonly ObservableCollection<string> slices = [];
    private readonly HashSet<string> expanded = new(StringComparer.Ordinal) { "root" };
    private readonly List<PivotSelection> selections = [];
    private PivotEvent[] events;
    private CancellationTokenSource? refreshSource;
    private IReadOnlyList<KustoTimePivotRowViewModel> visibleRows;
    private IReadOnlyList<KustoChartAxisTickViewModel> axisTicks = [];
    private IReadOnlyList<KustoResultRowViewModel> rows = [];
    private IReadOnlyList<int> filteredRowOrdinals = [];
    private string startTimeColumn;
    private string? endTimeColumn;
    private string? selectedDimension;
    private string? selectedSlice;
    private bool useEndTime;
    private bool isAdditiveSelection;
    private bool resetDomain;
    private bool resetSelection;
    private double fullMinimum;
    private double fullMaximum;
    private int page;
    private int revision;
    private int refreshVersion;
    private int binCount = 16;

    private KustoTimePivotViewModel(KustoResultTable table, KustoVisualization visualization)
    {
        this.table = table;
        TimeColumns = Array.AsReadOnly(table.Columns.Where(KustoVisualizationRoleResolver.IsDateTime).Select(column => column.Name).ToArray());
        int startIndex = KustoVisualizationRoleResolver.Resolve(table.Columns, visualization).XColumnIndex;
        startTimeColumn = table.Columns[startIndex].Name;
        endTimeColumn = FindDefaultEndColumn(TimeColumns, startTimeColumn);
        AvailableDimensions = Array.AsReadOnly(table.Columns
            .Where(column => KustoVisualizationRoleResolver.IsDimension(column) || KustoVisualizationRoleResolver.IsNumeric(column))
            .Select(column => column.Name).ToArray());
        foreach (string name in visualization.SeriesColumns.Where(name => AvailableDimensions.Contains(name, StringComparer.Ordinal)))
        {
            slices.Add(name);
        }

        if (slices.Count == 0 && FindDefaultSlice(table, slices) is string defaultSlice)
        {
            slices.Add(defaultSlice);
        }

        selectedSlice = slices.Count > 0 ? slices[0] : null;
        selectedDimension = FindDefaultSlice(table, slices)
            ?? AvailableDimensions.FirstOrDefault(name => !slices.Contains(name))
            ?? (AvailableDimensions.Count > 0 ? AvailableDimensions[0] : null);
        ActiveSlices = new ReadOnlyObservableCollection<string>(slices);
        Columns = KustoResultColumnViewModel.CreateForTable(table);
        columnWidths = Columns.Select(column => column.DisplayWidth).ToArray();
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        AddSliceCommand = new RelayCommand(() => AddSlice(SelectedDimension), () => SelectedDimension is not null && !slices.Contains(SelectedDimension));
        RemoveSliceCommand = new RelayCommand(() => RemoveSlice(SelectedSlice), () => SelectedSlice is not null);
        MoveSliceUpCommand = new RelayCommand(() => MoveSlice(SelectedSlice, -1), () => SelectedSlice is not null && slices.IndexOf(SelectedSlice) > 0);
        MoveSliceDownCommand = new RelayCommand(() => MoveSlice(SelectedSlice, 1), () => SelectedSlice is not null && slices.IndexOf(SelectedSlice) < slices.Count - 1);
        ClearSelectionCommand = new RelayCommand(ClearSelection);
        ZoomInCommand = new RelayCommand(() => Zoom(0.5));
        ZoomOutCommand = new RelayCommand(() => Zoom(2));
        PanLeftCommand = new RelayCommand(() => Pan(-0.5));
        PanRightCommand = new RelayCommand(() => Pan(0.5));
        ResetViewCommand = new RelayCommand(ResetView);
        PreviousPageCommand = new RelayCommand(() => ChangePage(-1), () => page > 0);
        NextPageCommand = new RelayCommand(() => ChangePage(1), () => (page + 1) * RowsPerPage < FilteredRowOrdinals.Count);
        events = ReadEvents(startTimeColumn, endTimeColumn, false, CancellationToken.None);
        ResetTimeDomain();
        visibleRows = BuildVisibleRows(events, slices.ToArray(), expanded, CancellationToken.None);
        RebuildLinkedRows();
    }

    /// <summary>Gets the available timestamp roles.</summary>
    public IReadOnlyList<string> TimeColumns { get; }

    /// <summary>Gets scalar columns that can be used as slice levels.</summary>
    public IReadOnlyList<string> AvailableDimensions { get; }

    /// <summary>Gets the active ordered slice levels.</summary>
    public ReadOnlyObservableCollection<string> ActiveSlices { get; }

    /// <summary>Gets the currently visible flattened group rows.</summary>
    public IReadOnlyList<KustoTimePivotRowViewModel> VisibleRows => visibleRows;

    /// <summary>Gets the original result columns.</summary>
    public IReadOnlyList<KustoResultColumnViewModel> Columns { get; }

    /// <summary>Gets one page of matching result rows, with original row ordinals.</summary>
    public IReadOnlyList<KustoResultRowViewModel> Rows => rows;

    /// <summary>Gets all selected original row ordinals, independently of the displayed page.</summary>
    public IReadOnlyList<int> FilteredRowOrdinals => filteredRowOrdinals;

    /// <summary>Gets the number of plottable events for the selected time role.</summary>
    public int EventCount => events.Length;

    /// <summary>Gets the number of rows without a valid selected timestamp.</summary>
    public int InvalidTimeCount => table.Rows.Count - events.Length;

    /// <summary>Gets the raw table's horizontal extent.</summary>
    public double MinimumTableWidth => columnWidths.Sum();

    /// <summary>Gets the current visible time range minimum in Unix milliseconds.</summary>
    public double WindowMinimum { get; private set; }

    /// <summary>Gets the current visible time range maximum in Unix milliseconds.</summary>
    public double WindowMaximum { get; private set; }

    /// <summary>Gets the number of viewport-bounded time bins.</summary>
    public int BinCount => binCount;

    /// <summary>Gets the revision used to invalidate visible timeline rows.</summary>
    public int Revision => revision;

    /// <summary>Gets a concise selected-event and invalid-time count.</summary>
    public string SelectionText => $"{FilteredRowOrdinals.Count:N0} / {EventCount:N0} events"
        + (InvalidTimeCount > 0 ? $" | {InvalidTimeCount:N0} invalid timestamps" : string.Empty);

    /// <summary>Gets the current raw-result page.</summary>
    public string PageText => $"{page + 1:N0} / {Math.Max(1, (FilteredRowOrdinals.Count + RowsPerPage - 1) / RowsPerPage):N0}";

    /// <summary>Gets five readable tick labels for the visible time window.</summary>
    public IReadOnlyList<KustoChartAxisTickViewModel> AxisTicks => axisTicks;

    /// <summary>Gets or sets the start timestamp column.</summary>
    public string StartTimeColumn
    {
        get
        {
            return startTimeColumn;
        }

        set
        {
            if (TimeColumns.Contains(value, StringComparer.Ordinal) && SetProperty(ref startTimeColumn, value))
            {
                QueueRefresh(true, true);
            }
        }
    }

    /// <summary>Gets or sets the optional end timestamp column.</summary>
    public string? EndTimeColumn
    {
        get
        {
            return endTimeColumn;
        }

        set
        {
            if ((value is null || TimeColumns.Contains(value, StringComparer.Ordinal)) && SetProperty(ref endTimeColumn, value))
            {
                OnPropertyChanged(nameof(HasEndTime));
                if (value is null)
                {
                    useEndTime = false;
                    OnPropertyChanged(nameof(UseEndTime));
                }

                QueueRefresh(true, true);
            }
        }
    }

    /// <summary>Gets a value indicating whether an end timestamp role is available.</summary>
    public bool HasEndTime => EndTimeColumn is not null;

    /// <summary>Gets or sets a value indicating whether events are anchored to their valid end timestamp.</summary>
    public bool UseEndTime
    {
        get
        {
            return useEndTime;
        }

        set
        {
            if ((!value || HasEndTime) && SetProperty(ref useEndTime, value))
            {
                QueueRefresh(true, true);
            }
        }
    }

    /// <summary>Gets or sets the dimension chosen for the next slice level.</summary>
    public string? SelectedDimension
    {
        get
        {
            return selectedDimension;
        }

        set
        {
            if (SetProperty(ref selectedDimension, value))
            {
                AddSliceCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets or sets the slice chosen for removal or reordering.</summary>
    public string? SelectedSlice
    {
        get
        {
            return selectedSlice;
        }

        set
        {
            if (SetProperty(ref selectedSlice, value))
            {
                NotifySliceCommands();
            }
        }
    }

    /// <summary>Gets or sets a value indicating whether subsequent group/bin selections are additive.</summary>
    public bool IsAdditiveSelection
    {
        get => isAdditiveSelection;
        set => SetProperty(ref isAdditiveSelection, value);
    }

    /// <summary>Gets the cancellable group projection command.</summary>
    public IAsyncRelayCommand RefreshCommand { get; }

    /// <summary>Gets the command that adds the chosen slice.</summary>
    public IRelayCommand AddSliceCommand { get; }

    /// <summary>Gets the command that removes the chosen slice.</summary>
    public IRelayCommand RemoveSliceCommand { get; }

    /// <summary>Gets the command that moves the chosen slice earlier.</summary>
    public IRelayCommand MoveSliceUpCommand { get; }

    /// <summary>Gets the command that moves the chosen slice later.</summary>
    public IRelayCommand MoveSliceDownCommand { get; }

    /// <summary>Gets the command that clears group and time-bin selection.</summary>
    public IRelayCommand ClearSelectionCommand { get; }

    /// <summary>Gets the command that narrows the visible time window.</summary>
    public IRelayCommand ZoomInCommand { get; }

    /// <summary>Gets the command that expands the visible time window.</summary>
    public IRelayCommand ZoomOutCommand { get; }

    /// <summary>Gets the command that pans to earlier events.</summary>
    public IRelayCommand PanLeftCommand { get; }

    /// <summary>Gets the command that pans to later events.</summary>
    public IRelayCommand PanRightCommand { get; }

    /// <summary>Gets the command that restores the complete time range.</summary>
    public IRelayCommand ResetViewCommand { get; }

    /// <summary>Gets the command that opens the preceding raw-result page.</summary>
    public IRelayCommand PreviousPageCommand { get; }

    /// <summary>Gets the command that opens the next raw-result page.</summary>
    public IRelayCommand NextPageCommand { get; }

    /// <summary>Creates a generic-event pivot without requiring numeric result columns.</summary>
    /// <param name="table">The immutable original result.</param>
    /// <param name="visualization">The requested timepivot roles.</param>
    /// <param name="viewModel">The pivot, when the data contains valid event times.</param>
    /// <param name="message">The creation or incompatibility message.</param>
    /// <returns>Whether an interactive pivot could be created.</returns>
    public static bool TryCreate(KustoResultTable table, KustoVisualization visualization, out KustoTimePivotViewModel? viewModel, out string message)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(visualization);
        viewModel = null;
        message = KustoVisualizationRoleResolver.GetUnavailableReason(table.Columns, visualization) ?? string.Empty;
        if (message.Length > 0)
        {
            return false;
        }

        KustoTimePivotViewModel candidate = new(table, visualization);
        if (candidate.EventCount == 0)
        {
            message = "Time pivot requires at least one valid datetime event.";
            return false;
        }

        viewModel = candidate;
        message = $"Rendered time pivot with {candidate.EventCount:N0} events";
        return true;
    }

    /// <summary>Adds a scalar column as a nested slice level.</summary>
    /// <param name="columnName">The original column name.</param>
    public void AddSlice(string? columnName)
    {
        if (columnName is not null && AvailableDimensions.Contains(columnName, StringComparer.Ordinal) && !slices.Contains(columnName))
        {
            slices.Add(columnName);
            SelectedSlice = columnName;
            NotifySliceCommands();
            QueueRefresh(false, true);
        }
    }

    /// <summary>Removes an existing slice level.</summary>
    /// <param name="columnName">The original column name.</param>
    public void RemoveSlice(string? columnName)
    {
        if (columnName is not null && slices.Remove(columnName))
        {
            SelectedSlice = slices.Count > 0 ? slices[0] : null;
            NotifySliceCommands();
            QueueRefresh(false, true);
        }
    }

    /// <summary>Moves an existing slice level.</summary>
    /// <param name="columnName">The original column name.</param>
    /// <param name="offset">The number of positions to move.</param>
    public void MoveSlice(string? columnName, int offset)
    {
        int index = columnName is null ? -1 : slices.IndexOf(columnName);
        int destination = index + offset;
        if (index >= 0 && destination >= 0 && destination < slices.Count)
        {
            slices.Move(index, destination);
            NotifySliceCommands();
            QueueRefresh(false, true);
        }
    }

    /// <summary>Sets a bounded bin count based on the actual timeline viewport.</summary>
    /// <param name="width">The available timeline width.</param>
    public void SetViewportWidth(double width)
    {
        if (double.IsFinite(width) && width > 0)
        {
            int count = Math.Clamp((int)(width / 24), 4, 96);
            if (count != binCount)
            {
                binCount = count;
                OnPropertyChanged(nameof(BinCount));
                InvalidateTimeline();
            }
        }
    }

    /// <summary>Counts events only for one realized row and the bounded visible bins.</summary>
    /// <param name="row">The displayed event group.</param>
    /// <returns>The event count per bin.</returns>
    public int[] GetBinCounts(KustoTimePivotRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        int[] counts = new int[BinCount];
        foreach (int eventIndex in row.EventIndexes.Where(index => index < events.Length))
        {
            double timestamp = events[eventIndex].Timestamp;
            if (timestamp >= WindowMinimum && timestamp <= WindowMaximum)
            {
                int bin = Math.Clamp((int)((timestamp - WindowMinimum) / (WindowMaximum - WindowMinimum) * BinCount), 0, BinCount - 1);
                counts[bin]++;
            }
        }

        return counts;
    }

    /// <summary>Selects all original events in one group.</summary>
    /// <param name="row">The event group.</param>
    /// <param name="additive">Whether to toggle this group in the existing selection.</param>
    public void SelectGroup(KustoTimePivotRowViewModel row, bool additive = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        Select(new PivotSelection(row.Key, row.EventIndexes, null, null), additive);
    }

    /// <summary>Selects one group's time bin, preserving original row ordinals.</summary>
    /// <param name="row">The event group.</param>
    /// <param name="bin">The zero-based visible time bin.</param>
    /// <param name="additive">Whether to toggle the bin in the existing selection.</param>
    public void SelectBin(KustoTimePivotRowViewModel row, int bin, bool additive = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentOutOfRangeException.ThrowIfNegative(bin);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(bin, BinCount);
        double width = (WindowMaximum - WindowMinimum) / BinCount;
        Select(new PivotSelection(row.Key, row.EventIndexes, WindowMinimum + (bin * width), WindowMinimum + ((bin + 1) * width), bin == BinCount - 1), additive);
    }

    /// <summary>Checks whether a visible bin is part of the current selection.</summary>
    /// <param name="row">The event group.</param>
    /// <param name="bin">The visible time bin.</param>
    /// <returns>Whether the group or bin is selected.</returns>
    public bool IsBinSelected(KustoTimePivotRowViewModel row, int bin)
    {
        double width = (WindowMaximum - WindowMinimum) / BinCount;
        double start = WindowMinimum + (bin * width);
        double end = start + width;
        return selections.Any(selection => selection.Key == row.Key
            && (selection.Start is null || (selection.Start < end && selection.End > start)));
    }

    private static string? FindDefaultEndColumn(IReadOnlyList<string> columns, string startColumn)
    {
        foreach (string preferred in new[] { "EndTime", "LastConnection", "EndTimestamp" })
        {
            string? matching = columns.FirstOrDefault(name => name != startColumn
                && string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase));
            if (matching is not null)
            {
                return matching;
            }
        }

        return columns.FirstOrDefault(name => name != startColumn);
    }

    private static string? FindDefaultSlice(KustoResultTable table, ObservableCollection<string> excludedSlices)
    {
        string? selected = null;
        int smallestGroupCount = MaximumDefaultGroupCount + 1;
        for (int index = 0; index < table.Columns.Count; index++)
        {
            KustoResultColumn column = table.Columns[index];
            if (!KustoVisualizationRoleResolver.IsDimension(column) || excludedSlices.Contains(column.Name))
            {
                continue;
            }

            int groupCount = table.Rows.Where(row => index < row.ResultValues.Count)
                .Select(row => row.ResultValues[index])
                .Where(value => !value.IsNull && !string.IsNullOrWhiteSpace(value.DisplayText))
                .Select(value => value.RawJson ?? value.DisplayText)
                .Distinct(StringComparer.Ordinal)
                .Take(MaximumDefaultGroupCount + 1)
                .Count();
            if (groupCount > 1 && groupCount < smallestGroupCount)
            {
                smallestGroupCount = groupCount;
                selected = column.Name;
            }
        }

        return selected;
    }

    private static string GetGroupKey(KustoResultValue value) => value.IsNull ? "null" : "value:" + (value.RawJson ?? value.DisplayText);

    private static bool TryTimestamp(KustoResultRow row, int column, out double timestamp)
    {
        timestamp = 0;
        if (column < 0 || column >= row.Values.Count || row.ResultValues[column].IsNull
            || !DateTimeOffset.TryParse(row.Values[column], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset value))
        {
            return false;
        }

        timestamp = value.ToUnixTimeMilliseconds();
        return true;
    }

    private PivotEvent[] ReadEvents(string startName, string? endName, bool endMode, CancellationToken cancellationToken)
    {
        int startIndex = FindColumn(startName);
        int endIndex = endName is null ? -1 : FindColumn(endName);
        List<PivotEvent> result = [];
        for (int index = 0; index < table.Rows.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KustoResultRow row = table.Rows[index];
            if (!TryTimestamp(row, startIndex, out double start))
            {
                continue;
            }

            double timestamp = start;
            if (endMode && (!TryTimestamp(row, endIndex, out timestamp) || timestamp < start))
            {
                continue;
            }

            result.Add(new PivotEvent(index, timestamp));
        }

        return result.ToArray();
    }

    private int FindColumn(string name) => Enumerable.Range(0, table.Columns.Count)
        .First(index => string.Equals(table.Columns[index].Name, name, StringComparison.Ordinal));

    private ReadOnlyCollection<KustoTimePivotRowViewModel> BuildVisibleRows(
        PivotEvent[] source,
        string[] levels,
        HashSet<string> expandedKeys,
        CancellationToken cancellationToken)
    {
        List<KustoTimePivotRowViewModel> result = [];
        AddGroup("root", "All events", 0, Enumerable.Range(0, source.Length).ToArray());
        return result.AsReadOnly();

        void AddGroup(string key, string label, int depth, int[] indexes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool hasChildren = depth < levels.Length && indexes.Length > 0;
            bool isExpanded = expandedKeys.Contains(key);
            result.Add(new KustoTimePivotRowViewModel(key, label, depth, indexes, hasChildren, isExpanded, ToggleGroup, SelectRow));
            if (!hasChildren || !isExpanded)
            {
                return;
            }

            int column = FindColumn(levels[depth]);
            foreach (IGrouping<string, int> group in indexes.GroupBy(index => GetGroupKey(table.Rows[source[index].RowIndex].ResultValues[column]), StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                KustoResultValue value = table.Rows[source[group.First()].RowIndex].ResultValues[column];
                string childKey = key + "/" + levels[depth].Length.ToString(CultureInfo.InvariantCulture) + ":" + levels[depth]
                    + group.Key.Length.ToString(CultureInfo.InvariantCulture) + ":" + group.Key;
                AddGroup(childKey, value.IsNull ? "(null)" : value.DisplayText, depth + 1, group.ToArray());
            }
        }
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (refreshSource is not null)
        {
            await refreshSource.CancelAsync();
        }

        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        refreshSource = source;
        int version = ++refreshVersion;
        string startName = StartTimeColumn;
        string? endName = EndTimeColumn;
        bool endMode = UseEndTime;
        string[] levels = slices.ToArray();
        HashSet<string> expandedKeys = new(expanded, StringComparer.Ordinal);
        try
        {
            PivotEvent[] projected = await Task.Run(() => ReadEvents(startName, endName, endMode, source.Token), source.Token);
            ReadOnlyCollection<KustoTimePivotRowViewModel> groups = await Task.Run(() => BuildVisibleRows(projected, levels, expandedKeys, source.Token), source.Token);
            if (version != refreshVersion || source.IsCancellationRequested)
            {
                return;
            }

            events = projected;
            visibleRows = groups;
            if (resetDomain)
            {
                ResetTimeDomain();
            }

            if (resetSelection)
            {
                selections.Clear();
            }

            resetDomain = false;
            resetSelection = false;
            OnPropertyChanged(nameof(VisibleRows));
            RebuildLinkedRows();
            InvalidateTimeline();
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(refreshSource, source))
            {
                refreshSource = null;
            }
        }
    }

    private void QueueRefresh(bool timeChanged, bool selectionChanged)
    {
        resetDomain |= timeChanged;
        resetSelection |= selectionChanged;
        RefreshCommand.Execute(null);
    }

    private void ToggleGroup(KustoTimePivotRowViewModel row)
    {
        if (!expanded.Add(row.Key))
        {
            expanded.Remove(row.Key);
        }

        QueueRefresh(false, false);
    }

    private void SelectRow(KustoTimePivotRowViewModel row) => SelectGroup(row, IsAdditiveSelection);

    private void Select(PivotSelection selection, bool additive)
    {
        if (!additive)
        {
            selections.Clear();
        }

        int existing = selections.FindIndex(item => item.Key == selection.Key && Nullable.Equals(item.Start, selection.Start) && Nullable.Equals(item.End, selection.End));
        if (existing >= 0)
        {
            selections.RemoveAt(existing);
        }
        else
        {
            selections.Add(selection);
        }

        RebuildLinkedRows();
        InvalidateTimeline();
    }

    private void ClearSelection()
    {
        selections.Clear();
        RebuildLinkedRows();
        InvalidateTimeline();
    }

    private void RebuildLinkedRows()
    {
        IEnumerable<int> selected = selections.Count == 0
            ? events.Select(item => item.RowIndex)
            : selections.SelectMany(GetSelectionRows).Distinct().Order();
        filteredRowOrdinals = Array.AsReadOnly(selected.ToArray());
        page = 0;
        OnPropertyChanged(nameof(FilteredRowOrdinals));
        OnPropertyChanged(nameof(EventCount));
        OnPropertyChanged(nameof(InvalidTimeCount));
        OnPropertyChanged(nameof(SelectionText));
        ProjectPage();
    }

    private IEnumerable<int> GetSelectionRows(PivotSelection selection)
    {
        foreach (int index in selection.EventIndexes.Where(index => index < events.Length))
        {
            PivotEvent item = events[index];
            if (selection.Start is null || (item.Timestamp >= selection.Start
                && (item.Timestamp < selection.End || (selection.IncludesEnd && item.Timestamp.Equals(selection.End)))))
            {
                yield return item.RowIndex;
            }
        }
    }

    private void ProjectPage()
    {
        rows = Array.AsReadOnly(FilteredRowOrdinals.Skip(page * RowsPerPage).Take(RowsPerPage)
            .Select(index => new KustoResultRowViewModel(table.Rows[index], index, table.Columns, columnWidths)).ToArray());
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(PageText));
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
    }

    private void ChangePage(int offset)
    {
        page = Math.Clamp(page + offset, 0, Math.Max(0, (FilteredRowOrdinals.Count - 1) / RowsPerPage));
        ProjectPage();
    }

    private void ResetTimeDomain()
    {
        fullMinimum = events.Length > 0 ? events.Min(item => item.Timestamp) : 0;
        fullMaximum = events.Length > 0 ? events.Max(item => item.Timestamp) : 1;
        if (Math.Abs(fullMaximum - fullMinimum) < 1)
        {
            fullMinimum = Math.Max(DateTimeOffset.MinValue.ToUnixTimeMilliseconds(), fullMinimum - 30_000);
            fullMaximum = Math.Min(DateTimeOffset.MaxValue.ToUnixTimeMilliseconds(), fullMaximum + 30_000);
        }

        WindowMinimum = fullMinimum;
        WindowMaximum = fullMaximum;
        UpdateAxisTicks();
    }

    private void ResetView()
    {
        WindowMinimum = fullMinimum;
        WindowMaximum = fullMaximum;
        ClearSelection();
    }

    private void Zoom(double factor)
    {
        double center = (WindowMinimum + WindowMaximum) / 2;
        double span = Math.Clamp((WindowMaximum - WindowMinimum) * factor, Math.Max(1, (fullMaximum - fullMinimum) / 10_000), fullMaximum - fullMinimum);
        WindowMinimum = Math.Clamp(center - (span / 2), fullMinimum, fullMaximum - span);
        WindowMaximum = WindowMinimum + span;
        InvalidateTimeline();
    }

    private void Pan(double factor)
    {
        double span = WindowMaximum - WindowMinimum;
        WindowMinimum = Math.Clamp(WindowMinimum + (span * factor), fullMinimum, fullMaximum - span);
        WindowMaximum = WindowMinimum + span;
        InvalidateTimeline();
    }

    private void InvalidateTimeline()
    {
        UpdateAxisTicks();
        revision++;
        OnPropertyChanged(nameof(Revision));
        OnPropertyChanged(nameof(WindowMinimum));
        OnPropertyChanged(nameof(WindowMaximum));
        OnPropertyChanged(nameof(AxisTicks));
    }

    private void UpdateAxisTicks()
    {
        string format = WindowMaximum - WindowMinimum >= TimeSpan.FromDays(1).TotalMilliseconds ? "MMM d HH:mm" : "HH:mm:ss";
        axisTicks = Enumerable.Range(0, 5).Select(index =>
        {
            double position = index / 4d;
            double value = WindowMinimum + ((WindowMaximum - WindowMinimum) * position);
            return new KustoChartAxisTickViewModel(position, DateTimeOffset.FromUnixTimeMilliseconds((long)value).ToString(format, CultureInfo.InvariantCulture));
        }).ToArray();
    }

    private void NotifySliceCommands()
    {
        AddSliceCommand.NotifyCanExecuteChanged();
        RemoveSliceCommand.NotifyCanExecuteChanged();
        MoveSliceUpCommand.NotifyCanExecuteChanged();
        MoveSliceDownCommand.NotifyCanExecuteChanged();
    }

    private sealed record PivotEvent(int RowIndex, double Timestamp);

    private sealed record PivotSelection(string Key, int[] EventIndexes, double? Start, double? End, bool IncludesEnd = false);
}
