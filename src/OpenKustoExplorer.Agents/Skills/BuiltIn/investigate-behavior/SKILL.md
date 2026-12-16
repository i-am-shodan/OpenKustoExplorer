---
name: investigate-behavior
description: "Investigate a described suspicious behavior across approved clusters using testable hypotheses and actual query evidence. Use for behavioral analysis, malware investigation, and telemetry pivots."
---

# Evidence-Driven Behavior Investigation

1. Translate the description into observable features, a bounded time window, identities, expected telemetry, and plausible benign alternatives. Do not equate a keyword match with attribution or causation.
2. Search only explicitly attached tabs. Keep current editor text distinct from the captured executed query, target, execution identifier, and retained primary result.
3. Inspect real permitted schemas and stored function definitions. Unsupported stored/federated/external query forms remain unavailable; report the gap instead of bypassing the policy.
4. Use a cheap coverage/aggregation query before detailed pivots. Let actual returned values determine subsequent queries. Cite successful query evidence IDs and record contradictions and missing telemetry.
5. For JSON/string cells use fixed bounded processing over full retained values, not clipped previews. JSON paths are explicit arrays of property names/indices. Preserve null, missing, invalid, and limited states plus source cell lineage. Never execute decoded text or follow embedded URLs automatically.
6. Public research and custom connector results are external claims, not proof that OKE observed an event. Require independent outbound-payload and response-sharing approval; never paste internal rows or indicators into a public search without explicit consent.
7. Stop when evidence supports a reviewed answer, discriminating actions are exhausted, or permissions/limits prevent progress. Distinguish observations, hypotheses, inferences, benign explanations, and data gaps. A bounded empty result does not prove absence.

Use only available approved tools. Do not reveal private reasoning, install software, run scripts, or mutate live work.
