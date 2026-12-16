<p align="center">
  <img src="src/OpenKustoExplorer.Browser/wwwroot/open-kusto-explorer.png" width="112" alt="Open Kusto Explorer logo" />
</p>

<h1 align="center">Open Kusto Explorer</h1>

<p align="center">
  <strong>A fast Avalonia workbench for Azure Data Explorer and local Kusto databases, on desktop and web.</strong><br />
  Build local databases from files and query results, create and validate KQL with GitHub Copilot, explore results, build dashboards, automate analysis, and follow evidence through investigation graphs.
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet" />
  <img alt="Avalonia 12" src="https://img.shields.io/badge/Avalonia-12-0B6AA2" />
  <img alt="Native AOT" src="https://img.shields.io/badge/Native_AOT-ready-1F883D" />
  <img alt="Windows, Linux, and macOS" src="https://img.shields.io/badge/desktop-Windows_%7C_Linux_%7C_macOS-2F81F7" />
  <img alt="Desktop and web" src="https://img.shields.io/badge/hosts-desktop_%7C_web-2F81F7" />
  <img alt="KQL" src="https://img.shields.io/badge/language-KQL-59D0C5" />
</p>

Open Kusto Explorer brings the workflows around KQL into one focused application. Desktop AI assistance defaults to GitHub Copilot and can instead use Azure OpenAI or OpenAI; Web uses its host-managed Azure OpenAI provider. Ask remains conversational and proposal-only. Agent mode completes requested goals, from locally validated KQL proposals to evidence-backed investigations and staged dashboards or graph observations. Query execution, data sharing, external access, and publication remain separate decisions.

<p align="center">
  <a href="docs/open-kusto-explorer-security-intro.mp4">
    <img src="docs/screenshots/query-workbench.png" alt="Watch the Open Kusto Explorer security investigation feature overview" />
  </a>
</p>

<p align="center">
  <strong><a href="docs/open-kusto-explorer-security-intro.mp4">Watch the feature overview</a></strong><br />
  <em>See schema-aware KQL, investigation workflows, dashboards, automations, and security analysis in Open Kusto Explorer. MP4, 17 MB.</em>
</p>

## Why Open Kusto Explorer?

