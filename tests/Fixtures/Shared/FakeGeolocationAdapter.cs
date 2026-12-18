using System;
using Synthetic.Platform.Geolocation;

namespace SyntheticTests.Helpers
{
    /// <summary>
    /// In-memory fake implementation of <see cref="IRevitGeolocationAdapter"/> for headless Logic Tests.
    /// </summary>
    public sealed class FakeGeolocationAdapter : IRevitGeolocationAdapter
    {
        public GeolocationReadContextOutcome ContextToReturn { get; set; } = new GeolocationReadContextOutcome
        {
            Succeeded = true,
            DocumentTitle = "TestProject.rvt",
            StorageState = GeolocationStorageState.None,
            Levels = new[]
            {
                new RevitLevelInfo("Level 1", 0.0),
                new RevitLevelInfo("Level 2", 12.0)
            }
        };

        public GeolocationMutationOutcome NextSaveOutcome { get; set; } = new GeolocationMutationOutcome
        {
            Succeeded = true
        };

        public GeolocationMutationOutcome NextDeleteOutcome { get; set; } = new GeolocationMutationOutcome
        {
            Succeeded = true
        };

        public GeolocationSyncOutcome NextSyncOutcome { get; set; } = new GeolocationSyncOutcome
        {
            Succeeded = true
        };

        public GeolocationAnchor? LastSavedAnchor { get; private set; }
        public GeolocationAnchor? LastSyncedAnchor { get; private set; }
        public int ReadContextCallCount { get; private set; }
        public int SaveCallCount { get; private set; }
        public int DeleteCallCount { get; private set; }
        public int SyncCallCount { get; private set; }

        public GeolocationReadContextOutcome ReadContext()
        {
            ReadContextCallCount++;
            return ContextToReturn;
        }

        public GeolocationMutationOutcome SaveAnchor(GeolocationAnchor anchor)
        {
            SaveCallCount++;
            if (NextSaveOutcome.Succeeded)
            {
                LastSavedAnchor = anchor;
                ContextToReturn.StorageState = GeolocationStorageState.Valid;
                ContextToReturn.StoredAnchor = anchor;
            }

            return NextSaveOutcome;
        }

        public GeolocationMutationOutcome DeleteAnchor()
        {
            DeleteCallCount++;
            if (NextDeleteOutcome.Succeeded)
            {
                LastSavedAnchor = null;
                ContextToReturn.StorageState = GeolocationStorageState.None;
                ContextToReturn.StoredAnchor = null;
                ContextToReturn.StoredSchemaVersion = 0;
            }

            return NextDeleteOutcome;
        }

        public GeolocationSyncOutcome SyncToRevit(GeolocationAnchor anchor)
        {
            SyncCallCount++;
            LastSyncedAnchor = anchor;
            if (NextSyncOutcome.Succeeded)
            {
                ContextToReturn.NativeLatitudeDegrees = anchor.LatitudeDegrees;
                ContextToReturn.NativeLongitudeDegrees = anchor.LongitudeDegrees;
                ContextToReturn.NativeTrueNorthDegrees = anchor.TrueNorthAngleDegrees;
                ContextToReturn.StorageState = GeolocationStorageState.Valid;

                GeolocationAnchor updated = NextSyncOutcome.UpdatedAnchor ?? new GeolocationAnchor
                {
                    SchemaVersion = anchor.SchemaVersion,
                    LatitudeDegrees = anchor.LatitudeDegrees,
                    LongitudeDegrees = anchor.LongitudeDegrees,
                    AnchorSharedEastFeet = ContextToReturn.SurveyPointSharedEastFeet,
                    AnchorSharedNorthFeet = ContextToReturn.SurveyPointSharedNorthFeet,
                    TrueNorthAngleDegrees = anchor.TrueNorthAngleDegrees,
                    VerticalDatumMode = anchor.VerticalDatumMode,
                    ReferenceLevelName = anchor.ReferenceLevelName,
                    ReferenceLevelInternalZFeet = anchor.ReferenceLevelInternalZFeet,
                    GroundElevationAslMeters = anchor.GroundElevationAslMeters,
                    VerticalNudgeMeters = anchor.VerticalNudgeMeters,
                    LotBoundaries = anchor.LotBoundaries,
                    NeedsRefinement = anchor.NeedsRefinement,
                    SourceModelTitle = anchor.SourceModelTitle,
                    SourceDocumentUniqueId = anchor.SourceDocumentUniqueId,
                    SavedUtc = DateTime.UtcNow,
                    NativeBaseline = GeolocationDriftDetector.CreateBaseline(ContextToReturn)
                };

                ContextToReturn.StoredAnchor = updated;
                LastSavedAnchor = updated;
            }

            return NextSyncOutcome;
        }
    }
}
