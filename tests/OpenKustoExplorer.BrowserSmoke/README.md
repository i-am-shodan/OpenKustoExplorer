# Browser Validation

## Functional And Visual Gates

Run commands from this directory after restoring dependencies with `npm ci`:

CI uses Node.js 24.22.0 LTS and Playwright 1.55.1. After a Playwright upgrade, install its matching Chromium and WebKit binaries with `npx playwright install chromium webkit`; browser revisions from older Playwright releases are not reused.

Playwright is compatibility-pinned: every stable release from 1.56.0 through 1.64.0 failed at least one unchanged Windows WebKit visual check during the October 17, 2026 dependency upgrade. Failures included blank rendering and WebAssembly startup errors. Version 1.56.0 passed once, but clean verification exceeded the 1% pixel-difference limit, so the previously passing 1.55.1 was retained. Revisit the pin only after the same full matrix passes; do not update baselines or loosen checks to bypass a rendering failure.

```powershell
npm run test:helpers
.\run-power-user.ps1 -Suite Smoke -NoBuild -Port 5216
.\run-power-user.ps1 -Suite Visual -NoBuild -Port 5216 -OutputPath artifacts/browser-visual/summary.json
```

`npm test` includes the helper regressions, Chromium runtime smoke, large-editor checks, and responsiveness work-count assertions. PNG validation decodes actual pixels and rejects transparent or effectively blank images, rather than using compressed file size.

The required visual matrix is pinned Playwright Chromium and WebKit on Windows, each at 1440x1000 and 390x844. It captures deterministic workbench and 5,000-row result-table states. Comparisons allow at most 1% changed pixels with antialiasing tolerance. Missing baselines, dimensions, content, or failed startup are errors. Actual images, pixel diffs, summaries, and failing-page traces are retained under the artifact directory.

Baselines live in `visual-baselines/<platform>/<engine>`. Update them explicitly against a trusted, current Release host, inspect every changed image, and commit the approved PNGs with the corresponding change:

```powershell
$env:OPEN_KUSTO_EXPLORER_WEB_URL = 'http://127.0.0.1:5216'
npm run visual -- --update
npm run visual
```

CI never updates baselines. Other platforms need separately reviewed baselines. Firefox is available as an explicit compatibility probe (`npm run visual -- --engines firefox`), not a required/supported visual lane: its Windows headless graphics startup stalled in validation. Chromium/WebKit desktop/mobile comparisons were verified locally; hosted CI must confirm runner-specific rendering. The initial baselines were captured from existing Release artifacts, not a fresh application publication.

The visual fixtures currently include the existing dense mobile tab/result layout. Baselines detect changes to that layout; they are not certification that all existing responsive-design issues have been resolved.

## Performance Gates

The Browser smoke project contains two complementary performance environments:

- `npm run responsiveness` measures isolated large-editor, tab, result, paging, and recording paths.
- `npm run power-user` runs sustained mixed workflows in one long-lived Browser session.

## One-command power-user run

From PowerShell:

```powershell
.\run-power-user.ps1 -Cycles 8 -Trace
```

The launcher builds the Release Web host unless `-NoBuild` is set, launches its exact DLL through `dotnet` on `-Port` (default 5216), and stops only that captured process and its children. Each run uses a temporary owner-workspace root and fresh browser context, restoring environment variables and deleting temporary workspace data on exit. It refuses an occupied port. The selected runner waits for host health before testing.

Use `-InstallDependencies` on a new machine to run `npm ci` and install the selected suite's Playwright engines. Use `-NoBuild` only after a current Release build exists. No suite publishes or packages application artifacts.

Useful variants:

```powershell
# Fail when an action exceeds its latency budget.
.\run-power-user.ps1 -Cycles 8 -EnforceBudgets

# Simulate a slower workstation, scale its budgets, and retain a Playwright trace.
.\run-power-user.ps1 -Cycles 8 -CpuThrottle 4 -BudgetMultiplier 4 -Trace

# Watch the Browser workload run interactively.
.\run-power-user.ps1 -Cycles 3 -Headful

# Stress result work without creating recorded sessions.
.\run-power-user.ps1 -Cycles 12 -RecordEvery 0

# Probe repeated recorded-session growth. Failures still write the JSON diagnostic report.
.\run-power-user.ps1 -Cycles 3 -RecordEvery 1
```

## Workload

Each measured cycle performs real keyboard and button interactions:

1. Switch among twelve 6,000-line query tabs, edit, and undo.
2. Replace query text and run a deterministic 5,000-row query.
3. Page forward/back, search all rows, clear filters, and sort in three states.
4. Navigate Sessions, Graph, and Query workspaces, including a rapid navigation burst.
5. At the configured interval, record a 5,000-row result, wait until Localhost Explorer lists the recording, open its retained 500-row history, and return to Query.

The JSON report includes per-action samples and p50/p95/max summaries, correlated long tasks and animation frames, operation summaries, memory samples, budget violations, browser errors, and the twenty slowest actions. The runner scales the normally bounded Browser performance timeline up to 10,000 entries for sustained runs. Wall-clock budgets are enforced only with `-EnforceBudgets`; deterministic work-count assertions always run.

Enforced sustained runs require at least three measured cycles and one warm-up cycle. Post-GC samples use Chromium's `HeapProfiler.collectGarbage` and `Runtime.getHeapUsage`, including WASM/ArrayBuffer backing storage. End-to-baseline retained growth is limited to 32 MiB JavaScript heap and 64 MiB backing storage by default. Missing or invalid measurements fail rather than skip memory acceptance. Limits can be set with `OPEN_KUSTO_EXPLORER_MAX_JS_HEAP_GROWTH_MB` and `OPEN_KUSTO_EXPLORER_MAX_BACKING_STORE_GROWTH_MB`.

The nightly/manual workflow runs eight measured cycles after two warm-ups, records every fifth cycle, enforces latency budgets with a 4x hosted-runner multiplier, and retains JSON reports, host logs, and a trace for 14 days. It fails on any latency or retained-memory violation. The same command was validated locally:

```powershell
.\run-power-user.ps1 -NoBuild -Cycles 8 -WarmupCycles 2 -RecordEvery 5 -EnforceBudgets -BudgetMultiplier 4 -Trace
```

The multiplier is an initial calibration, not a machine-independent SLA. Recalibrate explicitly when runner/browser/runtime versions change; do not increase limits automatically after failures. Backing storage captures retained linear-memory growth, not a precise managed-object leak diagnosis.

Open a retained trace with:

```powershell
npx playwright show-trace ..\..\artifacts\performance\browser-power-user-trace.zip
```

For reliable comparisons, use the same Release build, machine power mode, browser version, viewport, cycle count, and CPU-throttle setting. Close unrelated high-CPU applications before enforcing budgets.