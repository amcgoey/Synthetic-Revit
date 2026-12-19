# ADR 0012 - Explicit Translator Mapping for Topological Sorting

Status: Accepted (amended for `ParameterFilters` Tier 5 → 6 ordering)
The ImportExecutionRunner previously scavenged the PropertyRegistry to build its dependency graph. With the registry archived, we needed a new way to resolve dependencies without relying on fragile reflection magic. We decided to use Explicit Translator Mapping, driven by a hardcoded, bottom-up 7-tier DAG execution hierarchy (`1`: Primitives -> `2`: Materials -> `3`: Annotations/Parameters -> `4`: Categories -> `5`: System/Element Types -> `6`: ParameterFilters, then ViewTemplates/BrowserOrganizations -> `7`: Views; fallback tiers `8`/`9`), followed by a targeted post-Tier-6 pass inside `ExecuteCommittedBatchGroup` to bind `ViewFamilyType` default templates once Tier 6 View Templates exist.

### Amendment — `ParameterFilters` Ordering (Tier 5 → 6)
`ParameterFilters` previously executed at Tier 4, before `ElementTypes` / `HostObjTypes` (Tier 5), causing cold single-batch imports to fail when `FilterElementIdRule` targets referenced newly imported `FamilySymbol` or `WallType` elements. `ParameterFilters` now registers `tier: 6` in `StandardTypeMetadataRegistry`, and `ImportExecutionRunner.GetWithinTierOrder` orders `ParameterFilterElementModel` (`0`) ahead of other Tier 6 types (`1`, including `ViewTemplates` and `BrowserOrganizations`). This preserves the post-Tier-6 `ViewFamilyType` binding pass while guaranteeing `ElementTypes` / `HostObjTypes` exist before `ParameterFilters`, and `ParameterFilters` exist before `ViewTemplates`.

Consequences:
- The execution order is deterministic and transparent.
- Cold single-batch imports resolve `ParameterFilters` targeting Tier 5 `ElementTypes` / `HostObjTypes` before binding them into Tier 6 `ViewTemplates`.
- It prevents false circular dependencies by strictly adhering to the architectural dependency chain established by the legacy ModelsToSerialize dictionary order.
