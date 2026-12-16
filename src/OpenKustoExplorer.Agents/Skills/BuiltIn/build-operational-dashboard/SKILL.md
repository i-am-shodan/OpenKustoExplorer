---
name: build-operational-dashboard
description: "Build an operational dashboard from approved Kusto schemas and real query previews. Use for dashboard, KPI, trend, and monitoring goals."
---

# Operational Dashboard

1. Clarify the metric, population, dimensions, approved databases, and absolute UTC window. A missing permission or timestamp mapping is a question, not permission to guess.
2. Inspect real table and function metadata. Keep metadata access distinct from row access. Reuse attached query text only within its approved tab scope.
3. Start with inexpensive coverage/count queries. Inspect nulls, timestamp coverage, units, denominator, grouping cardinality, and backend/retention completeness.
4. Preview every exact widget query with execute_query. Preserve the returned evidence identifier. Revise a query only from schema or observed results, and preview it again.
5. Prefer a compact set of useful metrics and trends. Choose a visualization supported by the actual result types; fall back to Table rather than inventing an axis or unit.
6. Stage the existing dashboard JSON through stage_dashboard. The tool is not publication. Explain metric assumptions, source windows, incomplete data, and refresh cost.
7. Give the coordinator evidence-linked proposals. The independent reviewer checks primary results and alternatives; a separate user decision controls publication and ongoing refresh.

Skills are guidance only. They cannot grant query, sharing, network, connector, publication, or code-execution rights.
