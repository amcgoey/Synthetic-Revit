# ADR 0020 - Canonical Value Equality and Contextual Cross-Document Identity Comparison

Status: Accepted (replaces the prior 5-step-in-`ElementIdModel.Equals()` rule in place; filename preserved for link stability)

`ElementIdModel.Equals()` and `GetHashCode()` define strict, transitive canonical cross-document value equality with zero `Aliases` or cross-step OR fallbacks. Contextual 5-step **Identity Comparison** ([ADR 0015](0015-multi-tiered-identity-resolution-fallback-strategy.md)) moves onto `IPocoIdentityService` and `IIdentityService`, parameterized by `IdentityMatchMode`. Portable parameter and category identities split into dedicated `ParameterIdModel` and self-contained `CategoryIdModel` value objects backed by `BuiltInIdHelper`.

## Context & Problem Statement

Embedding the 5-step fuzzy fallback directly in `ElementIdModel.Equals()` broke core .NET and cross-document transfer invariants:

- Distinct non-empty `UniqueId`s caused `Equals()` to diverge from `GetHashCode()` (which hashed `Name` + `Class` + `Category`), breaking transitivity and dictionary correctness.
- In-memory cross-document transfers (`IsTemplate == false`) trusted positive Doc A `Id`s in Doc B, silently binding references to unrelated elements.
- `FamilySymbol` references lacked `FamilyName` disambiguation when distinct families in the same category shared a type name.
- Parameter and category references lacked dedicated portable identity objects: doc-local `UniqueId`s leaked into shared-parameter serialization, `BuiltInParameter.INVALID` (`-1`) and numeric element names hijacked enum resolution across `Int32` (Revit 2023) / `Int64` (2024–2027), `CategoryIdModel` cached live `Category` and `Document` objects without parent-category scoping, and top-level `CategoryModel`s had no complete resolve/diff/bind lifecycle.

## Decision Outcome

### 1. Canonical `ElementIdModel` Value Equality vs. `SameDocumentComparer`

- **`ElementIdModel` canonical equality (`Equals`, `operator==`, `operator!=`, `GetHashCode`):** Keys strictly on a transitive `CanonicalKey`:
  - `Class`: normalized via `StandardTypeMetadataRegistry.NormalizeClassName`.
  - `BuiltInId`: `Id < -1 ? Id : 0` (excludes `-1` / `INVALID` and non-negative IDs).
  - When `NormalizeToken(Name)` is non-empty: `(HasName: true, Class, Category, FamilyName, Name, BuiltInId)` (`UniqueId` ignored so cross-document copies hash and compare identically).
  - Else when `NormalizeToken(UniqueId)` is non-empty: `(HasName: false, Class, UniqueId)`.
  - Else: `(HasName: false, Class, BuiltInId)`.
  - Excludes `Aliases` and cross-step OR fallbacks; all string comparisons are trimmed via `ElementIdModel.NormalizeToken(string?)` and `StringComparison.OrdinalIgnoreCase`.
- **`FamilyName` disambiguation:** `ElementIdModel.FamilyName` (`[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]`) disambiguates `FamilySymbol` references sharing a type name across families in the same category.
- **Template serialization guards:** `ShouldSerializeId()` keeps `!IsTemplate || Id < 0`. `ShouldSerializeUniqueId()` keeps `!IsTemplate` or `Autodesk.Revit.DB.SharedParameterElement` GUIDs.
- **Opt-in same-document comparer:** Use `ElementIdModel.SameDocumentComparer` when identically named same-document elements must remain distinct (e.g., **Duplicate Merging** rows). It compares non-empty `UniqueId`, else positive `Id > 0`, else falls back to canonical `ElementIdModel.Equals`.

### 2. Contextual `IdentityMatchMode` & 5-Step Identity Comparison

- **`IdentityMatchMode`** controls document-local identifier trust across `IPocoIdentityService` / `PocoIdentityService` and `IIdentityService` / `RevitIdentityService`:
  - `IdentityMatchMode.CrossDocument` (default): skips positive `Id > 0` and falls through distinct non-empty `UniqueId`s to `Name` / `Aliases`.
  - `IdentityMatchMode.SameDocument` (opt-in): trusts positive `Id > 0` when `!IsTemplate` and rejects distinct non-empty `UniqueId`s immediately.
- **5-step order (`PocoIdentityService`):**
  1. Built-in / magic ID (`Id < -1`) + type guard ([ADR 0014](0014-magic-id-intercept-pattern-for-native-api-singletons.md)).
  2. `UniqueId` (ignoring template `UniqueId`s except `SharedParameterElement`) — hard mismatch only in `SameDocument`.
  3. Positive `Id > 0` (`SameDocument` and `!IsTemplate` only).
  4. Case-insensitive trimmed `Name` scoped by `Class`, `Category`, and `FamilyName`.
  5. `Aliases` cross-match (`model.Aliases` ↔ `candidate.Name`, `Aliases` ↔ `Aliases`, `candidate.Aliases` ↔ `model.Name`) within the same scope guards.
