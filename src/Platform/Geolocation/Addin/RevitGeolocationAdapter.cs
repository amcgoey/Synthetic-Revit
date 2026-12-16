using System;
using System.Collections.Generic;
using System.Linq;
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
                        () =>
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
                        });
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
