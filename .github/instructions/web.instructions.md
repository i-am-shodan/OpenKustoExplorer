---
description: "Use when changing Browser composition, browser storage, authenticated Web/BFF routes, or shared gateway contracts."
applyTo: "src/OpenKustoExplorer.Browser/**,src/OpenKustoExplorer.Web/**,src/OpenKustoExplorer.Web.Hosting/**,src/OpenKustoExplorer.Kusto/Gateway/**"
---

# Browser And BFF Boundaries

- Keep Browser/WASM dependencies browser-safe. Authentication, Azure credentials, filesystem-backed Localhost workspaces, and remote service access belong in their existing host-owned services.
- Resolve workspace ownership from the authenticated server-side identity. Do not accept owner IDs, storage roots, ADX tokens, or provider credentials from browser-owned state.
- Preserve same-origin authentication, antiforgery validation, cross-origin isolation headers, request cancellation, and existing request/result bounds. Do not loosen these to make a smoke test pass.
- Keep gateway DTOs and explicit/source-generated JSON handling compatible with trimming and both hosts. Update the matching mapper and integration tests when changing a wire contract.
- Result, graph, and recorded-session context stays opt-in, bounded, and untrusted. Preserve independent consent and never turn a query proposal into implicit execution.
- Run the relevant Web integration tests and the unfiltered Architecture tests. Use synthetic, owner-isolated fixtures; do not depend on personal browser storage, live sign-in, or production data.
