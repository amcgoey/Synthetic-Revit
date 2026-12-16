using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Synthetic.Platform.Revit;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Revit API implementation of <see cref="IRevitGeolocationAdapter"/> backed by project-only DataStorage.
    /// </summary>
    public sealed class RevitGeolocationAdapter : IRevitGeolocationAdapter
    {
        private const double RadToDeg = 180.0 / Math.PI;
        private const double DegToRad = Math.PI / 180.0;
        private readonly Document _document;

        /// <summary>
        /// Initializes a new instance of the <see cref="RevitGeolocationAdapter"/> class.
        /// </summary>
        public RevitGeolocationAdapter(Document document)
        {
            _document = document ?? throw new ArgumentNullException(nameof(document));
        }

        /// <inheritdoc />
        public GeolocationReadContextOutcome ReadContext()
        {
            if (_document.IsFamilyDocument)
            {
                return new GeolocationReadContextOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    DocumentTitle = _document.Title,
                    IsReadOnly = _document.IsReadOnly,
                    IsWorkshared = _document.IsWorkshared,
                    ErrorMessage = "Project Geolocation is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            List<RevitLevelInfo> levels = new FilteredElementCollector(_document)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .Select(l => new RevitLevelInfo(l.Name, l.Elevation))
                .ToList();

            NativeRevitBaseline baseline = CaptureNativeBaseline(
                out GeolocationTransform3D sharedToInternal,
                out string? placeName,
                out string? projectAddress,
                out int siblingSiteCount);

            var outcome = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                IsUnsupportedDocument = false,
                DocumentTitle = _document.Title,
                IsReadOnly = _document.IsReadOnly,
                IsWorkshared = _document.IsWorkshared,
                StorageState = GeolocationStorageState.None,
                Levels = levels,
                NativeLatitudeDegrees = baseline.LatitudeDegrees,
                NativeLongitudeDegrees = baseline.LongitudeDegrees,
                NativeTrueNorthDegrees = baseline.TrueNorthAngleDegrees,
                ActiveLocationEastWestFeet = baseline.InternalOriginSharedEastFeet,
                ActiveLocationNorthSouthFeet = baseline.InternalOriginSharedNorthFeet,
                ActiveLocationElevationFeet = baseline.InternalOriginSharedElevationFeet,
                SharedToInternalTransform = sharedToInternal,
                SurveyPointSharedEastFeet = baseline.SurveyPointSharedEastFeet,
                SurveyPointSharedNorthFeet = baseline.SurveyPointSharedNorthFeet,
                SurveyPointSharedElevationFeet = baseline.SurveyPointSharedElevationFeet,
                ActiveSiteName = baseline.ActiveSiteName,
                GeoCoordinateSystemId = baseline.GeoCoordinateSystemId,
                PlaceName = placeName,
                ProjectAddress = projectAddress,
                SiblingSiteCount = siblingSiteCount
            };

            Schema? schema = SyntheticGeolocationStorage.LookupSchema();
            if (schema == null || !schema.IsValidObject)
            {
                return outcome;
            }

            List<DataStorage> storages = FindStorageElements(schema);
            if (storages.Count == 0)
            {
                return outcome;
            }

            DataStorage storage = storages[0];
            Entity entity = storage.GetEntity(schema);
            if (!entity.IsValid())
            {
                return outcome;
            }

            Field? jsonField = schema.GetField(SyntheticGeolocationStorage.JsonDataFieldName);
            string? rawJson = jsonField != null ? entity.Get<string>(jsonField) : null;
            outcome.RawStoredJson = rawJson;

            GeolocationAnchorParseResult parsed = GeolocationAnchorSerializer.Deserialize(rawJson);
            outcome.StorageState = parsed.State;
            outcome.StoredAnchor = parsed.Anchor;
            outcome.StoredSchemaVersion = parsed.SchemaVersion;
            outcome.ErrorMessage = parsed.ErrorMessage;

            return outcome;
        }

        /// <inheritdoc />
        public GeolocationMutationOutcome SaveAnchor(GeolocationAnchor anchor)
        {
            if (anchor == null) throw new ArgumentNullException(nameof(anchor));

            if (_document.IsFamilyDocument)
            {
                return new GeolocationMutationOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Project Geolocation is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (_document.IsReadOnly)
            {
                return new GeolocationMutationOutcome
                {
                    Succeeded = false,
                    IsReadOnlyError = true,
                    ErrorMessage = $"Document '{_document.Title}' is read-only and cannot save the Geolocation Anchor."
                };
            }

            anchor.NativeBaseline = CaptureNativeBaseline(out _, out _, out _, out _);
            string json = GeolocationAnchorSerializer.Serialize(anchor);
            FailureProcessingReport? failureReport = null;

            try
            {
                _document.ExecuteCommittedBatchGroup("Save Geolocation Anchor", () =>
                {
                    failureReport = _document.ExecuteTransaction(
                        "Save Geolocation Anchor",
                        FailurePipelines.ObserveOnly(),
                        () => WriteAnchorToDataStorage(json));
                });

                return new GeolocationMutationOutcome
                {
                    Succeeded = true,
                    FailureReport = failureReport
                };
            }
            catch (Exception ex)
            {
                return BuildErrorOutcome("save", ex, failureReport);
            }
        }

        /// <inheritdoc />
        public GeolocationSyncOutcome SyncToRevit(GeolocationAnchor anchor)
        {
            if (anchor == null) throw new ArgumentNullException(nameof(anchor));

            if (_document.IsFamilyDocument)
            {
                return new GeolocationSyncOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Project Geolocation is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (_document.IsReadOnly)
            {
                return new GeolocationSyncOutcome
                {
                    Succeeded = false,
                    IsReadOnlyError = true,
                    ErrorMessage = $"Document '{_document.Title}' is read-only and cannot sync Geolocation to Revit."
                };
            }

            if (anchor.SchemaVersion > GeolocationAnchor.CurrentSchemaVersion)
            {
                return new GeolocationSyncOutcome
                {
                    Succeeded = false,
                    ErrorMessage = $"Cannot sync a newer-schema Geolocation Anchor (Schema v{anchor.SchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion})."
                };
            }

            FailureProcessingReport? failureReport = null;
            GeolocationAnchor? updatedAnchor = null;
            bool usedNativePreserveApi = false;
            string? crsId = null;
            int siblingSiteCount = 0;

            try
            {
                _document.ExecuteCommittedBatchGroup("Sync Geolocation to Revit", () =>
                {
                    failureReport = _document.ExecuteTransaction(
                        "Sync Geolocation to Revit",
                        FailurePipelines.ObserveOnly(),
                        () =>
                        {
                            double latRad = anchor.LatitudeDegrees * DegToRad;
                            double lonRad = anchor.LongitudeDegrees * DegToRad;
                            double trueNorthRad = anchor.TrueNorthAngleDegrees * DegToRad;

                            SiteLocation? siteLocation = _document.SiteLocation;
                            if (siteLocation != null)
                            {
                                usedNativePreserveApi = UpdateSiteLocationLatLonPreservingMetadata(siteLocation, latRad, lonRad);
                            }

                            ProjectLocation? activeLocation = _document.ActiveProjectLocation;
                            if (activeLocation != null)
                            {
                                ProjectPosition currentPos = activeLocation.GetProjectPosition(XYZ.Zero);
                                var updatedPos = new ProjectPosition(
                                    currentPos.EastWest,
                                    currentPos.NorthSouth,
                                    currentPos.Elevation,
                                    trueNorthRad);
                                activeLocation.SetProjectPosition(XYZ.Zero, updatedPos);
                            }

                            _document.Regenerate();

                            NativeRevitBaseline postBaseline = CaptureNativeBaseline(
                                out _,
                                out _,
                                out _,
                                out siblingSiteCount);
                            crsId = postBaseline.GeoCoordinateSystemId;

                            updatedAnchor = new GeolocationAnchor
                            {
                                SchemaVersion = GeolocationAnchor.CurrentSchemaVersion,
                                LatitudeDegrees = anchor.LatitudeDegrees,
                                LongitudeDegrees = anchor.LongitudeDegrees,
                                AnchorSharedEastFeet = postBaseline.SurveyPointSharedEastFeet,
                                AnchorSharedNorthFeet = postBaseline.SurveyPointSharedNorthFeet,
                                TrueNorthAngleDegrees = anchor.TrueNorthAngleDegrees,
                                VerticalDatumMode = anchor.VerticalDatumMode,
                                ReferenceLevelName = anchor.ReferenceLevelName,
                                ReferenceLevelInternalZFeet = anchor.ReferenceLevelInternalZFeet,
                                GroundElevationAslMeters = anchor.GroundElevationAslMeters,
                                VerticalNudgeMeters = anchor.VerticalNudgeMeters,
                                LotBoundaries = anchor.LotBoundaries ?? Array.Empty<LotBoundaryPolygon>(),
                                NeedsRefinement = anchor.NeedsRefinement,
                                SourceModelTitle = anchor.SourceModelTitle,
                                SourceDocumentUniqueId = anchor.SourceDocumentUniqueId,
                                SavedUtc = DateTime.UtcNow,
                                NativeBaseline = postBaseline
                            };

                            WriteAnchorToDataStorage(GeolocationAnchorSerializer.Serialize(updatedAnchor));
                        });
                });

                return new GeolocationSyncOutcome
                {
                    Succeeded = true,
                    FailureReport = failureReport,
                    UpdatedAnchor = updatedAnchor,
                    UsedNativePreserveApi = usedNativePreserveApi,
                    GeoCoordinateSystemId = crsId,
                    SiblingSiteCount = siblingSiteCount
                };
            }
            catch (Exception ex)
            {
                GeolocationMutationOutcome err = BuildErrorOutcome("sync", ex, failureReport);
                return new GeolocationSyncOutcome
                {
                    Succeeded = false,
                    ErrorMessage = err.ErrorMessage,
                    IsReadOnlyError = err.IsReadOnlyError,
                    IsWorksharingError = err.IsWorksharingError,
                    FailureReport = err.FailureReport
                };
            }
        }

        /// <inheritdoc />
        public GeolocationMutationOutcome DeleteAnchor()
        {
            if (_document.IsFamilyDocument)
            {
                return new GeolocationMutationOutcome
                {
                    Succeeded = false,
                    IsUnsupportedDocument = true,
                    ErrorMessage = "Project Geolocation is only supported in Revit project documents (.rvt), not family documents (.rfa)."
                };
            }

            if (_document.IsReadOnly)
            {
                return new GeolocationMutationOutcome
                {
                    Succeeded = false,
                    IsReadOnlyError = true,
                    ErrorMessage = $"Document '{_document.Title}' is read-only and cannot clear the Geolocation Anchor."
                };
            }

            Schema? schema = SyntheticGeolocationStorage.LookupSchema();
            if (schema == null || !schema.IsValidObject)
            {
                return new GeolocationMutationOutcome
                {
                    Succeeded = true
                };
            }

            try
            {
                StoragePurgeOutcome purgeOutcome = StorageUtil.PurgeSchema(
                    new[] { schema },
                    _document,
                    eraseSchemaFromDocument: true);

                if (purgeOutcome.Errors.Count > 0)
                {
                    string joined = string.Join("; ", purgeOutcome.Errors);
                    return new GeolocationMutationOutcome
                    {
                        Succeeded = false,
                        IsReadOnlyError = IsReadOnlyMessage(joined),
                        IsWorksharingError = IsWorksharingMessage(joined),
                        ErrorMessage = joined
                    };
                }

                return new GeolocationMutationOutcome
                {
                    Succeeded = true
                };
            }
            catch (Exception ex)
            {
                return BuildErrorOutcome("clear", ex, failureReport: null);
            }
        }

        private NativeRevitBaseline CaptureNativeBaseline(
            out GeolocationTransform3D sharedToInternal,
            out string? placeName,
            out string? projectAddress,
            out int siblingSiteCount)
        {
            SiteLocation? siteLocation = _document.SiteLocation;
            double nativeLatDeg = siteLocation != null ? siteLocation.Latitude * RadToDeg : 0.0;
            double nativeLonDeg = siteLocation != null ? siteLocation.Longitude * RadToDeg : 0.0;
            string? geoCoordSystemId = siteLocation?.GeoCoordinateSystemId;
            placeName = siteLocation?.PlaceName;
            projectAddress = _document.ProjectInformation?.Address;

            double trueNorthDeg = 0.0;
            double activeEastWestFeet = 0.0;
            double activeNorthSouthFeet = 0.0;
            double activeElevationFeet = 0.0;
            string? activeSiteName = null;
            sharedToInternal = GeolocationTransform3D.Identity;

            ProjectLocation? activeLocation = _document.ActiveProjectLocation;
            if (activeLocation != null)
            {
                activeSiteName = activeLocation.Name;
                ProjectPosition pos = activeLocation.GetProjectPosition(XYZ.Zero);
                trueNorthDeg = pos.Angle * RadToDeg;
                activeEastWestFeet = pos.EastWest;
                activeNorthSouthFeet = pos.NorthSouth;
                activeElevationFeet = pos.Elevation;

                Transform total = activeLocation.GetTotalTransform();
                sharedToInternal = new GeolocationTransform3D(
                    new GeolocationVector3D(total.Origin.X, total.Origin.Y, total.Origin.Z),
                    new GeolocationVector3D(total.BasisX.X, total.BasisX.Y, total.BasisX.Z),
                    new GeolocationVector3D(total.BasisY.X, total.BasisY.Y, total.BasisY.Z),
                    new GeolocationVector3D(total.BasisZ.X, total.BasisZ.Y, total.BasisZ.Z));
            }

            siblingSiteCount = _document.ProjectLocations != null
                ? Math.Max(0, _document.ProjectLocations.Size - 1)
                : 0;

            BasePoint? surveyPoint = BasePoint.GetSurveyPoint(_document);
            XYZ surveyShared = surveyPoint != null ? surveyPoint.SharedPosition : XYZ.Zero;

            return new NativeRevitBaseline
            {
                LatitudeDegrees = nativeLatDeg,
                LongitudeDegrees = nativeLonDeg,
                TrueNorthAngleDegrees = trueNorthDeg,
                SurveyPointSharedEastFeet = surveyShared.X,
                SurveyPointSharedNorthFeet = surveyShared.Y,
                SurveyPointSharedElevationFeet = surveyShared.Z,
                InternalOriginSharedEastFeet = activeEastWestFeet,
                InternalOriginSharedNorthFeet = activeNorthSouthFeet,
                InternalOriginSharedElevationFeet = activeElevationFeet,
                ActiveSiteName = activeSiteName,
                GeoCoordinateSystemId = geoCoordSystemId
            };
        }

        private void WriteAnchorToDataStorage(string json)
        {
            Schema schema = SyntheticGeolocationStorage.GetOrCreateSchema();
            List<DataStorage> existing = FindStorageElements(schema);

            DataStorage target;
            if (existing.Count > 0)
            {
                target = existing[0];
                for (int i = 1; i < existing.Count; i++)
                {
                    _document.Delete(existing[i].Id);
                }
            }
            else
            {
                target = DataStorage.Create(_document);
                target.Name = SyntheticGeolocationStorage.DataStorageName;
            }

            var entity = new Entity(schema);
            entity.Set(schema.GetField(SyntheticGeolocationStorage.JsonDataFieldName), json);
            target.SetEntity(entity);
        }

        private static bool UpdateSiteLocationLatLonPreservingMetadata(
            SiteLocation siteLocation,
            double latitudeRadians,
            double longitudeRadians)
        {
#if REVIT2023 || REVIT2024 || REVIT2025 || REVIT2026
            UpdateSiteLocationWithSnapshotFallback(siteLocation, latitudeRadians, longitudeRadians);
            return false;
#else
            if (HasNativeSetLatitudeAndLongitude())
            {
                InvokeNativeSetLatitudeAndLongitude(siteLocation, latitudeRadians, longitudeRadians);
                return true;
            }

            UpdateSiteLocationWithSnapshotFallback(siteLocation, latitudeRadians, longitudeRadians);
            return false;
#endif
        }

        private static void UpdateSiteLocationWithSnapshotFallback(
            SiteLocation siteLocation,
            double latitudeRadians,
            double longitudeRadians)
        {
            string? placeName = siteLocation.PlaceName;
            double timeZone = siteLocation.TimeZone;

            siteLocation.Latitude = latitudeRadians;
            siteLocation.Longitude = longitudeRadians;

            if (placeName != null)
            {
                siteLocation.PlaceName = placeName;
            }

            siteLocation.TimeZone = timeZone;
        }

#if !(REVIT2023 || REVIT2024 || REVIT2025 || REVIT2026)
        private static bool HasNativeSetLatitudeAndLongitude()
        {
            MethodInfo? method = typeof(SiteLocation).GetMethod(
                "SetLatitudeAndLongitude",
                new[] { typeof(double), typeof(double), typeof(bool) });
            return method != null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InvokeNativeSetLatitudeAndLongitude(
            SiteLocation siteLocation,
            double latitudeRadians,
            double longitudeRadians)
        {
            siteLocation.SetLatitudeAndLongitude(latitudeRadians, longitudeRadians, false);
        }
#endif

        private List<DataStorage> FindStorageElements(Schema schema)
        {
            return new FilteredElementCollector(_document)
                .OfClass(typeof(DataStorage))
                .WherePasses(new ExtensibleStorageFilter(schema.GUID))
                .Cast<DataStorage>()
                .ToList();
        }

        private GeolocationMutationOutcome BuildErrorOutcome(
            string operation,
            Exception ex,
            FailureProcessingReport? failureReport)
        {
            string msg = ex.Message ?? string.Empty;
            bool isReadOnly = _document.IsReadOnly || IsReadOnlyMessage(msg);
            bool isWorksharing = IsWorksharingMessage(msg);

            return new GeolocationMutationOutcome
            {
                Succeeded = false,
                IsReadOnlyError = isReadOnly,
                IsWorksharingError = isWorksharing,
                FailureReport = failureReport,
                ErrorMessage = $"Failed to {operation} Geolocation Anchor in '{_document.Title}': {msg}"
            };
        }

        private static bool IsReadOnlyMessage(string message)
        {
            return message.IndexOf("read-only", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   message.IndexOf("readonly", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   message.IndexOf("not modifiable", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsWorksharingMessage(string message)
        {
            return message.IndexOf("workshar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   message.IndexOf("checkout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   message.IndexOf("editable", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   message.IndexOf("owned by", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