- **Build your own local Kusto database.** Turn files and query output into durable, typed tables. Analyze them offline on desktop without an ADX cluster or a separate database server. [Explore local databases](#build-local-kusto-databases-from-files-and-query-results).
- **Create, validate, and interpret with GitHub Copilot.** Turn intent into KQL, catch invalid proposals locally, and reason over only the result or graph context you explicitly share.
- **Stay in the investigation.** Move from query to chart, dashboard, automation, or graph without rebuilding context in another tool.
- **Work like a Kusto power user.** Caret-scoped execution, Kusto.Explorer-style shortcuts, render operators, tab groups, colors, and import are built in.
- **Keep local state local.** Documents, dashboards, schedules, settings, and graph evidence persist on your machine. Credentials do not.
- **Use one UI on desktop and web.** The same Avalonia workbench runs in the native desktop shell and as WebAssembly inside the Blazor frontend.

## One Workbench, Six Workflows

| Workspace | What it gives you |
| --- | --- |
| **Query** | Schema-aware KQL editing, completion, diagnostics, authenticated ADX and Localhost execution, result inspection, export, and visualization |
| **Dashboards** | Durable named dashboards with shared time ranges and query-backed table and chart widgets on a draggable, resizable snap grid |
| **Automations** | Recurring KQL, retained run history, charts, row-delta triggers, desktop alerts, TLS email, application actions, and webhooks |
| **Sessions** | Named manual-query recordings with retained results, pertinent-value highlighting, inferred pivot chains, and generated follow-up KQL |
| **Graph** | Named local investigation graphs, evidence provenance, historical generations, route finding, and bounded read-only openCypher |
| **AI assistant** | GitHub Copilot by default, or configured Azure OpenAI/OpenAI, with scoped conversations and bounded read-only investigation tools |

## GitHub Copilot Across The Investigation

GitHub Copilot is part of the workbench loop rather than a detached chat window. Its conversation follows the active query tab, automation, or graph generation, so assistance stays grounded in the work you are doing.

| Stage | How Copilot helps |
| --- | --- |
| **Create** | Generate complete KQL, refine the caret-selected query block, append a new query, open a new tab, or turn a proposal into an automation |
| **Validate** | Check proposed KQL locally against the active schema; invalid drafts are withheld and returned privately for bounded repair attempts |
| **Interpret** | Explain current query results or a selected automation run after explicit data consent, or inspect a graph through generation-pinned read-only tools |
| **Act** | Apply an edit, pin the resulting query to a dashboard, schedule it, or load and explicitly run a proposed openCypher query |

In Ask mode, Copilot never executes a KQL proposal automatically. You review the complete proposal and choose whether to apply it, add it to the tab, create another tab, or schedule it. Agent mode adds goal-oriented artifact creation and optionally, separately approved bounded execution.

## Query With Context

- Semantic classification, completion, live diagnostics, and contextual syntax help powered by `Microsoft.Azure.Kusto.Language`.
- Multi-query tabs: execution runs the KQL block at or nearest the caret.
- Independent cluster and database targets per tab, plus tab colors, groups, renaming, search, and autosave.
- In-flight executions retain their originating tab, target, query, and visualization snapshot. Switching or closing tabs cannot move late results or errors into another tab.
- Multi-file `.kql` import opens local query-tab snapshots that inherit the active tab target.
- Microsoft sign-in through the system browser; database discovery and schema loading happen lazily.
- Cluster context menus expose the complete URL and editable connection properties; URL changes migrate query tabs, dashboard widgets, and future automation runs while retaining historical run provenance.
- Cancellation, execution timing, query details, and automatic handling of Kusto `render` metadata.
- Non-destructive import of open Microsoft Kusto Explorer tabs, connection groups, and cluster registrations: discovered automatically on Windows desktop or read from an explicitly selected profile folder on Web.
- GitHub Copilot can explain or refine the active query, repair a failed query from its diagnostics, and validate every proposed KQL edit before it is shown.

On smaller screens, use **Show query tabs** and **Show query toolbar** in the left activity rail to collapse or restore those rows independently. The toggles remain available when both rows are hidden; tab search and keyboard shortcuts still work. Choose **Collapse Explorer** in the Explorer header to hide the left pane, then select **Database explorer** in the activity rail to reopen it. Explicit layout choices are retained while the workbench is open, including when rotating a tablet.

### Results That Do Not Get In The Way

- Virtualized, content-fitted result grids with horizontal overflow handling and per-tab state.
- Local search, multi-column sorting, filtering, alternating rows, and persisted conditional formatting.
- Double-click any cell to open its complete, selectable value in a dedicated output tab.
- Copy values or rows, insert single-value or multi-selection `or` filters into the active query, or generate reusable KQL `datatable` literals.
- Export the displayed filtered/sorted projection to CSV, Excel, JSON, a runnable KQL `datatable()` script, or the clipboard; query-and-result clipboard exports retain the exact executed query block.
- Render time, anomaly, line, area, stacked area, scatter, bar, column, pie, treemap, card, ladder, pivot, and time-pivot views.

### Visualization Workspace

The **Visualization** results tab includes a thumbnail gallery for all 14 inline chart types. Select a type and choose **Apply chart** to render the already-loaded result without executing the query again. Right-click a rendered query or automation chart to **Copy chart as PNG** to the clipboard or **Save chart as PNG...** to a file. The picker collapses once a visualization is rendered; **Change visualization** reopens it without altering the current chart. The gallery also remains available before the first query. Incompatible choices stay discoverable without replacing a valid chart. Hiding or restoring a series recalculates the value-axis scale while respecting explicit axis bounds.

Choose **Example** to inspect syntax-highlighted, self-contained KQL, or **Open example** to load it into a new editable query tab. Examples use deterministic `datatable` data, preserve the current target and existing tabs, and run only when you explicitly execute them. Their previews are embedded images generated from OKE's actual renderer; browsing does not contact ADX or an AI provider.

`render timepivot` opens an interactive generic-event timeline rather than a point chart. It starts with inferred timestamp roles, a small categorical slice when available, the full event range, start-time mode and single selection. Explicit query roles take precedence. Change these defaults in the controls: add, remove or reorder slice columns, expand groups, switch between available start/end timestamp roles, and select a group or time bin to inspect its original rows in the linked paged table. Zoom and pan change only the local view. Numeric measures are not required. OpenTelemetry trace/span hierarchy is not implemented in this version.

Ask and Agent use the same supported-chart guidance when generating visualization queries. **Suggest chart** requests a reviewable visualization for an already-loaded result. It requires the existing **Share schema** and **Share result data** permissions in Ask, but sends only bounded column names, types and row count: no result values, query text or external tools. Review the proposed roles and choose **Apply suggestion**; changing tabs, rerunning the query or canceling discards stale recommendations. Applying a suggestion does not run a query or change its KQL.

## Build Local Kusto Databases From Files And Query Results

**You do not need an Azure Data Explorer cluster to put KQL to work.** OKE can turn files and retained query output into a durable local database, not just an open file or a temporary result grid. On desktop, local-only analysis runs entirely on your machine: no Azure subscription, cloud upload, container, or separate database server is required.

Use local databases to:

- Investigate application logs, spreadsheets, data exports, and Parquet datasets with familiar KQL.
- Filter, project, aggregate, sort, and join typed tables instead of stitching together one-off scripts.
- Re-query saved results without rerunning the original remote query, and compare or join retained datasets in the same local database.
- Inspect, search, chart, and export local query results using the same results workspace as ADX.
- Combine local reference data with live ADX results when you explicitly choose to query a remote source.

Explorer includes a reserved virtual cluster named `localhost`. It is a provider target, not a fake URI: Desktop executes it in process, while Web executes it in the authenticated user's BFF workspace. The initial `Scratch` database and imported tables remain available across restarts until they are deleted from Explorer. Remote ADX connections can be added, imported, and edited independently of this virtual cluster.

### Start With Files

1. Select the upload action beside **Explorer**, labeled **Import data into Localhost**, and choose one or more files.
2. OKE imports each file as a typed table in the active Localhost database, or in `Scratch` if the current target is not Localhost. Table names come from filenames: `Events.csv` becomes `Events`, for example.
3. Use that Localhost database as your query tab's target and run KQL against its tables. No ADX connection is needed.

| Format | Extensions and shape |
| --- | --- |
| CSV / TSV | Structurally validated delimited text with unique headers and optional scalar inference; CSV headers are required |
| JSON | One array of objects |
| JSON Lines | One object per line |
| Excel | `.xlsx` workbook data |
| Parquet | Typed columnar data |
| Text | One string value per line in a `Line` column |

Imports replace an existing destination table rather than appending rows, so use distinct filenames when you want to keep separate datasets. Managed recording tables are protected from replacement.

For a quick example, save this as `Events.csv` and import it:

```csv
Timestamp,Service,Level
2026-01-01T10:00:00Z,api,Error
2026-01-01T10:01:00Z,worker,Info
2026-01-01T10:02:00Z,api,Error
2026-01-01T10:03:00Z,worker,Error
```

With the destination Localhost database selected, run:

```kusto
Events
| where Level == "Error"
| summarize Errors = count() by Service
| order by Errors desc
| render columnchart
```

The query filters and aggregates your imported file, then charts the result without sending it to ADX. Import another file into the same database to use as a lookup or join table.

### Turn Query Output Into A Local Dataset

- **Record an investigation.** Choose **Start recording session** in Explorer and give the session a name. OKE creates a Localhost database with that name and retains successful primary results as typed `Query_000001`, `Query_000002`, and subsequent tables. Select the database in a query tab to query or join those captured tables directly. Capture is bounded to 500 rows and a 2 MiB estimated payload per execution; it is a retained snapshot, not a copy of the complete remote source. See [Record an investigation](#record-an-investigation) for capture, annotation, and session archive workflows.
- **Import a sharded ADX result.** Choose **Run (Shard & Import)** to execute a parameterized remote query in bounded shards and save the combined result to a Localhost destination table. You can then work against that saved table locally instead of repeating the remote requests. See [Shard a remote query](#shard-a-remote-query) for supported parameters and combined-result limits.
- **Reuse a one-off export.** Export a materialized query result as CSV or JSON, then import that file into Localhost. This saves only the exported rows, not unseen rows from the source.

You can also import reference files into an investigation's database and join them with its retained query tables. Exported `.okesession` archives let you back up or share individual investigations; they are not encrypted.

### Local Storage And Engine Scope

Desktop stores Localhost databases in its local application-data directory. In the web app, imports and local queries run in an authenticated, owner-partitioned workspace on the server, not entirely inside the browser. See [Local data and security](#local-data-and-security) for storage locations and protection responsibilities.

Localhost uses Kusto-Loco. It supports the common tabular operators exercised by OKE, but it is not the complete Azure Data Explorer engine. Unsupported queries fail explicitly. Native AOT builds currently reject `split()` and `make-series` on Localhost because those Kusto-Loco evaluator paths require runtime behavior unavailable under AOT. Remote ADX queries are unaffected.

Localhost table changes use immutable payload versions with an atomically replaced catalog as the commit point. Failed catalog writes preserve the previous committed data. Version-one catalogs remain readable and upgrade to version two on the next successful workspace mutation; older application versions cannot read the upgraded catalog.

### Shard A Remote Query

Choose **Shard** on an ADX query that starts with typed parameters declared through `declare query_parameters(...)`. The dialog discovers those declarations from the official Kusto AST and supports:

- Half-open UTC time shards bound to declared `datetime` start/end parameters. The range defaults to the last 30 days and can be set with UTC date and time pickers, exact ISO-8601 text, or **Last 24 hours**, **7 days**, **30 days**, and **90 days** quick selections.
- Any Cartesian combination of typed value lists, supplied as Kusto literals.
- 1–32 concurrent requests and 0–10 transient retries per shard.
- A live request-count preview and a hard limit of 10,000 requests.
- Deterministic union-all ordering with strict result-schema equality.
- A combined-result limit of 100,000 rows and 64 MiB of estimated retained managed data. Exceeding either limit cancels remaining shards and leaves an existing Localhost destination unchanged; larger workloads must be split into smaller combined runs.
- Optional replacement of one Localhost destination table with the combined result.

Shard values are sent through ADX REST request parameters; query text is never rewritten with user values. Cancel stops outstanding requests. HTTP 408, 429, and 5xx failures are the only failures retried.

An ordinary query can also be converted after explicit confirmation when its selected query block has exactly one unambiguous relative-time predicate. OKE recognizes `Timestamp >= ago(...)` and `Timestamp between (ago(...) .. now())`, adds generated `datetime` start/end parameters, replaces that predicate with duplicate-free half-open bounds, and prefills the original lookback in the dialog. Other query blocks remain unchanged. Queries with multiple candidate time predicates or no supported relative-time predicate are not modified automatically.

```kusto
declare query_parameters(start:datetime, end:datetime, region:string);
Events
| where Timestamp >= start and Timestamp < end
| where Region == region
```

### Join Localhost And ADX

Run mixed queries from a Localhost database tab. Each remote source must be isolated in a remote-only `let` expression. The final expression runs locally, where qualified Localhost references are rewritten to their real local tables and remote results are staged under collision-resistant internal names.

```kusto
let Remote = cluster("help.kusto.windows.net").database("Samples").StormEvents
  | project EventId, State;
cluster("localhost").database("Scratch").Cases
| join kind=inner (Remote) on EventId
| project EventId, Owner, State
```

The conservative federation subset supports ordinary local relational KQL, including joins, after remote-only legs are materialized. A tabular membership expression of the exact form `Column in (RemoteLetName)` uses the remote leg's first column and is bounded to 10,000 distinct typed values and 1 MiB of generated literals. Remote references outside isolated `let` expressions, one leg spanning multiple remote databases, and cross-database Localhost references are rejected. Internal staging tables are removed after success, failure, or cancellation.

### Generate Explicit ADX Ingestion

From **Data export**, choose **Generate ADX ingest KQL** for a materialized result. Select a known ADX database, `.set-or-append` or `.set-or-replace`, and a destination table. OKE creates a targeted query tab containing a typed `datatable`; it never sends the mutation automatically. Generated commands are limited to 10,000 rows and 1 MiB.

## Record An Investigation

Recording is an explicit local capture mode for manual query activity. It retains the query and its bounded primary result; it does not record the screen, keystrokes, dashboard refreshes, automations, schema discovery, or internal application calls. Each investigation is also a durable Localhost database, so its retained query results can be queried directly.

### Start And Capture

1. In the Query workspace, select **Start recording session** at the bottom of the Explorer pane.
2. Enter a new session name, or enable **Append to existing session** and choose a previous investigation.
3. Select **Save and start**, then run queries with **Run**, **Run (Shard)**, **Run (Shard & Import)**, `F5`, or `Shift+Enter`. Recording follows manual ADX, Localhost, federated, graph, and sharded executions across every query tab.
4. Optionally right-click live result cells to mark a value, mark every retained value in a column, or remove a mark. Matching values are highlighted in later results while the session remains active.
5. Select **Pause** to stop capturing without canceling Kusto queries, **Resume** to open another period in the same named session, or **Stop** to finish. Queries still in flight when Pause is selected are excluded from the recording.

Each execution retains its KQL, provider target, source-tab title, start and completion times, duration, outcome, error details, inferred values of interest, and bounded primary result. Successful primary results are stored as `Query_000001`, `Query_000002`, and so on in the investigation's Localhost database. Five successful queries therefore create five visible tables. Failed, canceled, interrupted, capture-failed, and no-primary-result executions remain metadata-only investigation history. Secondary result tables are not retained.

| Recording boundary | Limit |
| --- | --- |
| Primary result capture per execution | 500 rows and a 2 MiB estimated payload |
| Query text per execution | 256 KiB |
| Local catalog | 100 investigations, 500 executions per investigation, and a 1 GiB metadata document |

Executions that reach the row or payload boundary are labeled **result limited** rather than appearing complete.

### Review And Annotate

Open the **Sessions** workspace and select a recorded session, then choose an execution to inspect its read-only KQL and retained result tables. Results are paged in groups of 50 rows. From this workspace you can:

- Rename or delete individual recorded queries, delete an entire session, export all pertinent values as CSV, or export a complete session archive.
- Mark historical values or every retained value in a column, and remove individual value marks; exact typed matches are highlighted throughout the session without replacing conditional formatting.
- Review the **Pertinent values** panel and **Discovery timeline** to see what was inferred from predicates, what you marked manually, and where each value first appeared.
- Set chain start and end points from a result cell, pertinent value, or timeline item.

### Share Or Back Up A Session

Stop the active recording, select the session in the **Sessions** workspace, and choose **Export**. Open Kusto Explorer writes a versioned `.okesession` archive containing the recording periods, query text, source-tab metadata, cluster and database names, timestamps, outcomes and errors, retained result tables and exact values, relation lineage, pertinent interests, marks, and chain endpoints.

Choose **Import session archive** beside Refresh to import one archive. Import always creates an independent local copy with new internal identifiers. The original name is retained when available; conflicts use names such as `Investigation (imported)` and `Investigation (imported 2)`. Import and export are unavailable while a recording is active or paused.

Session archives are compressed but not encrypted. Treat them as sensitive investigation evidence and use an appropriately protected transfer or storage location.

Investigation databases and their hidden `__oke_` metadata live in the same durable Localhost workspace as imported tables. The hidden document stores investigation structure and annotations but not duplicate result rows; retained values are reconstructed from the visible typed `Query_NNNNNN` tables. Use `.okesession` archives for sharing or backing up individual investigations. Desktop deletes the former `recorded-sessions.db`, `-wal`, and `-shm` files best-effort at startup, while Browser deletes the legacy IndexedDB `recorded-sessions` key. Neither format is migrated or read.

Explorer deletion of a captured table also deletes its recorded-query metadata and annotations; deleting an investigation database also deletes the investigation. Stop an active or paused recording before deleting its data. Public imports and table replacement cannot overwrite managed `Query_` tables or internal metadata databases.

### Generate A Follow-Up Query

After selecting start and end values, choose **Generate query**. Open Kusto Explorer searches the recorded executions for a weighted, forward-in-time pivot chain and generates KQL only when table lineage, join keys, target, and schema validation are strong enough. A successful result opens in a new query tab targeted to the recorded cluster and database; it is never executed automatically. If no safe chain can be produced, the dialog explains why and lets you return to the investigation to add evidence.

The Sessions workspace also has its own assistant conversation. **Enable session tools** must be turned on explicitly before the assistant can use bounded, read-only tools against the selected session.

### How Values Become Evidence

- Exact `where Column == literal` and literal `in (...)` predicates automatically identify stable string, GUID, and non-sentinel integer values of interest.
- Nulls, empty or very short strings, booleans, datetimes, timespans, dynamic values, and floating-point thresholds are not inferred automatically.
- Mark a result value or every retained value in its column as pertinent from its context menu. Later exact typed matches are annotated without replacing conditional formatting.
- The Sessions workspace retains failed, canceled, interrupted, and zero-row queries as investigation evidence.
- A value declared interesting later can annotate an earlier matching occurrence as **recognized retrospectively**; this does not rewrite its original mark history.
- Select exact start and end values from recorded result cells or the pertinent-values panel to find a weighted, forward-in-time **inferred pivot chain**. Equal values are correlation evidence, not proof of causation.
- Strong same-row predicate-to-pertinent pivots are preferred over generic coincidences. Common and unstable values are excluded from automatic graph edges.
- Generated KQL is offered only when source-column lineage, join keys, target, and predicate simplification can be validated against the active schema. Unsupported or weak chains remain inspectable but are not converted into code.

The SecurityLogs acceptance workflow records URL, IP, authentication, employee, and email exploration. It retains the complete five-query timeline while minimizing the reusable query to the supported `OutboundBrowsing` and `Employees` relations joined on `src_ip` and `ip_addr`.

## Build Operational Dashboards

Draft and validate widget KQL with GitHub Copilot in Query, then pin the caret-selected block directly to a dashboard. Every widget keeps its own Azure Data Explorer target, refresh cadence, display mode, visualization, colors, and snapped layout. Dashboard definitions can be exported and imported as JSON.

Each dashboard stores one shared time range. Existing and new dashboards default to **Last 24 hours**; the toolbar also offers 15 minutes, 1 hour, 6 hours, 7 days, 30 days, and a fixed custom local start/end range. Relative ranges slide to the start of each refresh, while custom values are persisted and executed in UTC. Changing the range clears cached widget results and refreshes the dashboard immediately.

Open Kusto Explorer prepends the Azure Data Explorer dashboard variables `_startTime` and `_endTime` to every widget execution. Widget KQL opts into filtering where it is semantically correct; the application does not guess a timestamp column or inject a `where` operator.

```kusto
Events
| where Timestamp between (_startTime.._endTime)
| summarize Events=count() by bin(Timestamp, 1h)
```

![Query-backed dashboard workspace](docs/screenshots/dashboard.png)

<p align="center"><em>Rendered query-backed charts and tables with independent refresh intervals, themes, and snap-grid layout.</em></p>

## Automate The Repeat Work

Schedule a KQL block without leaving the editor. Open Kusto Explorer retains up to 100 completed runs per automation and lets you inspect the original table or visualization for each run. Each automation also has its own GitHub Copilot conversation for validating follow-up KQL and, with explicit consent, interpreting the selected retained result.

![Scheduled query automation with retained chart history](docs/screenshots/automations.png)

<p align="center"><em>Copilot explains the selected run and produces a locally validated follow-up query without executing it.</em></p>

- Run on an interval while the application is open and catch up one missed occurrence after restart.
- Trigger when row count changes or crosses an `=`, `>=`, `<=`, or `!=` threshold.
- Notify through in-app desktop or browser alerts; Desktop also supports TLS email, a local application with templated arguments, or an HTTPS webhook.
- Use `{row_count}`, `{rows_changed}`, `{name}`, and `{query}` in notification templates.
- Feed scheduled `make-graph` and `graph()` results into the active named investigation graph.

A webhook uses exactly one endpoint source: a stored absolute HTTPS URL or the name of an environment variable resolved when delivery begins. Prefer the environment-variable mode for signed or secret-bearing URLs; the resolved value is never persisted or included in an error. Delivery is an HTTP `POST` with `application/json`, redirects disabled, and a 30-second timeout per attempt.

Webhook schema version 1 contains `eventType`, the run ID as `eventId`, automation identity and target, run timestamps and status, row count and signed delta, and the criteria that triggered the action. It deliberately excludes KQL, formatted notification text, result rows or values, credentials, and resolved environment URLs. Network failures, timeouts, HTTP 408, 429, and 5xx responses are retried after 1 and 2 seconds. Consumers should deduplicate possible repeat delivery with `eventId`; delivery failure is reported without changing the successful automation run or schedule.

## Follow The Evidence

Investigation graphs are durable, named, and local. Query output can add to or replace the active generation while retaining provenance and historical timeline points.

![Evidence-backed investigation graph](docs/screenshots/investigation-graph.png)

- Explore a bounded overview, expand neighborhoods, hide types, prune branches, and find shortest routes.
- The initial overview contains at most 200 nodes and 500 relationships; explicit expansion raises those limits to 500 nodes and 2,000 relationships. Search and neighborhood navigation expose the remaining stored graph without laying out an entire generation.
- Select nodes or relationships to inspect source labels, latest properties, observation counts, timestamps, creating KQL, and raw supporting rows.
- Switch to a retained generation for a read-only historical view without rewriting current state.
- Query the selected generation with a bounded read-only openCypher subset compiled to parameterized SQLite.
- Export the visible graph to PNG or GraphML, including manually adjusted positions.
- Ask GitHub Copilot to interpret graph structure through four generation-pinned tools, then review, load, or explicitly run its openCypher proposal.

The openCypher surface supports one node or one fixed relationship pattern, property maps, Boolean `WHERE` expressions, string predicates, typed projections, `DISTINCT`, `count`, ordering, pagination, and limits. Write clauses, variable-length paths, multi-relationship patterns, subqueries, and cross-graph queries are intentionally rejected.

Queries are limited to 32 KiB of text and a parser budget of 256 expressions, including nested groups and function arguments. Both graph backends return query diagnostics when the expression budget is exceeded.

Both graph backends enforce interactive viewport limits, and layout independently rejects oversized input. SQLite graph reads run off the caller's UI thread. A four-entry layout cache is keyed by graph generation and exact viewport content, so refresh and navigation can reuse geometry without retaining every historical layout.

## Consent And Tool Boundaries

The right-side panel uses the official `GitHub.Copilot.SDK` by default. Azure OpenAI and OpenAI use their official .NET SDKs through `Microsoft.Extensions.AI`. Capabilities are deliberately scoped, bounded, and opt-in where application data is involved.

- Query context can include the active target and selected schema. Complete tab text and current result data are separately controlled.
- Automation context includes the schedule and KQL. Sharing the selected retained result requires separate consent.
- Result sharing is opt-in and capped at 50 columns, 50 rows, 500 characters per cell, and 20,000 total characters in both Query and Automation scopes.
- Suggested KQL remains an explicit proposal: apply it to the caret-selected block, append it, open a new tab, or create an automation.
- Graph sharing enables exactly four read-only in-process tools: schema, bounded openCypher, one entity lookup, and shortest-route lookup.
- Graph tool output is generation-pinned, capped at 64 KiB, and never includes raw evidence payloads.
- Microsoft Learn MCP and Azure MCP are disabled by default and must be enabled independently.

### AI Providers

Choose the provider under **Application settings → AI**. Provider clients are initialized only when the assistant is used, so a missing Copilot CLI, absent subscription, unavailable endpoint, or offline network does not affect query editing, execution, dashboards, automations, recorded sessions, or graphs.

- **GitHub Copilot** is the default. Authentication can use `COPILOT_GITHUB_TOKEN`, `GH_TOKEN`, `GITHUB_TOKEN`, GitHub CLI credentials, or the official Copilot CLI sign-in.
- **Azure OpenAI** requires an HTTPS resource endpoint and deployment. It uses the API key from the configured environment-variable name when present; otherwise it uses `DefaultAzureCredential` and Microsoft Entra authentication. Both hosts use the current OpenAI SDK against Azure's versionless `/openai/v1/` API, not the older Azure companion SDK. A resource URL or an already-versioned v1 URL is accepted; no `api-version` query is needed. The deployment must support the v1 chat-completions API.
- **OpenAI** requires a model and an API key in the configured environment variable. Its optional endpoint supports OpenAI-compatible gateways and local services.

The Web client uses the host's configured Azure OpenAI deployment rather than browser credentials. Conversation history remains in browser memory; each authenticated request carries at most ten prior turns. After the matching consent is enabled, graph data is read from IndexedDB and recorded-result data is requested from the authenticated owner's Localhost store. Browser converts either source to a local snapshot capped at 64 KiB and sends it as untrusted prompt context; the Copilot endpoint does not inspect either store implicitly.

API keys are never entered into or persisted by Open Kusto Explorer. Settings store only endpoints, model or deployment names, and environment-variable names. GitHub-only Microsoft Learn and Azure MCP options are hidden for other providers; bounded local graph and recorded-session tools remain available with explicit consent.

Azure MCP additionally requires Node.js with `npx` and an authenticated Azure credential chain.

## Quick Start

### Prerequisites

- .NET SDK `10.0.405` (pinned by [global.json](global.json))
- Windows 11, macOS 14 or later on Apple Silicon or Intel, or a supported x64 Linux desktop
- An Azure Data Explorer endpoint and Microsoft identity for remote query execution

AI provider and Azure MCP dependencies are optional at runtime; the core query, dashboard, automation, session, and graph workflows do not require an account or network connection.

### Run From Source

Desktop:

```powershell
dotnet restore OpenKustoExplorer.slnx
dotnet run --project src/OpenKustoExplorer.Desktop --configuration Release
```

Web:

```powershell
dotnet workload restore src/OpenKustoExplorer.Browser/OpenKustoExplorer.Browser.csproj
dotnet run --project src/OpenKustoExplorer.Web --configuration Debug
```

The Development host accepts authenticated application requests from loopback only. Its first ADX request opens system-browser sign-in using the public-client settings advertised by the target cluster. ADX tokens remain in the server process; the Browser client never receives them. No application secret, certificate, service principal, or local Entra configuration is required for this mode.

The web launch profile serves the Blazor frontend at `http://localhost:5216`. It embeds the same Avalonia workbench from `/app` and applies the cross-origin isolation headers required by the WebAssembly renderer.

### Deploy Web With Workload Identity Federation

The deployed confidential Web app uses a user-assigned managed identity as its federated credential:

1. Create a user-assigned managed identity and assign it to the Azure compute resource hosting the Web app.
2. Register the Web app as a single-tenant Microsoft Entra application, add its deployed `/signin-oidc` Web redirect URI, and grant delegated **Azure Data Explorer / user_impersonation** permission.
3. On that app registration, add a **Managed Identity** federated credential that trusts the user-assigned managed identity. Use audience `api://AzureADTokenExchange`; its subject is the managed identity's Object (principal) ID.
4. Configure the deployed Web host with the app and managed-identity client IDs:

```text
WebAuthentication__Mode=FederatedManagedIdentity
AzureAd__TenantId=<tenant-id>
AzureAd__ClientId=<web-app-registration-client-id>
AzureAd__ClientCredentials__0__SourceType=SignedAssertionFromManagedIdentity
AzureAd__ClientCredentials__0__ManagedIdentityClientId=<user-assigned-managed-identity-client-id>
AzureAd__ClientCredentials__0__TokenExchangeUrl=api://AzureADTokenExchange/.default
Copilot__AzureOpenAIEndpoint=https://<resource-name>.openai.azure.com/
Copilot__Deployment=<deployment-name>
Copilot__ManagedIdentityClientId=<user-assigned-managed-identity-client-id>
Copilot__MaximumOutputTokens=4096
```

Assign the managed identity the **Cognitive Services OpenAI User** role on the Azure OpenAI resource. The Web host is a same-origin BFF: it retains Microsoft identity tokens and Azure OpenAI credentials server-side, accepts only public `*.kusto.windows.net` cluster authorities, and forwards bounded requests through shared execution and assistant protocols. Production startup rejects missing federation settings, and local loopback authentication cannot be enabled outside the Development environment.

Then:

1. Select **Add** in Explorer and enter an Azure Data Explorer cluster URL.
2. Complete Microsoft sign-in in the system browser.
3. Select a database to load its schema and associate it with the active tab.
4. Write KQL and press `F5` or `Shift+Enter`.
5. Explore the table, select a visualization, pin the query, or schedule it.

The initial workspace includes a local Help-cluster schema snapshot, so editor intelligence is available before the first connection is added.

After the main window opens, the application makes one unauthenticated request to the official GitHub `releases/latest` endpoint. When a newer stable release exists, a small **Update** button appears in the top-right toolbar and opens the official release page. Open Kusto Explorer does not download or install updates automatically, and an offline or unavailable GitHub endpoint does not interrupt startup.

## Keyboard Essentials

| Shortcut | Action |
| --- | --- |
| `F5` or `Shift+Enter` | Run the query block at the caret |
| `Esc` or `Shift+F5` | Cancel the active query |
| `F1` | Show or refresh modeless help, with official Microsoft Learn links when available |
| `Ctrl+O` | Import one or more `.kql` files into new query tabs |
| `Ctrl+Space` | Open schema-aware completion |
| `Ctrl+Enter` | Insert a new line and pipe |
| `Ctrl+Shift+F` | Search titles and KQL across open tabs |
| `F6` | Move focus through major workbench regions |

Additional bindings follow the [Kusto.Explorer keyboard shortcut reference](https://learn.microsoft.com/kusto/tools/kusto-explorer-shortcuts?view=azure-data-explorer&preserve-view=true) when the corresponding feature exists.

## Local Data And Security

Application state lives under the platform's local application-data directory. On Windows, that is `%LocalAppData%\OpenKustoExplorer`; on macOS, it is `~/Library/Application Support/OpenKustoExplorer`.

| File | Contents |
| --- | --- |
| `connections.json` | Cluster and database catalog plus cached schemas; no credentials |
| `documents.json` | Open tabs, text, caret positions, groups, colors, targets, and formatting rules |
| `dashboards.json` | Dashboard definitions, shared time ranges, widget KQL, layout, refresh, and themes |
| `automations.json` | Schedules, notification settings and endpoint sources, and bounded run history |
| `settings.json` | Theme, density, text size, AI provider metadata, and assistant defaults; never API keys |
| `graph.db` | Named graph generations, observations, relationships, and evidence |
| `local-workspaces/` | Desktop Localhost catalog and typed column-oriented table payloads |

The Web host stores Localhost data under `OpenKustoExplorer:LocalRoot`, `OPENKUSTO_LOCAL_ROOT`, or the platform-local `OpenKustoExplorer/web-local-workspaces` fallback. Each workspace directory is partitioned by a SHA-256 hash of the stable tenant-qualified account identity. Catalog, query, import, federation, sharding destination, deletion, and recorded-session routes all resolve that owner partition server-side. Recording uses authenticated, antiforgery-protected, cancellable operation requests rather than replacing a Browser-owned datastore snapshot. Raw imports and recording requests are capped at 64 MiB; imports are staged in a temporary server file. Deployments remain responsible for filesystem encryption, backup, retention, and aggregate disk quotas.

- Authentication tokens and account photos remain in memory for the current process.
- SMTP credentials are read only from `OPENKUSTOEXPLORER_SMTP_USERNAME` and `OPENKUSTOEXPLORER_SMTP_PASSWORD`.
- Environment-backed webhook URLs are resolved only for delivery and are never written to local state.
- Kusto Explorer import excludes credentials, query history, cached result payloads, and source application settings.
- Copilot result, graph, Learn MCP, and Azure MCP sharing are independently gated.
- Recorded sessions and exported `.okesession` archives are unencrypted and may contain sensitive query text and retained result values. Delete sensitive sessions explicitly from the Sessions workspace and protect exported archives in transit and at rest. Result rows are available to the assistant only through consented, session-pinned tools with strict row and output bounds.

## Architecture

```mermaid
flowchart LR
  Desktop["Avalonia Desktop host"] --> Shared["Shared Avalonia workbench"]
  Web["Blazor frontend"] --> Browser["Avalonia Browser / WASM"]
  Browser --> Shared
  Shared --> Presentation["Presentation / MVVM"]
  Desktop --> Infrastructure["Infrastructure adapters"]
    Presentation --> Application["Application contracts and workflows"]
  Infrastructure --> Application
  Desktop --> Localhost["Kusto-Loco + durable local workspace"]
  Web --> BFF["Authenticated owner-scoped BFF"]
  BFF --> Localhost
    Application --> Domain["Kusto schema domain"]
    Application --> Graph["Graph model and query engine"]
    Infrastructure --> ADX["Azure Data Explorer"]
    Infrastructure --> Local["JSON + Localhost + graph SQLite state"]
    Infrastructure --> Copilot["GitHub Copilot / Azure OpenAI / OpenAI + optional MCP"]
```

| Project | Responsibility |
| --- | --- |
| `OpenKustoExplorer.Agents` | Host-only Agent Framework coordination, independent review, scoped tools, MCP/skills, public research, and bounded recovery |
| `OpenKustoExplorer.Domain` | Immutable Kusto schema model |
| `OpenKustoExplorer.Application` | Use-case contracts and durable definitions |
| `OpenKustoExplorer.Graph` | Graph domain, bounded queries, and layout contracts |
| `OpenKustoExplorer.Kusto` | Shared ADX REST execution, schema parsing, and KQL language intelligence |
| `OpenKustoExplorer.Local` | Durable Localhost catalog, importers, Kusto-Loco execution, sharding, and federation |
| `OpenKustoExplorer.Infrastructure` | Desktop authentication, persistence, graph SQLite, import, and AI provider adapters |
| `OpenKustoExplorer.Presentation` | Workbench state, commands, projections, and view models |
| `OpenKustoExplorer.Avalonia` | Shared workbench XAML, editor, controls, charts, graph rendering, and themes |
| `OpenKustoExplorer.Desktop` | Native window, desktop composition, notifications, and process integration |
| `OpenKustoExplorer.Browser` | WebAssembly entry point and browser-safe service composition |
| `OpenKustoExplorer.Web.Hosting` | Reusable authenticated BFF, owner-scoped Localhost workspaces, and gateway endpoints |
| `OpenKustoExplorer.Web` | Interactive-server Blazor shell, same-origin hosting, and isolation headers |

The solution uses dependency injection in-process. JSON is handled through explicit trimming-safe readers and writers, and release builds enforce trimming and Native AOT analysis.

Dependencies are centrally managed in [Directory.Packages.props](Directory.Packages.props). The `UpstreamCompatibility` group records verified binary constraints: Kusto-Loco's Parquet adapter requires Parquet 5.6.1 rather than 6.x, ClosedXML requires SixLabors.Fonts 1.0.1 rather than 3.x, and Avalonia Browser requires the SkiaSharp 3.119.4 managed/native family rather than 4.x. Forced major upgrades of these dependencies fail real import or WASM startup tests; remove the compatibility pins only after their upstream adapters support the newer APIs and native ABI.

Browser automation retains Playwright 1.55.1 because newer stable releases failed Windows WebKit validation. See [Browser validation](tests/OpenKustoExplorer.BrowserSmoke/README.md) for the compatibility evidence and the required upgrade checks.

### Agent Workflows

Choose **Agent** (marked **Beta**) beside **Ask** and describe the outcome you want. Agent tracks the requested deliverables rather than treating every request as an investigation. Writing, fixing, or explaining KQL does not require execution or an investigation time picker. Query proposals are checked locally against the intended schema, repaired from diagnostics when possible, and presented with **Apply to original tab**, **Append**, and **Open in new tab** actions. Proposals identify their target and distinguish schema validation from an actual executed preview. Applying to an edited, closed, or retargeted originating tab is rejected without changing existing work.

When actual query execution is needed, Agent obtains the user's time window before dispatch. Relative durations such as "the last seven days" and ISO date ranges such as "from 2026-10-01 to 2026-10-07" are recognized from the prompt; otherwise a question appears at the execution boundary. Metadata and authoring are not blocked by that question in advance. Ambiguous or out-of-bounds answers are clarified rather than guessed. Loaded schemas, open-tab tools, available graph tools, public research, bundled skills, and enabled/trusted/reviewed extensions are offered without a setup checklist. Each KQL execution requires an inline approval by default. Use `/yolo` or the query-permission selector to allow queries automatically for the current conversation; `/yolo off` restores per-query approval, and a new conversation resets it. Query count, read-only policy, absolute UTC bounds, and independent sharing/publication decisions still apply.

The Agent sidebar includes a persistent notice describing the workspace data available to the agent and the remaining approvals. **Agent settings** is an inline collapsible panel, closed by default, not a scrolling popup. It groups opt-in agent history, tools/skills, and saved goals; import and definition-review controls stay collapsed until needed. Enabled reviewed extensions are available automatically, without another per-run checkbox. Query permissions remain next to the composer, and questions or approvals collapse the settings panel to keep the pending decision visible.

The transcript retains prompts, streamed public narration, tool activity, questions and answers, exact approvals, and requested artifacts. Enter sends; Shift+Enter inserts a newline. Send a message during work to steer the next action; an undispatched action is reconsidered, and completed work is not replayed. The agent can ask a clarification question and wait for the answer in the same composer. These are public progress summaries, not private model reasoning. One goal worker produces and verifies the requested outputs. Observed findings, executed previews, dashboard/graph work, and external evidence receive independent review; ordinary locally validated query authoring does not require an investigator/reviewer chain. Missing deliverables or reviewer defects trigger bounded correction attempts and remain explicitly partial if unresolved. A successful exploratory query or a report alone cannot complete a separately requested query or dashboard. No shell, arbitrary code, recursive agent spawning, or unattended job scheduler is exposed.

Pending questions appear in a pinned bubble immediately above the chat composer. Choose one of two or three suggested answers, or enter a custom answer, then select **Continue** or press Enter. Nothing is selected automatically and selection alone does not resume the agent. Shift+Enter inserts a newline in a custom answer. The initial time question offers 24 hours, 7 days, and 30 days; later questions use the agent's own suggestions. Older free-text questions remain supported. While a question is pending the normal composer is disabled, cancellation remains available, and submitted questions/answers stay in the transcript.

Agent messages use distinct user/agent bubbles and render Markdown headings, emphasis, lists, tables, links, and fenced code blocks as native controls. Status updates are plain text, with useful goal, cluster/database and task context instead of raw tool-name detail boxes. Questions pause dependent work until an answer is received. URL approvals name the exact destination with **Approve** and **Reject** actions; rejection prevents access, and sharing fetched content with AI remains a separate decision. Rendering does not execute HTML or load remote images; supported links open only after a user click.

The period chosen in chat is retained for follow-ups in that conversation. Ask for a longer period and the agent can request an exact expanded UTC window with `request_time_window` (up to 720 hours/30 days). Expanding an active run always requires independent approval, including in `/yolo` mode. The original end time, targets, table mappings, sharing decisions, query count, and active-time budget stay unchanged. Approval changes the admitted range for subsequent queries and does not itself execute a query.

Query authoring leaves the current document unchanged until an explicit proposal action. Follow-ups can read retained structured task state and exact bounded pages of prior query drafts, rather than relying solely on truncated transcript text. New conversations clear that context. Completed or partial investigative findings with query receipts still open an ordinary autosaved KQL tab containing the goal, reviewed analysis, exact executed queries, target/time/outcome receipts, bounded result previews, limitations, and external references. The last retained query result appears in the result grid without another backend call. Dashboard/graph proposals and non-investigative answers do not automatically navigate to an investigation tab.

Desktop Copilot uses a thin `IChatClient` bridge over the existing pinned Copilot SDK, with explicit turn abort before canceled sessions detach. The pinned framework Copilot adapter passed create/resume setting checks but did not abort active inference on cancellation, so it is retained only for compatibility tests. Agent Framework still owns agents, skills, and the guarded function boundary. Resume reconstructs fresh provider context from approved retained evidence, task state and query proposals, not a private Copilot transcript. Older investigation checkpoints remain readable.

- **Dashboards:** preview every widget through an actual approved query, then stage the existing dashboard definition. Publishing and enabling its five-minute refresh require a separate exact review.
- **Investigations:** inspect schemas and real stored-function definitions, query approved targets, and distinguish successful, failed, canceled, limited, and uncertain evidence. Discovering a new cluster requires approval; its connections remain run-local until separately saved to Explorer.
- **Graph enrichment:** inspect an isolated bounded copy, evaluate routes, and map actual retained raw-row cells into observed relationships. Publication checks the original named graph, generation, and observation revision atomically and never changes the active graph. Routes are undirected connectivity in the bounded projection, not proof of causality or valid-time relationships; source properties and history are not fully copied.
- **Workspace context:** open-tab tools are available immediately; the conversation requests independent query-text, result, and graph-sharing consent when first needed. Reading does not navigate. Current editor text stays distinct from the last executed query and target; fixed string/JSON operations use full retained primary cells and preserve source lineage, rather than processing clipped model previews.
- **Public research:** bounded HTTPS text/JSON fetch and RSS search are available without a setup toggle. Public search terms, each outbound URL/query, and response sharing require independent inline review. Private goals or workspace data are not implicitly approved search briefs. No cookies, cloud credentials, private destinations, redirects, writes, or active downloads are allowed. External references are not OKE-observed query evidence.

Query admission is deliberately conservative: one semantically resolved read-only expression over exact approved table/time mappings. Management commands, arbitrary stored-function execution, external/plugin sources, cross-cluster references, and unrestricted federation/sharding are not admitted. Graph staging accepts at most 20 unchanged raw rows. Query evidence retains at most 500 primary rows and 2 MiB per result, with at most eight nonempty result payloads; model projections are smaller and explicitly limited. Missing or bounded evidence is not proof of absence.

**Retain sensitive approved evidence for explicit resume** is opt-in. Retained JSON is not encrypted and contains validated query proposals, task receipts, approved query/result data, public reports, scope, budgets, and dispatch receipts, not provider credentials or private SDK reasoning. Loading a checkpoint executes nothing. Resume requires a new decision, fresh provider sessions, the original provider/model and remaining budgets, and current local-context consent. Pending dispatch is treated as uncertain; uncertain queries and connector actions are never automatically replayed. A different graph or unrelated graph revision requires a newly reviewed run.

### MCP And Skills

Agent extensions are user-managed, never model-managed. Import creates a disabled definition. Definition/startup trust, capability inspection, enablement, payload disclosure, invocation, and response sharing are separate gates. Chat runs automatically include exact versions of already trusted, reviewed, enabled definitions; they do not grant new trust. Changed definitions or schemas require review again; revocation cancels selected running leases. Portable exports contain neither credentials nor trust/enablement.

Skills use standard `SKILL.md` packages with bounded text resources, imported from explicitly selected text or ZIP files. The Agent Framework parses reviewed packages; script tools, hooks, unsafe paths, links, and package-driven permission grants are not allowed. Three bundled packages cover dashboards, behavior investigations, and graph enrichment.

Remote MCP uses the official SDK with exact HTTPS endpoint policy, dedicated `OKE_MCP_` credential references, bounded transport, and individually selected tools/fixed text resources. Reference and regex JSON Schema constructs require a specialized bounded adapter and are rejected by the generic connector. Server annotations do not prove read-only behavior; review tool effects independently. Opaque downstream work has a separate call budget and is not counted as an OKE-controlled KQL request.

Desktop additionally supports independently trusted, installed stdio executables pinned by SHA-256. They run with the user's permissions, **not in a sandbox**, with a reduced environment, dedicated referenced secrets, isolated working directory, bounded streams, and captured-child cleanup. Import does not install or start a program. Web never starts user-configured processes.

Web operators must allow the exact server-resolved owner, endpoint, credential reference, tools, and resources before connector inspection. For example, merge this host-owned configuration with the existing Web AI configuration and set `OKE_MCP_INTEL` only in the host environment:

```json
{
  "Agent": {
    "Connectors": {
      "intel": {
        "Endpoint": "https://intel.example/mcp",
        "Owners": ["server-resolved-tenant-qualified-account-id"],
        "BearerTokenReference": "OKE_MCP_INTEL",
        "ReadOnlyTools": ["lookup"],
        "Resources": ["intel://reference"]
      }
    }
  }
}
```

Owner identifiers and storage roots cannot be supplied by browser requests. Optional operator `PrivateAddresses` are exact independently approved private MCP destinations, never ordinary public-research exceptions; loopback, link-local, and metadata destinations remain prohibited.

Deterministic [Agent tests](tests/OpenKustoExplorer.Infrastructure.Tests/Agents) exercise actual SDK goal completion/review, non-executing query validation and repair, query/evidence policy, HTTP and captured-process stdio MCP, skills, cancellation and recovery without live credentials. Authenticated Web tests cover ownership, antiforgery, query proposal transport, one-use continuation and host connector policy. Browser smoke covers actual WASM context, approvals, query proposal application and report handling on desktop/mobile viewports. These managed/synthetic checks do not replace live provider compatibility or an actual Native AOT publish/run gate.

## Build And Verify

See the [agent guide](AGENTS.md) for task-to-project routing and critical development constraints. Use the local validation entry point for focused feedback, static analysis, or complete managed checks:

```powershell
pwsh ./scripts/Validate-Changes.ps1 -Project Presentation -Filter FullyQualifiedName~MainWindowViewModelTests
pwsh ./scripts/Validate-Changes.ps1 -Mode Full
```

Fast mode accepts one or more test-project names (`Application`, `Architecture`, `Domain`, `Graph`, `Infrastructure`, `Local`, `Presentation`, or `Web`). It checks changed C# formatting, restores/builds the selected projects, runs the requested tests, and always builds/runs architecture tests unfiltered. `-Include <paths>` narrows formatting; omitted paths are discovered from staged, unstaged, and untracked changes. Use `-Plan` to inspect commands without running checks, or `-Configuration Debug` when needed.

Full mode restores the WebAssembly workload and solution, runs script regression tests and static analysis, verifies all formatting, builds without warnings, runs unfiltered managed tests, and enforces the coverage policy in `coverage-thresholds.json`: 75% global line coverage, 50% global branch coverage, and measured per-assembly floors. Collection includes all eight managed test projects and thirteen runtime assemblies, including shared Avalonia, Kusto, Portable, Web code, and the agent runtime. Browser/WASM execution is checked separately through Playwright. No validation mode publishes or launches the application.

Presentation tests include a collection-owned headless Avalonia dispatcher that opens the production workbench and tests keyboard run/cancel, saved-tab/editor synchronization, runtime automation names, and focus navigation. Desktop authentication tests use an internal MSAL adapter with deterministic account/token operations; they require no live sign-in or ADX credentials.

Browser CI also compares checked-in desktop/mobile pixel baselines for pinned Chromium and WebKit on Windows. Releases wait for both browser smoke and visual checks. A separate nightly/manual workflow enforces sustained latency and post-GC memory-growth budgets. Commands, baseline review, engine limitations, and calibration guidance are in the [browser test guide](tests/OpenKustoExplorer.BrowserSmoke/README.md).

CI runs a fail-closed direct/transitive NuGet vulnerability audit, formatting, warning-free builds, tests, Native AOT smoke execution, desktop publication on Windows, Linux, Apple Silicon macOS, and Intel macOS, and a real Chromium WebAssembly smoke test. CodeQL separately analyzes C# security and quality on pull requests, main pushes, and a weekly schedule. Dependabot checks centrally managed NuGet packages and GitHub Actions weekly, grouping compatible minor/patch updates while leaving major updates for individual review. Every successful push event to `main` then creates one stable GitHub release and matching source tag; pull requests, manual CI runs, and failed builds create neither.

### Static Analysis

Static mode requires the pinned .NET SDK with the WebAssembly workload already installed, PowerShell 7.4 or newer, and Node 20.19+, 22.13+, or 24+. CI uses Node 24.22.0. It restores the solution's analysis inputs and builds only the metrics utility, not application executables. Local static validation does not install or update machine workloads; CI restores its workload explicitly. Fast mode remains independent of the Node and PowerShell analyzer tools.

```powershell
Push-Location tests/OpenKustoExplorer.BrowserSmoke
npm ci --ignore-scripts --no-audit --no-fund
Pop-Location
pwsh ./scripts/Validate-Changes.ps1 -Mode Static
pwsh ./scripts/Validate-Changes.ps1 -Mode Static -Plan
```

`-Plan` lists commands without running checks, restoring tools, or downloading dependencies. Individual checks can also be selected through `scripts/Invoke-StaticAnalysis.ps1 -Check PowerShell`, `JavaScript`, `Workflows`, `Duplication`, or `Complexity`.

| Check | Policy |
| --- | --- |
| PSScriptAnalyzer 1.25.0 | Blocks focused correctness and security findings configured in [the PowerShell settings](scripts/PSScriptAnalyzerSettings.psd1) |
| ESLint 10.12.0 | Blocks JavaScript correctness errors; complexity and nesting remain advisory |
| actionlint 1.7.12 | Blocks invalid workflow syntax, expressions, action inputs, and job dependencies |
| jscpd 5.4.1 | Reports duplicated C#, JavaScript, and PowerShell without blocking on existing duplication; tool failures still fail validation |
| Roslyn Code Metrics 5.6.0 | Blocks new members above cyclomatic complexity 15 and increases above the explicit limits in [the complexity baseline](code-complexity-baseline.json) |

Reports are written under `artifacts/static-analysis/complexity` and `artifacts/static-analysis/duplication`; CI uploads JSON and Markdown reports and adds a concise job summary. Generated code, dependencies, and build outputs are excluded. PSScriptAnalyzer and actionlint restore into the ignored tools cache without changing global installations; actionlint archives are SHA-256 verified before extraction.

Review the reports before changing a baseline. Intentional exceptions, including explicit public-IP exclusions and recording mutation dispatch, retain their justifications. A baseline update must be explicit and reviewed; normal validation and CI never regenerate it:

```powershell
pwsh ./scripts/Invoke-StaticAnalysis.ps1 -Check Complexity -UpdateComplexityBaseline
```

### Performance Tracing

Set `OPENKUSTOEXPLORER_PERF_LOG` to an output path before launching the app to capture startup, result projection, workspace switching, dashboard, automation, recorded-session, and graph timings. Records are buffered and flushed on normal shutdown as tab-separated timestamp, operation, duration, item count, managed-memory, and working-set fields. The trace contains stable operation names and counts, not query text or workspace labels.

```powershell
$env:OPENKUSTOEXPLORER_PERF_LOG = "$PWD\artifacts\performance\profile.tsv"
dotnet run --project src/OpenKustoExplorer.Desktop
```

The same durations are emitted from the `OpenKustoExplorer.Performance` `System.Diagnostics.Metrics` meter for compatible runtime diagnostics tools.

## Automatic Releases

`VersionPrefix` in `Directory.Build.props` is the floor for the current release series. CI derives a deterministic patch version from first-parent `main` history and passes it to every build and publish command, so the packaged assembly and generated `vMAJOR.MINOR.PATCH` tag always agree. The first commit carrying a new floor receives that exact version; later main commits increment its patch component. A push containing several commits or a failed earlier release can therefore leave unused patch numbers, but published SemVer ordering remains monotonic.

For a breaking release, bump the major floor before merging the breaking-change pull request:

```powershell
pwsh ./scripts/Bump-MajorVersion.ps1
```

Review and commit the resulting `Directory.Build.props` change in that pull request. For example, a `1.x` floor becomes `2.0.0`; that merge publishes `v2.0.0`, and subsequent successful main pushes publish `v2.0.1`, `v2.0.2`, and so on. Use `-WhatIf` to preview the change. A merge commit or squash merge naturally places the new floor on the release commit. When using rebase merge, make the version-floor change the final commit so that earlier rebased commits do not intentionally advance the patch component. Do not run the bump only after the breaking changes have already merged, because their automatic patch release will already have been created.

The release job begins only after all four platform and architecture quality jobs pass. It attaches versioned Windows, Linux, Apple Silicon macOS, and Intel macOS Native AOT archives plus separate symbol archives, creates the source tag at the triggering main commit, and reconciles the highest stable SemVer as GitHub's latest release. CI never edits or commits version files back to `main`. Repository policy must allow the release job's scoped `contents: write` permission, and published main history should not be force-rewritten.

## Publish Native AOT Manually

Manual local publications use the current `VersionPrefix`; official releases are produced by CI as described above.

Windows x64:

```powershell
dotnet publish src/OpenKustoExplorer.Desktop `
  --configuration Release `
  --runtime win-x64 `
  --output artifacts/desktop `
  -warnaserror
```

Linux x64 must be published on Linux because Native AOT does not cross-compile:

```bash
dotnet publish src/OpenKustoExplorer.Desktop \
  --configuration Release \
  --runtime linux-x64 \
  --output artifacts/desktop \
  -warnaserror
```

macOS must be published on macOS. Use `osx-arm64` for Apple Silicon or `osx-x64` for Intel, then stage the Native AOT output as a Finder-launchable application bundle:

```bash
runtime=osx-arm64
version="$(pwsh ./scripts/Resolve-ReleaseVersion.ps1 -VersionFloorOnly)"
dotnet publish src/OpenKustoExplorer.Desktop \
  --configuration Release \
  --runtime "${runtime}" \
  --output artifacts/desktop \
  -warnaserror
pwsh ./scripts/New-MacOSApplicationBundle.ps1 \
  -PublishRoot artifacts/desktop \
  -BinaryStagingRoot artifacts/release-staging/binaries \
  -SymbolStagingRoot artifacts/release-staging/symbols \
  -Version "${version}"
```

The staged application is `artifacts/release-staging/binaries/OpenKustoExplorer.app`. Official macOS release ZIPs place this application at the archive root and publish Native AOT symbols separately for the matching architecture. The application is currently neither Developer ID signed nor notarized, so macOS may require approval through Finder's **Open** action or **Privacy & Security** settings on first launch.

The published bundle is self-contained; the target machine does not need a separate .NET runtime.

## Current Boundaries

- The web host uses Microsoft Entra authentication and a same-origin BFF for live ADX, Localhost, recorded-session, and Azure OpenAI requests. Connections, documents, dashboards, automations, and graphs remain account-partitioned in browser storage; recorded investigations live in the authenticated owner's server-side Localhost workspace.
- Web application settings expose browser storage usage, persistence status, partition-scoped backup/restore, recovery archives for unreadable records, and a clear-data action.
- Interactive query results are materialized up to 10,000 rows; export and visualization operate on that bounded result.
- One `.kql` import processes up to 100 files of at most 1 MiB each; UTF-8 and BOM-marked UTF-16 are supported.
- Session recording persists up to 500 rows from the primary result table per execution and labels capped executions as limited; secondary result tables are not retained.
- Generated pivot queries currently require one cluster/database and conservative direct table-column lineage.
- Scheduled automations run while Open Kusto Explorer is open and catch up at most one missed occurrence.
- Every graph generation is limited to 25,000 entities and 100,000 relationships on both Desktop and Web.
- Historical graph views are read-only, and all graph rendering/query operations enforce explicit bounds.
- Native AOT desktop bundles must be published on their target operating system.

## Contributing

Keep changes focused, preserve the project boundaries above, and include tests proportional to the behavior being changed. A contribution is ready when formatting, the warning-free Release build, the full test suite, and relevant Native AOT checks pass.

Screenshots use synthetic sample data and reserved example identities; no production data or credentials are included.
