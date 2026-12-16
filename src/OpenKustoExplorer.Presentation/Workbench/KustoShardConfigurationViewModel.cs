using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Edits and validates one bounded typed sharded-query request.
/// </summary>
public sealed class KustoShardConfigurationViewModel : ObservableObject
{
    private const string UtcTextFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private static readonly TimeSpan DefaultLookback = TimeSpan.FromDays(30);

    private readonly TimeProvider timeProvider;
    private bool persistToLocalhost;
    private string destinationDatabaseName = "Scratch";
    private string destinationTableName = "ShardedResults";
    private string endParameterName = string.Empty;
    private string endUtcText = string.Empty;
    private double intervalHours = 1;
    private double maximumConcurrency = 4;
    private double maximumRetryCount = 2;
    private string startParameterName = string.Empty;
    private string startUtcText = string.Empty;
    private bool useTimeDimension;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoShardConfigurationViewModel"/> class.
    /// </summary>
    /// <param name="timeProvider">The clock used for default and quick-selection time ranges.</param>
    public KustoShardConfigurationViewModel(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.timeProvider = timeProvider;
        ValueDimensions = new ObservableCollection<KustoShardValueDimensionViewModel>();
        DateTimeParameterNames = Array.Empty<string>();
        ApplyRecentRangeCommand = new RelayCommand<string>(ApplyRecentRange);
    }

    /// <summary>Gets the command that sets a recent range from an invariant <see cref="TimeSpan"/> such as <c>7.00:00:00</c>.</summary>
    public IRelayCommand<string> ApplyRecentRangeCommand { get; }

    /// <summary>Gets discovered datetime parameter names.</summary>
    public IReadOnlyList<string> DateTimeParameterNames { get; private set; }

    /// <summary>Gets discovered parameters available as typed value dimensions.</summary>
    public ObservableCollection<KustoShardValueDimensionViewModel> ValueDimensions { get; }

    /// <summary>Gets a value indicating whether parameters other than the time boundaries are available.</summary>
    public bool HasValueDimensions => ValueDimensions.Count > 0;

    /// <summary>Gets or sets a value indicating whether half-open time sharding is enabled.</summary>
    public bool UseTimeDimension
    {
        get => useTimeDimension;
        set => SetAndRefresh(ref useTimeDimension, value);
    }

    /// <summary>Gets or sets the inclusive-start datetime parameter.</summary>
    public string StartParameterName
    {
        get => startParameterName;
        set => SetAndRefresh(ref startParameterName, value ?? string.Empty);
    }

    /// <summary>Gets or sets the exclusive-end datetime parameter.</summary>
    public string EndParameterName
    {
        get => endParameterName;
        set => SetAndRefresh(ref endParameterName, value ?? string.Empty);
    }

    /// <summary>Gets or sets the inclusive UTC start as invariant text.</summary>
    public string StartUtcText
    {
        get
        {
            return startUtcText;
        }

        set
        {
            if (SetProperty(ref startUtcText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(StartDate));
                OnPropertyChanged(nameof(StartTime));
                OnPropertyChanged(nameof(PreviewText));
            }
        }
    }

    /// <summary>Gets or sets the exclusive UTC end as invariant text.</summary>
    public string EndUtcText
    {
        get
        {
            return endUtcText;
        }

        set
        {
            if (SetProperty(ref endUtcText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(EndDate));
                OnPropertyChanged(nameof(EndTime));
                OnPropertyChanged(nameof(PreviewText));
            }
        }
    }

    /// <summary>Gets or sets the UTC calendar date of the inclusive start.</summary>
    public DateTime? StartDate
    {
        get => TryParseUtc(StartUtcText)?.UtcDateTime.Date;
        set => StartUtcText = ComposeUtcText(StartUtcText, value, null);
    }

    /// <summary>Gets or sets the UTC time of day of the inclusive start.</summary>
    public TimeSpan? StartTime
    {
        get => TryParseUtc(StartUtcText)?.UtcDateTime.TimeOfDay;
        set => StartUtcText = ComposeUtcText(StartUtcText, null, value);
    }

    /// <summary>Gets or sets the UTC calendar date of the exclusive end.</summary>
    public DateTime? EndDate
    {
        get => TryParseUtc(EndUtcText)?.UtcDateTime.Date;
        set => EndUtcText = ComposeUtcText(EndUtcText, value, null);
    }

    /// <summary>Gets or sets the UTC time of day of the exclusive end.</summary>
    public TimeSpan? EndTime
    {
        get => TryParseUtc(EndUtcText)?.UtcDateTime.TimeOfDay;
        set => EndUtcText = ComposeUtcText(EndUtcText, null, value);
    }

    /// <summary>Gets or sets the maximum duration of a time shard in hours.</summary>
    public double IntervalHours
    {
        get => intervalHours;
        set => SetAndRefresh(ref intervalHours, value);
    }

    /// <summary>Gets or sets the maximum simultaneous ADX requests.</summary>
    public double MaximumConcurrency
    {
        get => maximumConcurrency;
        set => SetAndRefresh(ref maximumConcurrency, value);
    }

