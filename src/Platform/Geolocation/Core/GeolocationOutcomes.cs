using System;
using System.Collections.Generic;
using Synthetic.Platform.Revit;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Pure DTO describing a Revit level for vertical datum reference selection.
    /// </summary>
    public sealed class RevitLevelInfo
    {
        public RevitLevelInfo()
        {
        }

        public RevitLevelInfo(string name, double internalElevationFeet)
        {
            Name = name;
            InternalElevationFeet = internalElevationFeet;
        }

        public string Name { get; set; } = string.Empty;
        public double InternalElevationFeet { get; set; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitGeolocationAdapter.ReadContext"/>.
    /// </summary>
    public sealed class GeolocationReadContextOutcome
    {
        public bool Succeeded { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public string? ErrorMessage { get; set; }
        public string DocumentTitle { get; set; } = string.Empty;
        public bool IsReadOnly { get; set; }
        public bool IsWorkshared { get; set; }
        public GeolocationStorageState StorageState { get; set; } = GeolocationStorageState.None;
        public GeolocationAnchor? StoredAnchor { get; set; }
        public int StoredSchemaVersion { get; set; }
        public string? RawStoredJson { get; set; }
        public IReadOnlyList<RevitLevelInfo> Levels { get; set; } = Array.Empty<RevitLevelInfo>();
        public double NativeLatitudeDegrees { get; set; }
        public double NativeLongitudeDegrees { get; set; }
        public double NativeTrueNorthDegrees { get; set; }
        public double ActiveLocationEastWestFeet { get; set; }
        public double ActiveLocationNorthSouthFeet { get; set; }
        public double ActiveLocationElevationFeet { get; set; }
        public GeolocationTransform3D SharedToInternalTransform { get; set; } = GeolocationTransform3D.Identity;
        public double SurveyPointSharedEastFeet { get; set; }
        public double SurveyPointSharedNorthFeet { get; set; }
        public double SurveyPointSharedElevationFeet { get; set; }
        public string? ActiveSiteName { get; set; }
        public string? GeoCoordinateSystemId { get; set; }
        public string? PlaceName { get; set; }
        public string? ProjectAddress { get; set; }
        public int SiblingSiteCount { get; set; }
        public IReadOnlyList<GeolocationAcquireCandidate> AcquireCandidates { get; set; } = Array.Empty<GeolocationAcquireCandidate>();
    }

    /// <summary>
    /// Classifies the origin of a candidate model for Acquire Geolocation Anchor.
    /// </summary>
    public enum GeolocationSourceKind
    {
        LinkedModel = 0,
        OpenUnlinkedDocument = 1
    }

    /// <summary>
    /// Read-only snapshot of a loaded linked model instance or open unlinked project document
    /// discovered during <see cref="IRevitGeolocationAdapter.ReadContext"/>.
    /// </summary>
    public sealed class GeolocationAcquireCandidate
    {
        public GeolocationSourceKind SourceKind { get; set; }
        public string DocumentTitle { get; set; } = string.Empty;
        public string? DocumentUniqueId { get; set; }
        public string? LinkInstanceName { get; set; }
        public bool IsSharedCoordinates { get; set; }
        public string? SharedSiteName { get; set; }
        public GeolocationStorageState StorageState { get; set; } = GeolocationStorageState.None;
        public int StoredSchemaVersion { get; set; }
        public GeolocationAnchor? StoredAnchor { get; set; }
        public double NativeTrueNorthDegrees { get; set; }
        public GeolocationTransform3D LinkInstanceTransform { get; set; } = GeolocationTransform3D.Identity;
        public GeolocationTransform3D SharedToInternalTransform { get; set; } = GeolocationTransform3D.Identity;
        public bool HasReflection { get; set; }

        public bool HasValidAnchor =>
            StorageState == GeolocationStorageState.Valid && StoredAnchor != null;

        public bool IsNewerSchemaVersion =>
            StorageState == GeolocationStorageState.NewerSchemaVersion;

        public bool IsSelectable =>
            HasValidAnchor;

        public string DisplayLabel
        {
            get
            {
                string sourcePrefix = SourceKind == GeolocationSourceKind.LinkedModel
                    ? (IsSharedCoordinates ? "Linked (Shared)" : "Linked (Unshared)")
                    : "Open Model (Unlinked)";

                string name = string.IsNullOrWhiteSpace(LinkInstanceName)
                    ? DocumentTitle
                    : $"{DocumentTitle} [{LinkInstanceName}]";

                if (HasReflection)
                {
                    return $"{sourcePrefix}: {name} [Mirrored - Unsupported]";
                }

                if (IsNewerSchemaVersion)
                {
                    return $"{sourcePrefix}: {name} [Schema v{StoredSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion}]";
                }

                if (!HasValidAnchor)
                {
                    return $"{sourcePrefix}: {name} [No Saved Anchor]";
                }

                return $"{sourcePrefix}: {name}";
            }
        }
    }

    /// <summary>
    /// Outcome returned by <see cref="GeolocationAcquireEngine.AcquireFromCandidate"/>.
    /// </summary>
    public sealed class GeolocationAcquireOutcome
    {
        public bool Succeeded { get; set; }
        public bool RequiresUnlinkedConfirmation { get; set; }
        public string? WarningMessage { get; set; }
        public string? ErrorMessage { get; set; }
        public GeolocationAnchor? AcquiredAnchor { get; set; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitGeolocationAdapter.SaveAnchor"/> and <see cref="IRevitGeolocationAdapter.DeleteAnchor"/>.
    /// </summary>
    public sealed class GeolocationMutationOutcome
    {
        public bool Succeeded { get; set; }
        public string? ErrorMessage { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public bool IsReadOnlyError { get; set; }
        public bool IsWorksharingError { get; set; }
        public FailureProcessingReport? FailureReport { get; set; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="IRevitGeolocationAdapter.SyncToRevit"/>.
    /// </summary>
    public sealed class GeolocationSyncOutcome
    {
        public bool Succeeded { get; set; }
        public string? ErrorMessage { get; set; }
        public bool IsUnsupportedDocument { get; set; }
        public bool IsReadOnlyError { get; set; }
        public bool IsWorksharingError { get; set; }
        public FailureProcessingReport? FailureReport { get; set; }
        public GeolocationAnchor? UpdatedAnchor { get; set; }
        public bool UsedNativePreserveApi { get; set; }
        public string? GeoCoordinateSystemId { get; set; }
        public int SiblingSiteCount { get; set; }
    }
}
