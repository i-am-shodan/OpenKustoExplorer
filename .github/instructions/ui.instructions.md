---
description: "Use when changing shared Avalonia controls, XAML bindings, workbench view models, or presentation tests."
applyTo: "src/OpenKustoExplorer.Avalonia/**,src/OpenKustoExplorer.Presentation/**,tests/OpenKustoExplorer.Presentation.Tests/**"
---

# Shared Workbench

- Avalonia is shared by Desktop and Browser. Existing `OpenKustoExplorer.Desktop` namespaces in that project do not authorize desktop-only dependencies or platform APIs. Keep host-specific behavior behind existing capabilities and adapters.
- Give extracted features their own state, commands, and focused tests. Pass the narrow dependencies or callbacks they need, not the entire `MainWindowViewModel`.
- Preserve public workbench APIs when extracting behavior. Forward state and property-change notifications rather than maintaining duplicate state.
- Keep `x:DataType` and compiled bindings accurate. A new control establishes a name scope: move its control lookups, focus handling, and event handlers with it.
- Reuse workbench resources and styles. Preserve automation names, keyboard shortcuts, focus return, responsive constraints, and empty states during behavior-preserving refactors.
- Start with the relevant Presentation test filter. Shared UI changes also need browser coverage when they affect cross-host behavior; inspect the existing browser smoke scenarios instead of requiring live ADX or AI services.