    /// <summary>Gets or sets the maximum transient retries per shard.</summary>
    public double MaximumRetryCount
    {
        get => maximumRetryCount;
        set => SetAndRefresh(ref maximumRetryCount, value);
    }

    /// <summary>Gets or sets a value indicating whether the combined result replaces a Localhost table.</summary>
    public bool PersistToLocalhost
    {
        get => persistToLocalhost;
        set => SetAndRefresh(ref persistToLocalhost, value);
    }

    /// <summary>Gets or sets the Localhost destination database.</summary>
    public string DestinationDatabaseName
    {
        get => destinationDatabaseName;
        set => SetAndRefresh(ref destinationDatabaseName, value ?? string.Empty);
    }

    /// <summary>Gets or sets the Localhost destination table.</summary>
    public string DestinationTableName
    {
        get => destinationTableName;
        set => SetAndRefresh(ref destinationTableName, value ?? string.Empty);
    }

    /// <summary>Gets the validated shard count or a concise configuration prompt.</summary>
    public string PreviewText
    {
        get
        {
            try
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{CalculateShardCount():N0} requests");
            }
            catch (Exception exception) when (exception is ArgumentException
                or FormatException
                or InvalidOperationException
                or OverflowException)
            {
                return exception.Message;
            }
        }
    }

    /// <summary>
    /// Resets the editor from source-ordered declared parameters.
    /// </summary>
    /// <param name="parameters">Typed parameters discovered from the selected query.</param>
    /// <param name="localDatabaseName">The preferred Localhost destination database.</param>
    /// <param name="suggestedStartUtc">The optional inferred inclusive start.</param>
    /// <param name="suggestedEndUtc">The optional inferred exclusive end.</param>
    public void Reset(
        IReadOnlyList<KustoDeclaredQueryParameter> parameters,
        string localDatabaseName,
        DateTimeOffset? suggestedStartUtc = null,
        DateTimeOffset? suggestedEndUtc = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentException.ThrowIfNullOrWhiteSpace(localDatabaseName);
        if (suggestedStartUtc.HasValue != suggestedEndUtc.HasValue
            || suggestedStartUtc >= suggestedEndUtc)
        {
            throw new ArgumentException(
                "Suggested shard bounds must contain an inclusive start before an exclusive end.",
                nameof(suggestedStartUtc));
        }

        foreach (KustoShardValueDimensionViewModel dimension in ValueDimensions)
        {
            dimension.PropertyChanged -= OnDimensionPropertyChanged;
        }

        ValueDimensions.Clear();
        DateTimeParameterNames = parameters
            .Where(parameter => string.Equals(parameter.TypeName, "datetime", StringComparison.OrdinalIgnoreCase))
            .Select(parameter => parameter.Name)
            .ToArray();
        OnPropertyChanged(nameof(DateTimeParameterNames));
        StartParameterName = FindPreferredName(DateTimeParameterNames, "start", 0);
        EndParameterName = FindPreferredName(DateTimeParameterNames, "end", 1);
        UseTimeDimension = DateTimeParameterNames.Count >= 2;
        DateTimeOffset endUtc = suggestedEndUtc ?? TruncateToMinute(timeProvider.GetUtcNow());
        DateTimeOffset startUtc = suggestedStartUtc ?? endUtc - DefaultLookback;
        StartUtcText = FormatUtc(startUtc);
        EndUtcText = FormatUtc(endUtc);
        IntervalHours = 1;
        MaximumConcurrency = 4;
        MaximumRetryCount = 2;
        PersistToLocalhost = false;
        DestinationDatabaseName = localDatabaseName;
        DestinationTableName = "ShardedResults";

        bool enableFirstValue = !UseTimeDimension;
        foreach (KustoDeclaredQueryParameter parameter in parameters)
        {
            if (UseTimeDimension && (string.Equals(parameter.Name, StartParameterName, StringComparison.Ordinal)
                || string.Equals(parameter.Name, EndParameterName, StringComparison.Ordinal)))
            {
                continue;
            }

            KustoShardValueDimensionViewModel dimension = new(parameter, enableFirstValue);
            enableFirstValue = false;
            dimension.PropertyChanged += OnDimensionPropertyChanged;
            ValueDimensions.Add(dimension);
        }

        OnPropertyChanged(nameof(HasValueDimensions));
        OnPropertyChanged(nameof(PreviewText));
    }

    /// <summary>
    /// Creates the validated shared request for the selected ADX query.
    /// </summary>
    /// <param name="query">The selected query and target.</param>
    /// <returns>The bounded typed sharded request.</returns>
    public KustoShardedQueryRequest CreateRequest(KustoQueryRequest query)
    {
        ArgumentNullException.ThrowIfNull(query);
        KustoTimeShardDimension? timeDimension = CreateTimeDimension();
        KustoShardDimension[] valueDimensions = ValueDimensions
            .Where(dimension => dimension.IsEnabled)
            .Select(dimension => dimension.CreateDimension())
            .ToArray();
        int concurrency = GetWholeNumber(MaximumConcurrency, 1, 32, "Concurrency");
        int retryCount = GetWholeNumber(MaximumRetryCount, 0, 10, "Retry count");
        return new KustoShardedQueryRequest(
            query,
            timeDimension,
            valueDimensions,
            concurrency,
            retryCount,
            PersistToLocalhost ? DestinationDatabaseName : null,
            PersistToLocalhost ? DestinationTableName : null);
    }

    private static string FindPreferredName(IReadOnlyList<string> names, string fragment, int fallbackIndex)
    {
        return names.FirstOrDefault(name => name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            ?? (names.Count > fallbackIndex ? names[fallbackIndex] : string.Empty);
    }

    private static string FormatUtc(DateTimeOffset value)
    {
        DateTimeOffset utc = value.ToUniversalTime();
        return utc.Ticks % TimeSpan.TicksPerSecond == 0
            ? utc.ToString(UtcTextFormat, CultureInfo.InvariantCulture)
            : utc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset TruncateToMinute(DateTimeOffset value)
    {
        DateTimeOffset utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
    }

    private static DateTimeOffset? TryParseUtc(string value)
    {
        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset parsed)
                ? parsed
                : null;
    }

    private static string ComposeUtcText(string currentText, DateTime? date, TimeSpan? timeOfDay)
    {
        DateTimeOffset? current = TryParseUtc(currentText);
        DateTime day = (date ?? current?.UtcDateTime ?? DateTime.UtcNow).Date;
        TimeSpan time = timeOfDay ?? current?.UtcDateTime.TimeOfDay ?? TimeSpan.Zero;
        if (date is null && timeOfDay is null)
        {
            return currentText;
        }

        return FormatUtc(new DateTimeOffset(DateTime.SpecifyKind(day + time, DateTimeKind.Utc)));
    }

    private static int GetWholeNumber(double value, int minimum, int maximum, string description)
    {
        if (!double.IsInteger(value) || value < minimum || value > maximum)
        {
            throw new ArgumentException(
                $"{description} must be a whole number from {minimum} to {maximum}.",
                nameof(value));
        }

        return (int)value;
    }

    private static DateTimeOffset ParseUtc(string value, string description)
    {
        if (!DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            throw new FormatException($"{description} must be an ISO-8601 timestamp.");
        }

        return parsed;
    }

    private long CalculateShardCount()
    {
        long count = 1;
        if (UseTimeDimension)
        {
            KustoTimeShardDimension time = CreateTimeDimension()
                ?? throw new InvalidOperationException("Time dimension is unavailable.");
            count = ((time.EndUtc - time.StartUtc).Ticks + time.Interval.Ticks - 1) / time.Interval.Ticks;
        }

        foreach (KustoShardValueDimensionViewModel dimension in ValueDimensions.Where(item => item.IsEnabled))
        {
            count *= dimension.CreateDimension().Values.Count;
            if (count > KustoShardedQueryRequest.MaximumShardCount)
            {
                throw new InvalidOperationException(
                    $"Exceeds the {KustoShardedQueryRequest.MaximumShardCount:N0} request limit.");
            }
        }

        if (!UseTimeDimension && ValueDimensions.All(dimension => !dimension.IsEnabled))
        {
            throw new InvalidOperationException("Enable at least one shard dimension.");
        }

        return count;
    }

    private KustoTimeShardDimension? CreateTimeDimension()
    {
        if (!UseTimeDimension)
        {
            return null;
        }

        DateTimeOffset startUtc = ParseUtc(StartUtcText, "Start UTC");
        DateTimeOffset endUtc = ParseUtc(EndUtcText, "End UTC");
        if (!(IntervalHours > 0) || double.IsInfinity(IntervalHours))
        {
            throw new InvalidOperationException("Interval hours must be greater than zero.");
        }

        return new KustoTimeShardDimension(
            StartParameterName,
            EndParameterName,
            startUtc,
            endUtc,
            TimeSpan.FromHours(IntervalHours));
    }

    private void ApplyRecentRange(string? lookbackText)
    {
        if (!TimeSpan.TryParse(lookbackText, CultureInfo.InvariantCulture, out TimeSpan lookback)
            || lookback <= TimeSpan.Zero)
        {
            throw new ArgumentException("A positive invariant time span is required.", nameof(lookbackText));
        }

        DateTimeOffset endUtc = TruncateToMinute(timeProvider.GetUtcNow());
        StartUtcText = FormatUtc(endUtc - lookback);
        EndUtcText = FormatUtc(endUtc);
    }

    private void OnDimensionPropertyChanged(object? sender, PropertyChangedEventArgs eventArguments)
    {
        OnPropertyChanged(nameof(PreviewText));
    }

    private void SetAndRefresh<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref storage, value, propertyName))
        {
            OnPropertyChanged(nameof(PreviewText));
        }
    }
}
