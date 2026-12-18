using System;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Dedicated project-only Extensible Storage schema for <see cref="ViewCameraSidecarStore"/>.
    /// Strictly excluded from <c>SettingsModuleRegistry</c> and Firmwide Settings sync.
    /// </summary>
    public static class SyntheticCameraStorage
    {
        private static readonly Guid SchemaGuid = new Guid("c4a8e217-9b53-4d6e-a12f-7e8c3d905b41");

        /// <summary>
        /// Gets the schema name for project-only camera sidecar storage.
        /// </summary>
        public const string SchemaName = "SyntheticCameraStorage";

        /// <summary>
        /// Gets the DataStorage element name holding per-view camera sidecars.
        /// </summary>
        public const string DataStorageName = "Synthetic_CameraViewSidecars";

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
            builder.SetDocumentation("Project-only JSON storage for Synthetic per-view camera sidecars.");
            builder.AddSimpleField(JsonDataFieldName, typeof(string));
            return builder.Finish();
        }
    }
}
