using System;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Dedicated project-only Extensible Storage schema for <see cref="GeolocationAnchor"/>.
    /// Strictly excluded from <c>SettingsModuleRegistry</c> and Firmwide Settings sync.
    /// </summary>
    public static class SyntheticGeolocationStorage
    {
        private static readonly Guid SchemaGuid = new Guid("9e6b2c1a-4f3d-4a8e-b7c1-3d5e7f9a1b2c");

        /// <summary>
        /// Gets the schema name for project-only geolocation storage.
        /// </summary>
        public const string SchemaName = "SyntheticGeolocationStorage";

        /// <summary>
        /// Gets the DataStorage element name used to hold the project geolocation anchor.
        /// </summary>
        public const string DataStorageName = "Synthetic_GeolocationAnchor";

        /// <summary>
        /// Gets the field name storing the UTF-8 JSON payload.
        /// </summary>
        public const string JsonDataFieldName = "JsonData";

        /// <summary>
        /// Looks up the schema without creating or registering it.
        /// </summary>
        public static Schema? LookupSchema()
        {
            return Schema.Lookup(SchemaGuid);
        }

        /// <summary>
        /// Retrieves the existing schema or constructs and registers it if missing.
        /// </summary>
        public static Schema GetOrCreateSchema()
        {
            Schema? schema = Schema.Lookup(SchemaGuid);
            if (schema != null && schema.IsValidObject)
            {
                return schema;
            }

            SchemaBuilder builder = new SchemaBuilder(SchemaGuid);
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetSchemaName(SchemaName);
            builder.SetDocumentation("Project-only JSON storage for Synthetic Geolocation Anchor.");
            builder.AddSimpleField(JsonDataFieldName, typeof(string));
            return builder.Finish();
        }
    }
}
