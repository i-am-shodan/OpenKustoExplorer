namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Serializes UI tests against a collection-owned dispatcher and isolates them from helper tests.
/// </summary>
[CollectionDefinition("Rendered workbench", DisableParallelization = true)]
public sealed class WorkbenchTestGroup : ICollectionFixture<WorkbenchTestSession>;