- **Class normalization & directional inheritance:** `StandardTypeMetadataRegistry.NormalizeClassName` collapses `Autodesk.Revit.DB.*`, `Autodesk.Revit.DB.Architecture.*`, and bare short names without Revit API dependencies. `ResolveElement` evaluates directional `StandardTypeMetadataRegistry.IsClassAssignableFrom(expectedBaseClass, candidateClass)`; `AreSameIdentity` requires exact normalized class equality to preserve symmetry and transitivity.

### 3. Portable `ParameterIdModel`, `BuiltInIdHelper`, and `ParameterEngine.FindParameter`

- **`ParameterIdModel`:** Pure value object keyed strictly on `(BuiltInParameterName, SharedGuid, Name, StorageType, Id < -1 ? Id : 0)`. `ShouldSerializeId()` keeps `!IsTemplate || Id < -1`.
- **`BuiltInIdHelper`:** Single multi-version seam for Revit 2023 (`Int32`) and 2024–2027 (`Int64`) conversions (`GetIdValue`, `CreateElementId`, `ToElementId`, `TryGetBuiltInParameterName`, `TryGetBuiltInCategoryName`, `TryParseBuiltInParameter`, `TryParseBuiltInCategory`). Rejects `idVal >= -1`, `"INVALID"`, and integer-string element names so numeric names cannot hijack built-in enum resolution.
  - **Amendment (Spec #444):** `BuiltInIdHelper` graduated from **RevitDOM** to `Synthetic.Platform.Revit` ([`BuiltInIdHelper.cs`](../../src/Platform/Revit/Addin/BuiltInIdHelper.cs)) for validated built-in enum parsing and lookup. `GetIdValue`, `CreateElementId`, and `ToElementId` are retired and delegated to `ElementIdExtensions` ([`ElementIdExtensions.cs`](../../src/Platform/Revit/Addin/ElementIdExtensions.cs)); **RevitDOM**'s `ElementIdModel` adapter is renamed to `ElementIdModelExtensions` ([`ElementIdModelExtensions.cs`](../../src/RevitDOM/Addin/Translation/ElementIdModelExtensions.cs)).
- **`IIdentityService.ToParameterIdModel` / `ResolveParameterId`:** Resolves `BuiltInParameterName` → `SharedGuid` (`Guid.TryParse` + `SharedParameterElement.Lookup`; logs a warning on malformed GUID) → negative built-in `Id < -1` → positive `Id > 0` (`SameDocument`, `!IsTemplate`, `is ParameterElement`) → case-insensitive `ParameterElement.Name` (never hijacking a conflicting `SharedParameterElement` GUID).
- **`ParameterEngine.FindParameter`:** Shared live resolver for both **Deep Diff Comparison** and parameter injection: `BuiltInParameterName` → `SharedGuid` (stops without falling through to `Name`; logs malformed-GUID warnings only when `logWarnings: true`) → negative built-in `Id < -1` → positive `Id > 0` (`SameDocument`, `!IsTemplate`, `is ParameterElement`) → `Name` + `StorageType` via `Element.GetParameters(Name)` (case-insensitive fallback, preferring non-shared matches).

### 4. Self-Contained `CategoryIdModel` & Top-Level `CategoryModel` Lifecycle

- **`CategoryIdModel`:** Pure, cache-free value object storing `(Name, BuiltInCategoryName, Id, ParentCategory?)` with zero live `Category` or `Document` references. `ShouldSerializeId()` keeps `!IsTemplate || Id < -1`.
- **Recursive safety:** `Equals`, `GetHashCode`, and `DeepClone()` traverse `ParentCategory` chains with reference-identity cycle tracking and `MaxParentDepth = 16`.
- **`IIdentityService.ToCategoryIdModel` / `ResolveCategory`:** Resolves `BuiltInCategoryName` → negative built-in `Id < -1` → positive `Id > 0` (`SameDocument`, `!IsTemplate`) → parent-scoped `parent.SubCategories` lookup (returns `null` if parent is missing; never crosses unrelated parents) → top-level `OST_*` / `doc.Settings.Categories` lookup (scanning subcategories only when `ParentCategory == null`).
- **Top-level `CategoryModel` lifecycle:** Resolves via `StandardTypeRegistry.ResolveTargetCategory`, binds `CategoryId` in `StandardSerializationEngine.BindResultingElementToModel`, preserves `Name`, and is excluded from `AliasSwapEngine` / `doc.Delete` (`!isCategory` guard per [ADR 0022](0022-unified-6-phase-alias-swap-and-reference-redirection-engine-architecture.md)).

## Consequences

- `ElementIdModel` dictionaries, sets, and WPF bindings uphold strict reflexivity, symmetry, transitivity, and `Equals`/`GetHashCode` parity.
- Cross-document transfers resolve by portable identifiers by default (`IdentityMatchMode.CrossDocument`), while same-document lookups opt into `IdentityMatchMode.SameDocument` or `ElementIdModel.SameDocumentComparer`.
- Built-in enums, shared-parameter GUIDs, custom project parameters, and parent-scoped subcategories round-trip identically across Revit 2023 (`Int32`) and 2024–2027 (`Int64`) without stale Revit object caches or numeric-name collisions.
- `ParameterEngine.FindParameter` keeps **Deep Diff Comparison** and parameter injection aligned while isolating warning emission to injection (`logWarnings: true`).
