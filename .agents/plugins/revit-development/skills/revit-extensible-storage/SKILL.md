---
name: revit-extensible-storage
description: Extensible Storage, Firmwide Settings, and Local User Preferences persistence rules across Synthetic. Use when authoring ISettingModule types, wiring HostSettingsRegistrar and SettingsModuleRegistry, persisting settings via SyntheticSettingsJsonSchema, or purging Revit 2023-2027 StorageUtil.PurgeSchema data.
---

# Revit Extensible Storage & Settings Persistence (`revit-extensible-storage`)

Rung-3 reference for project-stored **Firmwide Settings**, machine-local **Local User Preferences**, and Revit Extensible Storage lifecycle under [CODING_STANDARDS.md](../../../../../CODING_STANDARDS.md) Pattern 9 and [GLOSSARY.md](../../../../../GLOSSARY.md).

## 1. Firmwide Settings vs. Local User Preferences

Route configuration by scope before writing persistence code:

* **Firmwide Settings (`ISettingModule` in Revit `DataStorage`):** Persist project-wide BIM standards and tool configuration shared across workstations via [`SyntheticSettingsJsonSchema`](../../../../../src/Platform/Settings/Addin/SyntheticSettingsJsonSchema.cs) and synchronized linked JSON (`SyncSettings`).
* **Local User Preferences (`*UserPrefsStore` in `%APPDATA%\Synthetic\`):** Persist per-workstation UI convenience state (last output folder, dialog sizes, export toggles) outside the Revit model (exemplified by [`ShadowStudyUserPrefsStore`](../../../../../src/Features/ShadowStudy/Core/Services/ShadowStudyUserPrefsStore.cs)) so normal tool runs leave Undo history clean and trigger zero sync drift.

## 2. Single-Field JSON Standard & Headless `ISettingModule`

* **Single Shared Schema ([`SyntheticSettingsJsonSchema`](../../../../../src/Platform/Settings/Addin/SyntheticSettingsJsonSchema.cs)):** All modern settings persist under one schema (`SchemaName = "SyntheticSettingsJson"`, `Guid = 8a07153a-c85c-444f-9e79-50c117d91e60`) with two `string` fields (`ModuleKey`, `JsonData`) attached to `DataStorage` elements named `"Synthetic_<ModuleKey>"`. Construct `SchemaBuilder` solely inside `src/Platform/Settings/Addin/` (`FitnessRule.SingleSchemaExtensibleStorage`).
* **JSON-Level Evolution:** Handle property additions, renames, and defaults inside C# (`Newtonsoft.Json` attributes/converters and `Defaults()`) rather than adding Revit schemas.
* **Headless `ISettingModule.IsValid()` ([`ISettingModule.cs`](../../../../../src/Platform/Settings/Core/ISettingModule.cs)):** Place every settings POCO in `Core/Settings/` with zero `Autodesk.Revit.*` types (`FitnessRule.InteractiveSliceSeamPurity`) and implement parameterless `IsValid()`. Keep any Revit `Document`-dependent validation in `Addin/Utilities/` extension methods (such as `ViewAutoNumSettingsExtensions.IsValid(doc)`).

## 3. Host-Wired `SettingsModuleRegistry` & `ISettingModuleStore`

1. **Host Registration ([`HostSettingsRegistrar.cs`](../../../../../src/Platform/Host/Addin/HostSettingsRegistrar.cs)):** Wire every synchronized `ISettingModule` into [`SettingsModuleRegistry`](../../../../../src/Platform/Settings/Core/SettingsModuleRegistry.cs) (`SettingsModuleRegistry.Register(...)`) and its **Settings Dashboard** tab into `SettingsTabRegistry` inside `HostSettingsRegistrar.EnsureRegistered()`.
2. **1-to-1 Parity (`FitnessRule.SettingsRegistryTemplateParity`):** Keep `ModuleKey` definitions identical across concrete `ISettingModule` types (excluding `SyncSettings`), `HostSettingsRegistrar`, and [`SyntheticSettings.template.json`](../../../../../src/Platform/Settings/Addin/Defaults/SyntheticSettings.template.json).
3. **Persistence Seam ([`ISettingModuleStore.cs`](../../../../../src/Platform/Settings/Core/ISettingModuleStore.cs)):** Inject `ISettingModuleStore` ([`RevitSettingModuleStore`](../../../../../src/Platform/Settings/Addin/RevitSettingModuleStore.cs) in `Addin/`) into `Core/` ViewModels instead of calling [`SettingsManager`](../../../../../src/Platform/Settings/Addin/SettingsManager.cs) directly. `SettingsManager` executes guarded transactions (`DocumentTransactionExtensions` + `FailurePipelines.ObserveOnly()`), deep-clones `Get<T>()` reads, honors `SettingsRuntimeOptions.SuppressFirmwideDiskFallback`, and emits benign single-line `[SETTINGS_WARNING]` journal comments on recoverable read/sync-drift errors ([`revit-journal-telemetry`](../revit-journal-telemetry/SKILL.md)).

## 4. Schema Creation, Migration & Revit 2023–2027 `StorageUtil.PurgeSchema`

### New Schema GUID Algorithm (Platform/Settings/Addin Only)
When a new Revit schema is genuinely required in `src/Platform/Settings/Addin/`:
1. Format `<SchemaClassName>_YYYYMMDD_HHMMSS` using UTC time.
2. Compute the UTF-8 **MD5 hash** (16 bytes) and construct `new Guid(hashBytes)`.
3. Store the resulting GUID as a `private static readonly Guid` constant.

### Sequential Migration & Revit 2023–2027 Single-Document Dual Cleanup
When retiring legacy schemas (exemplified by [`LegacySettingsMigration.cs`](../../../../../src/Platform/Settings/Addin/LegacySettingsMigration.cs)):
1. **Migrate Sequentially:** Map legacy payloads sequentially (`V1 -> V2 -> V3`) into `SyntheticSettingsJsonSchema` before removing legacy storage.
2. **Purge via [`StorageUtil.PurgeSchema`](../../../../../src/Platform/Revit/Addin/StorageUtil.cs):** In Revit `2023–2027`, `document.EraseSchemaAndAllEntities(schema)` is an instance method scoped to a single `Document`, leaving other open documents untouched and leaving empty `DataStorage` elements behind unless deleted explicitly. Call `StorageUtil.PurgeSchema(schemas, document, eraseSchemaFromDocument)` inside caller-owned scopes ([`revit-transactions`](../revit-transactions/SKILL.md)), which runs a `DocumentTransactionExtensions.ExecuteCommittedBatchGroup` that:
   * Deletes matching `Entity` instances via `element.DeleteEntity(schema)` and deletes now-empty `DataStorage` elements (`element is DataStorage && element.GetEntitySchemaGuids().Count == 0`) in a guarded transaction.
   * Invokes `document.EraseSchemaAndAllEntities(schema)` in a second guarded transaction when `eraseSchemaFromDocument` is `true` (iterating each open writable document when multi-document erasure is requested).
   * Returns a typed [`StoragePurgeOutcome`](../../../../../src/Platform/Revit/Core/StoragePurgeOutcome.cs) (`PurgedSchemas`, `ErasedDocumentSchemas`, `DeletedEntityCount`, `DeletedDataStorageCount`, `Errors`) without swallowing rollback or cleanup failures.
