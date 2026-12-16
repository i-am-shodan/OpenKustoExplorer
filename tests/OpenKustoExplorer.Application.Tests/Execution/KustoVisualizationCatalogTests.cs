using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Application.Tests.Execution;

/// <summary>
/// Verifies the shared chart catalog and self-contained example contracts.
/// </summary>
public sealed class KustoVisualizationCatalogTests
{
    /// <summary>Verifies every inline kind occurs once, without graph/table destinations.</summary>
    [Fact]
    public void CatalogContainsEveryInlineKindExactlyOnce()
    {
        KustoVisualizationKind[] expected = Enum.GetValues<KustoVisualizationKind>()
            .Where(kind => kind is not KustoVisualizationKind.Table and not KustoVisualizationKind.Graph)
            .Order()
            .ToArray();

        Assert.Equal(14, KustoVisualizationCatalog.All.Count);
        Assert.Equal(expected, KustoVisualizationCatalog.All.Select(descriptor => descriptor.Kind).Order());
        Assert.Null(KustoVisualizationCatalog.Find(KustoVisualizationKind.Graph));
        Assert.Null(KustoVisualizationCatalog.Find(KustoVisualizationKind.Table));
    }

    /// <summary>Verifies examples include inline data and a matching render operator.</summary>
    [Fact]
    public void ExamplesAreSelfContainedAndMatchTheirRenderKinds()
    {
        Assert.All(KustoVisualizationCatalog.All, descriptor =>
        {
            Assert.StartsWith("datatable(", descriptor.ExampleQuery, StringComparison.Ordinal);
            Assert.Contains("\n| render " + descriptor.RenderName, descriptor.ExampleQuery, StringComparison.Ordinal);
            Assert.True(KustoVisualization.TryParseKind(descriptor.RenderName, out KustoVisualizationKind parsed));
            Assert.Equal(descriptor.Kind, parsed);
            Assert.NotEmpty(descriptor.Label);
            Assert.NotEmpty(descriptor.Requirements);
            Assert.DoesNotContain("make-series", descriptor.ExampleQuery, StringComparison.Ordinal);
            Assert.Same(descriptor, KustoVisualizationCatalog.Find(descriptor.Kind));
        });
    }

    /// <summary>Verifies the shared AI guidance covers every supported kind and raw-event pivots.</summary>
    [Fact]
    public void GuidanceIncludesAllRenderNamesAndTimePivotRequirements()
    {
        string guidance = KustoVisualizationCatalog.CreateGuidance();

        Assert.All(KustoVisualizationCatalog.All, descriptor => Assert.Contains(descriptor.RenderName + ":", guidance, StringComparison.Ordinal));
        Assert.Contains("numeric measures are not required", guidance, StringComparison.Ordinal);
        Assert.Contains("series=Dimension", guidance, StringComparison.Ordinal);
    }

    /// <summary>Verifies incompatible roles and missing explicit names cannot be silently inferred away.</summary>
    [Fact]
    public void CompatibilityValidatesExplicitColumnsAndTimeRoles()
    {
        KustoResultColumn[] columns = [new("Timestamp", "datetime"), new("Service", "string"), new("Value", "long")];

        Assert.Null(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimeChart)));
        Assert.Null(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimePivot)));
        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimeChart, xColumn: "Service")));
        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.LineChart, yColumns: ["Missing"])));
        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.LineChart, yColumns: ["Service"])));
        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason([new("Service", "string")], new(KustoVisualizationKind.TimePivot)));
    }

    /// <summary>Verifies untrusted axis bounds and kind options cannot produce invalid chart scales.</summary>
    [Fact]
    public void CompatibilityRejectsInvalidAxisBoundsAndKindOptions()
    {
        KustoResultColumn[] columns = [new("Timestamp", "datetime"), new("Value", "long")];

        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimeChart, yMinimum: 10, yMaximum: 1)));
        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimeChart, yMinimum: double.NaN)));
        Assert.NotNull(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimeChart, kindOption: "invented")));
        Assert.Null(KustoVisualizationRoleResolver.GetUnavailableReason(columns, new(KustoVisualizationKind.TimeChart, kindOption: "stacked")));
    }
}
