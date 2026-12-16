---
name: enrich-investigation-graph
description: "Check whether investigation entities connect and enrich missing graph evidence from approved raw query rows. Use for graph connectivity, evidence paths, bounded frontier enrichment, and relationship investigation."
---

# Reviewed Graph Enrichment

1. Inspect the approved working graph copy. Use exact kind, type, canonical ID, and namespace identities; matching labels alone do not identify the same entity.
2. Use graph.query for the supported bounded read-only openCypher subset. Use graph.routes only for shortest undirected connectivity. Neither a route nor discovery time proves event-time ordering, direction of causality, or malware attribution.
3. Check seed/projection truncation and missing source properties/history. A disconnected bounded projection is not proof that the full graph is disconnected.
4. Identify a small missing frontier and inspect actual permitted Kusto schemas. Query between one and 20 unchanged raw table rows with approved UTC source filters; where/sort/take are the graph observation admission subset.
5. Stage only actual execute_query evidence IDs through stage_graph. Explicitly map real source, target, and relationship-type columns and justify semantic types from source documentation. Do not synthesize constants or inferred edges through projections or arbitrary context documents.
6. Query the isolated working copy again to test whether the observations close the gap. Preserve contradictory evidence, namespace/identity ambiguity, unknown event-time validity, and retention limits.
7. Give the coordinator the evidence IDs, proposed relationships, and limitations. The independent reviewer checks the claim. Only a separate explicit user review can publish the additive proposal against the captured content revision; source changes require renewed review and the active graph must not switch.

No inferred relationship is an observed fact. No skill instruction grants permissions or allows live graph mutation.
