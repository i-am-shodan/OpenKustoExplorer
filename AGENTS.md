# Agent Guide

## Start Here

Read the [architecture and verification sections](README.md#architecture) for the current project map. Make the smallest behavior-preserving change, keep existing worktree changes, and add a regression test near the owning behavior.

| Task | Owning code | Tests to start with |
| --- | --- | --- |
| Schema models | [Domain](src/OpenKustoExplorer.Domain) | [Domain tests](tests/OpenKustoExplorer.Domain.Tests) |
| Use-case contracts and definitions | [Application](src/OpenKustoExplorer.Application) | [Application tests](tests/OpenKustoExplorer.Application.Tests) |
| Graph model and bounded queries | [Graph](src/OpenKustoExplorer.Graph) | [Graph tests](tests/OpenKustoExplorer.Graph.Tests), [Infrastructure tests](tests/OpenKustoExplorer.Infrastructure.Tests) |
| ADX, KQL intelligence, persistence, AI adapters | [Kusto](src/OpenKustoExplorer.Kusto), [Infrastructure](src/OpenKustoExplorer.Infrastructure), [Portable](src/OpenKustoExplorer.Portable) | [Infrastructure tests](tests/OpenKustoExplorer.Infrastructure.Tests) |
| Localhost import, execution, federation, recording | [Local](src/OpenKustoExplorer.Local) | [Local tests](tests/OpenKustoExplorer.Local.Tests) |
| Workbench state and commands | [Presentation](src/OpenKustoExplorer.Presentation) | [Workbench tests](tests/OpenKustoExplorer.Presentation.Tests/Workbench) |
| Shared UI, editor, controls, themes | [Avalonia](src/OpenKustoExplorer.Avalonia) | [Desktop UI tests](tests/OpenKustoExplorer.Presentation.Tests/Desktop) |
| Browser composition and authenticated BFF | [Browser](src/OpenKustoExplorer.Browser), [Web.Hosting](src/OpenKustoExplorer.Web.Hosting), [Web](src/OpenKustoExplorer.Web) | [Architecture tests](tests/OpenKustoExplorer.Architecture.Tests), [Web tests](tests/OpenKustoExplorer.Web.Tests), [browser smoke](tests/OpenKustoExplorer.BrowserSmoke) |

Some shared Avalonia types still use `OpenKustoExplorer.Desktop` namespaces. Find their project before editing; do not assume the namespace identifies the host.

## Local Checks

Use the SDK pinned in [global.json](global.json). Start with the [validation entry point](scripts/Validate-Changes.ps1), selecting one or more test-project names from the table above:

```powershell
pwsh ./scripts/Validate-Changes.ps1 -Project Presentation -Filter FullyQualifiedName~MainWindowViewModelTests
pwsh ./scripts/Validate-Changes.ps1 -Mode Full -Plan
```

Fast mode checks changed C# formatting in the selected project graphs, builds current sources, runs the selected tests, and always builds/runs architecture tests without a filter. Use `-Include <paths>` to restrict formatting; otherwise staged, unstaged, and untracked files are discovered. `-Plan` reports commands without executing checks. `-Mode Full` runs unfiltered managed validation and the existing coverage gate. Both modes build test dependencies; neither publishes or launches the application. Use `--no-build` manually only after a successful build of those exact sources and configuration.

The [CI workflow](.github/workflows/ci.yml) owns the full verification gates. Browser smoke and Native AOT checks are separate, broader checks, not substitutes for a regression test. Do not publish, package, launch, or overwrite application artifacts unless the task calls for it.

Detailed [UI rules](.github/instructions/ui.instructions.md) and [browser/BFF rules](.github/instructions/web.instructions.md) apply only to their respective code paths.

## Constraints And Patterns

- Keep dependencies inward: Application must not depend on Infrastructure or Presentation; Browser must not acquire desktop-only dependencies. Use the architecture tests when changing references or service composition.
- Production code is trimming/Native AOT compatible. Reuse explicit JSON readers/writers or source-generated serialization; do not introduce reflection-dependent serializers or runtime code generation.
- Keep Microsoft identity tokens and provider credentials server-side or in their existing host-owned adapters. Web requests must resolve authenticated owner partitions server-side and preserve antiforgery, cancellation, and payload limits.
- AI-generated KQL remains a proposal. Preserve explicit execution and independent consent for result, recorded-session, graph, and external-tool sharing.
- Reuse xUnit tests, existing fakes, injected clocks, and temporary stores. Tests must not require real ADX, AI credentials, or personal application state.
- Extract cohesive workbench behavior into feature-owned view models and controls, following [the dashboard workspace](src/OpenKustoExplorer.Presentation/Workbench/KustoDashboardWorkspaceViewModel.cs). Moving methods into partial files alone does not establish ownership.
- Follow the existing analyzers and XML documentation conventions. Do not edit generated `bin`, `obj`, coverage, smoke outputs, or release version metadata for an unrelated task.
