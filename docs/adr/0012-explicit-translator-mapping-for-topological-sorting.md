# ADR 0012 - Explicit Translator Mapping for Topological Sorting

Status: Accepted
The ImportExecutionRunner previously scavenged the PropertyRegistry to build its dependency graph. With the registry archived, we needed a new way to resolve dependencies without relying on fragile reflection magic. We decided to use Explicit Translator Mapping, driven by a hardcoded, bottom-up 7-tier DAG execution hierarchy (`1`: Primitives -> `2`: Materials -> `3`: Annotations/Parameters -> `4`: Categories/Filters -> `5`: System/Element Types -> `6`: ViewTemplates/BrowserOrganizations -> `7`: Views; fallback tiers `8`/`9`), followed by a targeted post-Tier-6 pass inside `ExecuteCommittedBatchGroup` to bind `ViewFamilyType` default templates once Tier 6 View Templates exist.
Consequences:
- The execution order is deterministic and transparent.
- It prevents false circular dependencies by strictly adhering to the architectural dependency chain established by the legacy ModelsToSerialize dictionary order.
