using System;
using NUnit.Framework;
using Synthetic.Features.Geolocation.ViewModels;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;
using SyntheticTests.Helpers;
using SyntheticTests.Modules.StandardsManagement;

namespace SyntheticTests.Features.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class ProjectGeolocationViewModelTests
    {
        [Test]
        public void SaveAnchor_WithoutLotBoundary_PersistsAnchorAndMarksProjectGeolocated()
        {
            var adapter = new FakeGeolocationAdapter();
            var prompt = new FakeUserPromptService();
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            vm.LatitudeDegrees = 37.7749;
            vm.LongitudeDegrees = -122.4194;
            vm.TrueNorthAngleDegrees = 12.5;
            vm.GroundElevationAslMeters = 15.0;
            vm.VerticalNudgeMeters = 0.25;

            Assert.IsTrue(vm.IsDirty);
            Assert.IsTrue(vm.SaveAnchorCommand.CanExecute(null));

            vm.SaveAnchorCommand.Execute(null);

            Assert.AreEqual(1, adapter.SaveCallCount);
            Assert.IsNotNull(adapter.LastSavedAnchor);
            Assert.AreEqual(37.7749, adapter.LastSavedAnchor!.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, adapter.LastSavedAnchor.LongitudeDegrees, 1e-9);
            Assert.AreEqual(12.5, adapter.LastSavedAnchor.TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(0, adapter.LastSavedAnchor.LotBoundaries.Count);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.HasSavedAnchor);
            Assert.IsTrue(vm.IsGeolocated);
        }

        [Test]
        public void SaveAnchor_FromUnstoredContext_RefreshesLatestContextAndEnablesSync()
        {
            var adapter = new FakeGeolocationAdapter();
            var prompt = new FakeUserPromptService { ConfirmationResult = true };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            Assert.AreEqual(1, adapter.ReadContextCallCount);
            Assert.IsFalse(vm.HasSavedAnchor);
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));

            vm.LatitudeDegrees = 37.7749;
            vm.LongitudeDegrees = -122.4194;
            vm.TrueNorthAngleDegrees = 12.5;

            // Simulate a refreshed context (new instance) with updated native Revit coordinates so
            // post-save LoadFromAdapter() reads the new context instead of keeping the stale initial _latestContext.
            adapter.ContextToReturn = new GeolocationReadContextOutcome
            {
                Succeeded = true,
                DocumentTitle = "TestProject.rvt",
                StorageState = GeolocationStorageState.None,
                NativeLatitudeDegrees = 37.8000,
                Levels = adapter.ContextToReturn.Levels
            };
            vm.SaveAnchorCommand.Execute(null);

            Assert.AreEqual(2, adapter.ReadContextCallCount);
            Assert.IsTrue(vm.HasSavedAnchor);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.NativeDrifted);
            Assert.AreEqual("Geolocation Anchor saved.", vm.StatusMessage);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));

            vm.SyncToRevitCommand.Execute(null);
            Assert.AreEqual(1, adapter.SyncCallCount);
            Assert.AreEqual(3, adapter.ReadContextCallCount);
            Assert.IsFalse(vm.NativeDrifted);
        }

        [Test]
        public void SaveAnchor_PreservesExistingLotBoundaries()
        {
            var existingAnchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.0,
                LongitudeDegrees = -75.0,
                HeadingOverrideDegrees = 4.5,
                GridConvergenceDegrees = -1.2,
                Provenance = "LinkedModelAnchor",
                LotBoundaries = new[]
                {
                    new LotBoundaryPolygon
                    {
                        Id = "p1",
                        Name = "Lot A",
                        Vertices = new[] { new LotBoundaryVertex(0, 0), new LotBoundaryVertex(10, 0), new LotBoundaryVertex(10, 10) }
                    }
                }
            };

            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredAnchor = existingAnchor,
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());
            vm.TrueNorthAngleDegrees = 5.0;
            vm.SaveAnchorCommand.Execute(null);

            Assert.AreEqual(1, adapter.LastSavedAnchor!.LotBoundaries.Count);
            Assert.AreEqual("p1", adapter.LastSavedAnchor.LotBoundaries[0].Id);
            Assert.AreEqual(4.5, adapter.LastSavedAnchor.HeadingOverrideDegrees);
            Assert.AreEqual(-1.2, adapter.LastSavedAnchor.GridConvergenceDegrees);
            Assert.AreEqual("LinkedModelAnchor", adapter.LastSavedAnchor.Provenance);
        }

        [Test]
        public void ResetCommand_RestoresLastSavedValuesAndClearsDirty()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredAnchor = new GeolocationAnchor
                    {
                        LatitudeDegrees = 51.5074,
                        LongitudeDegrees = -0.1278,
                        TrueNorthAngleDegrees = 3.0
                    }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());
            vm.LatitudeDegrees = 99.0;
            Assert.IsTrue(vm.IsDirty);

            vm.ResetCommand.Execute(null);

            Assert.IsFalse(vm.IsDirty);
            Assert.AreEqual(51.5074, vm.LatitudeDegrees, 1e-9);
        }

        [Test]
        public void ClearAnchorCommand_WhenConfirmed_DeletesAnchorAndClearsSavedState()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 51.5, LongitudeDegrees = -0.1 }
                }
            };
            var prompt = new FakeUserPromptService { ConfirmationResult = true };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            vm.ClearAnchorCommand.Execute(null);

            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            Assert.AreEqual(1, adapter.DeleteCallCount);
            Assert.IsFalse(vm.HasSavedAnchor);
            Assert.IsFalse(vm.IsGeolocated);
            Assert.IsFalse(vm.IsDirty);
        }

        [Test]
        public void TryHandleWindowClosing_WhenDirtyAndUserChoosesCancel_CancelsCloseAndPreservesDraft()
        {
            var adapter = new FakeGeolocationAdapter();
            var prompt = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Cancel
            };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);
            vm.LatitudeDegrees = 48.8566;

            bool allowClose = vm.TryHandleWindowClosing();

            Assert.IsFalse(allowClose);
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual(48.8566, vm.LatitudeDegrees, 1e-9);
        }

        [Test]
        public void TryHandleWindowClosing_WhenDirtyAndUserChoosesSaveFails_CancelsCloseAndPreservesDraft()
        {
            var adapter = new FakeGeolocationAdapter
            {
                NextSaveOutcome = new GeolocationMutationOutcome
                {
                    Succeeded = false,
                    IsReadOnlyError = true,
                    ErrorMessage = "Document is read-only."
                }
            };
            var prompt = new FakeUserPromptService
            {
                SaveDiscardCancelResult = UnsavedChangesChoice.Save
            };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);
            vm.LatitudeDegrees = 48.8566;

            bool allowClose = vm.TryHandleWindowClosing();

            Assert.IsFalse(allowClose);
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual(48.8566, vm.LatitudeDegrees, 1e-9);
            StringAssert.Contains("read-only", vm.StatusMessage);
        }

        [Test]
        public void CorruptAnchor_OpensNonCrashingRecoveryStateAllowingSaveOrClear()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.CorruptAnchor,
                    ErrorMessage = "Unexpected token in JSON."
                }
            };
            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            Assert.IsTrue(vm.IsCorruptAnchor);
            Assert.IsFalse(vm.IsReadOnlyMode);
            Assert.IsTrue(vm.SaveAnchorCommand.CanExecute(null));
            Assert.IsTrue(vm.ClearAnchorCommand.CanExecute(null));
        }

        [Test]
        public void NewerSchemaVersion_OpensReadOnlyDisablingSaveAndRequiringConfirmationToClear()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.NewerSchemaVersion,
                    StoredSchemaVersion = 2
                }
            };
            var prompt = new FakeUserPromptService { ConfirmationResult = false };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            Assert.IsTrue(vm.IsNewerSchemaVersion);
            Assert.IsTrue(vm.IsReadOnlyMode);
            Assert.IsFalse(vm.SaveAnchorCommand.CanExecute(null));
            Assert.IsTrue(vm.ClearAnchorCommand.CanExecute(null));

            vm.ClearAnchorCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            Assert.AreEqual(0, adapter.DeleteCallCount);

            prompt.ConfirmationResult = true;
            vm.ClearAnchorCommand.Execute(null);
            Assert.AreEqual(1, adapter.DeleteCallCount);
            Assert.IsFalse(vm.IsNewerSchemaVersion);
            Assert.IsFalse(vm.IsReadOnlyMode);
        }

        [Test]
        public void UnlocatedBostonDefaultContext_PopulatesFilteredAutoSeedDraftWithProvenanceBadge()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 42.3583333,
                    NativeLongitudeDegrees = -71.0616667,
                    Levels = new[]
                    {
                        new RevitLevelInfo("Basement", -10.0),
                        new RevitLevelInfo("Level 1", 0.5),
                        new RevitLevelInfo("Level 2", 12.0)
                    }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            Assert.IsFalse(vm.HasSavedAnchor);
            Assert.IsTrue(vm.IsAutoSeededDraft);
            Assert.AreEqual(AutoSeedProvenance.BostonDefaultFiltered, vm.AutoSeedProvenance);
            StringAssert.Contains("Boston", vm.ProvenanceBadgeText);
            Assert.AreEqual(0.0, vm.LatitudeDegrees, 1e-9);
            Assert.AreEqual(0.0, vm.LongitudeDegrees, 1e-9);
            Assert.AreEqual(VerticalDatumMode.LocalReference, vm.VerticalDatumMode);
            Assert.AreEqual("Level 1", vm.SelectedLevel?.Name);
            Assert.AreEqual(0.0, vm.GroundElevationAslMeters, 1e-9);
            Assert.IsFalse(vm.IsDirty);
        }

        [Test]
        public void NonBostonSurveyedContext_PopulatesSurveyedAslAutoSeedDraftAndUpdatesBadgeOnSave()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 37.7749,
                    NativeLongitudeDegrees = -122.4194,
                    SurveyPointSharedElevationFeet = 45.0,
                    Levels = new[]
                    {
                        new RevitLevelInfo("Level 1", 0.0),
                        new RevitLevelInfo("Level 2", 12.0)
                    }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            Assert.IsTrue(vm.IsAutoSeededDraft);
            Assert.AreEqual(AutoSeedProvenance.NativeSiteLocation, vm.AutoSeedProvenance);
            StringAssert.Contains("Native SiteLocation", vm.ProvenanceBadgeText);
            Assert.AreEqual(37.7749, vm.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, vm.LongitudeDegrees, 1e-9);
            Assert.AreEqual(VerticalDatumMode.LocalReference, vm.VerticalDatumMode);

            vm.SaveAnchorCommand.Execute(null);

            Assert.IsTrue(vm.HasSavedAnchor);
            Assert.IsFalse(vm.IsAutoSeededDraft);
            Assert.IsNull(vm.AutoSeedProvenance);
            Assert.AreEqual("Saved Anchor", vm.ProvenanceBadgeText);
        }

        [Test]
        public void LocalReferenceAutoSeed_AllowsUserToPickAnyProjectLevelAndPersistsSelection()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    Levels = new[]
                    {
                        new RevitLevelInfo("Level 1", 0.0),
                        new RevitLevelInfo("Level 2", 14.5)
                    }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());
            Assert.AreEqual("Level 1", vm.SelectedLevel?.Name);

            vm.SelectedLevel = vm.AvailableLevels[1];

            Assert.IsTrue(vm.IsDirty);
            vm.SaveAnchorCommand.Execute(null);

            Assert.IsNotNull(adapter.LastSavedAnchor);
            Assert.AreEqual("Level 2", adapter.LastSavedAnchor!.ReferenceLevelName);
            Assert.AreEqual(14.5, adapter.LastSavedAnchor.ReferenceLevelInternalZFeet, 1e-9);
        }

        [Test]
        public void LiveVerticalPreview_UpdatesAutomaticallyOnCoordinateModeLevelAndNudgeChanges()
        {
            var level1 = new RevitLevelInfo("Level 1", 0.0);
            var level2 = new RevitLevelInfo("Level 2", 10.0);
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    Levels = new[] { level1, level2 }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());
            var changedProperties = new System.Collections.Generic.List<string>();
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName))
                {
                    changedProperties.Add(e.PropertyName!);
                }
            };

            vm.LatitudeDegrees = 51.5074;
            vm.LongitudeDegrees = -0.1278;
            double londonUndulation = Egm96GeoidGrid.GetUndulationMeters(51.5074, -0.1278);

            Assert.AreEqual(londonUndulation, vm.Egm96UndulationMeters, 1e-6);
            Assert.AreEqual(londonUndulation, vm.PreviewWgs84EllipsoidHeightMeters, 1e-6);
            Assert.Contains(nameof(ProjectGeolocationViewModel.Egm96UndulationMeters), changedProperties);
            Assert.Contains(nameof(ProjectGeolocationViewModel.PreviewWgs84EllipsoidHeightMeters), changedProperties);

            vm.GroundElevationAslMeters = 25.0;
            vm.VerticalNudgeMeters = 1.5;
            Assert.AreEqual(25.0, vm.PreviewOrthometricAslMeters, 1e-9);
            Assert.AreEqual(25.0 + londonUndulation + 1.5, vm.PreviewWgs84EllipsoidHeightMeters, 1e-6);

            // Switching Reference Level updates Internal Origin WGS84 height in LocalReference mode
            double beforeLevelSwitch = vm.PreviewInternalOriginWgs84HeightMeters;
            vm.SelectedLevel = level2;
            Assert.AreEqual(beforeLevelSwitch - GeolocationFrame.InternationalFeetToMeters(10.0), vm.PreviewInternalOriginWgs84HeightMeters, 1e-4);

            // Switching to SurveyedAsl resets reference ASL to 0.0
            vm.VerticalDatumMode = VerticalDatumMode.SurveyedAsl;
            Assert.AreEqual(0.0, vm.PreviewOrthometricAslMeters, 1e-9);
            Assert.AreEqual(londonUndulation + 1.5, vm.PreviewWgs84EllipsoidHeightMeters, 1e-6);
        }

        [Test]
        public void NativeDrifted_WhenLiveRevitDivergesFromSavedBaseline_ActivatesDriftBannerAndEnablesActions()
        {
            var adapter = CreateDriftedAdapter();

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            Assert.IsTrue(vm.NativeDrifted);
            Assert.IsNotEmpty(vm.DriftBannerMessage);
            Assert.IsTrue(vm.KeepSyntheticCommand.CanExecute(null));
            Assert.IsTrue(vm.AdoptRevitChangesCommand.CanExecute(null));
        }

        [Test]
        public void KeepSyntheticCommand_UpdatesStoredBaselineWithoutMutatingAnchorAndClearsDriftAfterRefresh()
        {
            var adapter = CreateDriftedAdapter();
            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            vm.KeepSyntheticCommand.Execute(null);

            Assert.AreEqual(1, adapter.SaveCallCount);
            Assert.IsNotNull(adapter.LastSavedAnchor);
            Assert.AreEqual(37.7749, adapter.LastSavedAnchor!.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4194, adapter.LastSavedAnchor.LongitudeDegrees, 1e-9);
            Assert.IsNotNull(adapter.LastSavedAnchor.NativeBaseline);
            Assert.AreEqual(37.8000, adapter.LastSavedAnchor.NativeBaseline!.LatitudeDegrees, 1e-9);
            Assert.AreEqual(125.0, adapter.LastSavedAnchor.NativeBaseline.SurveyPointSharedEastFeet, 1e-9);
            Assert.AreEqual(15.0, adapter.LastSavedAnchor.NativeBaseline.InternalOriginSharedEastFeet, 1e-9);
            Assert.AreEqual("Site B", adapter.LastSavedAnchor.NativeBaseline.ActiveSiteName);
            Assert.AreEqual("EPSG:2227", adapter.LastSavedAnchor.NativeBaseline.GeoCoordinateSystemId);
            Assert.IsFalse(vm.NativeDrifted);
            Assert.IsEmpty(vm.DriftBannerMessage);
            Assert.IsFalse(vm.IsDirty);
        }

        [Test]
        public void AdoptRevitChangesCommand_LoadsLiveNativeValuesIntoUnsavedDraftAndClearsDriftOnSave()
        {
            var adapter = CreateDriftedAdapter();
            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            vm.AdoptRevitChangesCommand.Execute(null);

            Assert.AreEqual(0, adapter.SaveCallCount);
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual(37.8000, vm.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-122.4500, vm.LongitudeDegrees, 1e-9);
            Assert.AreEqual(22.5, vm.TrueNorthAngleDegrees, 1e-9);
            Assert.AreEqual(125.0, vm.AnchorSharedEastFeet, 1e-9);
            Assert.AreEqual(250.0, vm.AnchorSharedNorthFeet, 1e-9);

            vm.SaveAnchorCommand.Execute(null);

            Assert.AreEqual(1, adapter.SaveCallCount);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsFalse(vm.NativeDrifted);
            Assert.AreEqual(37.8000, adapter.LastSavedAnchor!.NativeBaseline!.LatitudeDegrees, 1e-9);
        }

        [Test]
        public void NewerSchemaVersion_DisablesAllDriftBannerActions()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.NewerSchemaVersion,
                    StoredSchemaVersion = 2
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            Assert.IsFalse(vm.NativeDrifted);
            Assert.IsFalse(vm.KeepSyntheticCommand.CanExecute(null));
            Assert.IsFalse(vm.AdoptRevitChangesCommand.CanExecute(null));
        }

        [Test]
        public void SaveAnchor_RecordsNativeRevitBaseline()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    NativeLatitudeDegrees = 40.7128,
                    NativeLongitudeDegrees = -74.0060,
                    NativeTrueNorthDegrees = 8.0,
                    SurveyPointSharedEastFeet = 10.0,
                    SurveyPointSharedNorthFeet = 20.0,
                    SurveyPointSharedElevationFeet = 3.0,
                    ActiveLocationEastWestFeet = 1.0,
                    ActiveLocationNorthSouthFeet = 2.0,
                    ActiveLocationElevationFeet = 0.5,
                    ActiveSiteName = "Internal",
                    GeoCoordinateSystemId = "EPSG:2263",
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());
            vm.SaveAnchorCommand.Execute(null);

            Assert.IsNotNull(adapter.LastSavedAnchor);
            Assert.IsNotNull(adapter.LastSavedAnchor!.NativeBaseline);
            Assert.AreEqual(40.7128, adapter.LastSavedAnchor.NativeBaseline!.LatitudeDegrees, 1e-9);
            Assert.AreEqual(10.0, adapter.LastSavedAnchor.NativeBaseline.SurveyPointSharedEastFeet, 1e-9);
            Assert.AreEqual(1.0, adapter.LastSavedAnchor.NativeBaseline.InternalOriginSharedEastFeet, 1e-9);
            Assert.AreEqual("Internal", adapter.LastSavedAnchor.NativeBaseline.ActiveSiteName);
            Assert.AreEqual("EPSG:2263", adapter.LastSavedAnchor.NativeBaseline.GeoCoordinateSystemId);
        }

        [Test]
        public void AcquireFromModelCommand_DisabledWhenNewerSchemaVersion()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.NewerSchemaVersion,
                    StoredSchemaVersion = 2
                }
            };

            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService(), new FakeAcquirePicker());

            Assert.IsFalse(vm.AcquireFromModelCommand.CanExecute(null));
        }

        [Test]
        public void SyncToRevitCommand_IsDisabledWithTooltip_WhenUnsavedOrDirtyOrNewerSchema()
        {
            var adapter = new FakeGeolocationAdapter();
            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService());

            // Unsaved draft
            Assert.IsFalse(vm.HasSavedAnchor);
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));
            Assert.AreEqual("Save Anchor before syncing to Revit", vm.SyncToRevitToolTip);

            // Save makes it clean & saved -> enabled
            vm.LatitudeDegrees = 37.7749;
            vm.LongitudeDegrees = -122.4194;
            vm.SaveAnchorCommand.Execute(null);
            Assert.IsTrue(vm.HasSavedAnchor);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));
            Assert.AreNotEqual("Save Anchor before syncing to Revit", vm.SyncToRevitToolTip);

            // Dirty -> disabled with tooltip
            vm.TrueNorthAngleDegrees = 15.0;
            Assert.IsTrue(vm.IsDirty);
            Assert.IsFalse(vm.SyncToRevitCommand.CanExecute(null));
            Assert.AreEqual("Save Anchor before syncing to Revit", vm.SyncToRevitToolTip);

            // Reset -> clean again -> enabled
            vm.ResetCommand.Execute(null);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));

            // Newer schema (> 1) -> disabled
            var newerSchemaAdapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.NewerSchemaVersion,
                    StoredSchemaVersion = 2
                }
            };

            var newerVm = new ProjectGeolocationViewModel(newerSchemaAdapter, new FakeUserPromptService());
            Assert.IsFalse(newerVm.SyncToRevitCommand.CanExecute(null));
        }

        [Test]
        public void SyncToRevitCommand_ShowsPreflightSummary_AndCancellingDoesNotCallAdapter()
        {
            FakeGeolocationAdapter adapter = CreateDriftedAdapter();
            adapter.ContextToReturn.SiblingSiteCount = 2;
            var prompt = new FakeUserPromptService { ConfirmationResult = false };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            Assert.IsTrue(vm.NativeDrifted);
            Assert.IsTrue(vm.SyncToRevitCommand.CanExecute(null));

            vm.SyncToRevitCommand.Execute(null);

            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            StringAssert.Contains("Sibling Shared Sites: 2", prompt.ConfirmedPrompts[0]);
            StringAssert.Contains("EPSG:2227", prompt.ConfirmedPrompts[0]);
            Assert.AreEqual(0, adapter.SyncCallCount);
            Assert.IsTrue(vm.NativeDrifted);
        }

        [Test]
        public void SyncToRevitCommand_WhenConfirmed_CallsSyncToRevit_RefreshesContext_AndClearsDrift()
        {
            FakeGeolocationAdapter adapter = CreateDriftedAdapter();
            var prompt = new FakeUserPromptService { ConfirmationResult = true };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            Assert.IsTrue(vm.NativeDrifted);

            vm.SyncToRevitCommand.Execute(null);

            Assert.AreEqual(1, adapter.SyncCallCount);
            Assert.IsNotNull(adapter.LastSyncedAnchor);
            Assert.IsFalse(vm.NativeDrifted);
            Assert.AreEqual(string.Empty, vm.DriftBannerMessage);
            Assert.IsFalse(vm.IsDirty);
            Assert.IsTrue(vm.HasSavedAnchor);
            StringAssert.Contains("Synced", vm.StatusMessage);
        }

        [Test]
        public void SyncToRevitCommand_WhenAdapterFails_PreservesDriftAndSurfacesError()
        {
            FakeGeolocationAdapter adapter = CreateDriftedAdapter();
            adapter.NextSyncOutcome = new GeolocationSyncOutcome
            {
                Succeeded = false,
                IsReadOnlyError = true,
                ErrorMessage = "Document is read-only."
            };
            var prompt = new FakeUserPromptService { ConfirmationResult = true };
            var vm = new ProjectGeolocationViewModel(adapter, prompt);

            vm.SyncToRevitCommand.Execute(null);

            Assert.AreEqual(1, adapter.SyncCallCount);
            Assert.IsTrue(vm.NativeDrifted);
            Assert.AreEqual("Document is read-only.", vm.StatusMessage);
        }

        [Test]
        public void AcquireFromModel_SharedLink_LoadsDraftWithNeedsRefinementFalseAndPreservesCustomLevelZ()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) },
                    AcquireCandidates = new[]
                    {
                        new GeolocationAcquireCandidate
                        {
                            SourceKind = GeolocationSourceKind.LinkedModel,
                            DocumentTitle = "Site.rvt",
                            DocumentUniqueId = "site-uid",
                            IsSharedCoordinates = true,
                            StorageState = GeolocationStorageState.Valid,
                            StoredSchemaVersion = 1,
                            LinkInstanceTransform = new GeolocationTransform3D(
                                new GeolocationVector3D(0.0, 0.0, -15.0),
                                GeolocationVector3D.UnitX,
                                GeolocationVector3D.UnitY,
                                GeolocationVector3D.UnitZ),
                            StoredAnchor = new GeolocationAnchor
                            {
                                LatitudeDegrees = 40.7128,
                                LongitudeDegrees = -74.0060,
                                AnchorSharedEastFeet = 100.0,
                                AnchorSharedNorthFeet = 200.0,
                                TrueNorthAngleDegrees = 12.0,
                                VerticalDatumMode = VerticalDatumMode.LocalReference,
                                ReferenceLevelName = "Missing Link Level",
                                ReferenceLevelInternalZFeet = 5.0,
                                GroundElevationAslMeters = 18.0
                            }
                        }
                    }
                }
            };

            var picker = new FakeAcquirePicker { CandidateIndexToReturn = 0 };
            var vm = new ProjectGeolocationViewModel(adapter, new FakeUserPromptService(), picker);

            vm.LatitudeDegrees = 0.0;
            vm.AcquireFromModelCommand.Execute(null);

            Assert.IsFalse(vm.NeedsRefinement);
            Assert.IsTrue(vm.IsDirty);
            Assert.AreEqual(40.7128, vm.LatitudeDegrees, 1e-9);
            Assert.AreEqual(-10.0, vm.SelectedLevel!.InternalElevationFeet, 1e-9);

            vm.SaveAnchorCommand.Execute(null);
            Assert.IsNotNull(adapter.LastSavedAnchor);
            Assert.AreEqual(-10.0, adapter.LastSavedAnchor!.ReferenceLevelInternalZFeet, 1e-9);
            Assert.IsFalse(adapter.LastSavedAnchor.NeedsRefinement);
        }

        [Test]
        public void AcquireFromModel_OpenUnlinkedDocument_RequiresConfirmationAndSetsNeedsRefinementTrue()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) },
                    AcquireCandidates = new[]
                    {
                        new GeolocationAcquireCandidate
                        {
                            SourceKind = GeolocationSourceKind.OpenUnlinkedDocument,
                            DocumentTitle = "OpenOther.rvt",
                            DocumentUniqueId = "open-uid",
                            StorageState = GeolocationStorageState.Valid,
                            StoredSchemaVersion = 1,
                            StoredAnchor = new GeolocationAnchor
                            {
                                LatitudeDegrees = 51.5074,
                                LongitudeDegrees = -0.1278
                            }
                        }
                    }
                }
            };

            var prompt = new FakeUserPromptService { ConfirmationResult = false };
            var picker = new FakeAcquirePicker { CandidateIndexToReturn = 0 };
            var vm = new ProjectGeolocationViewModel(adapter, prompt, picker);

            vm.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(1, prompt.ConfirmedPrompts.Count);
            StringAssert.Contains("Unlinked model — Shared Coordinates assumed identical", prompt.ConfirmedPrompts[0]);
            Assert.AreEqual(0.0, vm.LatitudeDegrees, 1e-9);
            Assert.IsFalse(vm.NeedsRefinement);

            prompt.ConfirmationResult = true;
            vm.AcquireFromModelCommand.Execute(null);
            Assert.AreEqual(51.5074, vm.LatitudeDegrees, 1e-9);
            Assert.IsTrue(vm.NeedsRefinement);
            Assert.IsTrue(vm.IsDirty);
        }

        [Test]
        public void AcquireFromModel_MirroredLink_ShowsWarningAndDoesNotMutateDraft()
        {
            var adapter = new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.None,
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) },
                    AcquireCandidates = new[]
                    {
                        new GeolocationAcquireCandidate
                        {
                            SourceKind = GeolocationSourceKind.LinkedModel,
                            DocumentTitle = "Mirrored.rvt",
                            StorageState = GeolocationStorageState.Valid,
                            StoredSchemaVersion = 1,
                            HasReflection = true,
                            StoredAnchor = new GeolocationAnchor { LatitudeDegrees = 35.0, LongitudeDegrees = 139.0 }
                        }
                    }
                }
            };

            var prompt = new FakeUserPromptService();
            var picker = new FakeAcquirePicker { CandidateIndexToReturn = 0 };
            var vm = new ProjectGeolocationViewModel(adapter, prompt, picker);

            vm.AcquireFromModelCommand.Execute(null);

            Assert.AreEqual(0.0, vm.LatitudeDegrees, 1e-9);
            Assert.IsFalse(vm.IsDirty);
            Assert.AreEqual(1, prompt.ShownMessages.Count);
            StringAssert.Contains("mirror", prompt.ShownMessages[0].ToLowerInvariant());
        }

        private sealed class FakeAcquirePicker : IGeolocationAcquirePicker
        {
            public int? CandidateIndexToReturn { get; set; }

            public GeolocationAcquireCandidate? PickCandidate(System.Collections.Generic.IReadOnlyList<GeolocationAcquireCandidate> candidates)
            {
                if (CandidateIndexToReturn.HasValue && CandidateIndexToReturn.Value >= 0 && CandidateIndexToReturn.Value < candidates.Count)
                {
                    return candidates[CandidateIndexToReturn.Value];
                }

                return null;
            }
        }

        private static FakeGeolocationAdapter CreateDriftedAdapter()
        {
            return new FakeGeolocationAdapter
            {
                ContextToReturn = new GeolocationReadContextOutcome
                {
                    Succeeded = true,
                    StorageState = GeolocationStorageState.Valid,
                    StoredAnchor = new GeolocationAnchor
                    {
                        LatitudeDegrees = 37.7749,
                        LongitudeDegrees = -122.4194,
                        TrueNorthAngleDegrees = 10.0,
                        AnchorSharedEastFeet = 100.0,
                        AnchorSharedNorthFeet = 200.0,
                        NativeBaseline = new NativeRevitBaseline
                        {
                            LatitudeDegrees = 37.7749,
                            LongitudeDegrees = -122.4194,
                            TrueNorthAngleDegrees = 10.0,
                            SurveyPointSharedEastFeet = 100.0,
                            SurveyPointSharedNorthFeet = 200.0,
                            SurveyPointSharedElevationFeet = 0.0,
                            InternalOriginSharedEastFeet = 0.0,
                            InternalOriginSharedNorthFeet = 0.0,
                            InternalOriginSharedElevationFeet = 0.0,
                            ActiveSiteName = "Internal",
                            GeoCoordinateSystemId = "EPSG:2227"
                        }
                    },
                    NativeLatitudeDegrees = 37.8000,
                    NativeLongitudeDegrees = -122.4500,
                    NativeTrueNorthDegrees = 22.5,
                    SurveyPointSharedEastFeet = 125.0,
                    SurveyPointSharedNorthFeet = 250.0,
                    SurveyPointSharedElevationFeet = 0.0,
                    ActiveLocationEastWestFeet = 15.0,
                    ActiveLocationNorthSouthFeet = 25.0,
                    ActiveLocationElevationFeet = 0.0,
                    ActiveSiteName = "Site B",
                    GeoCoordinateSystemId = "EPSG:2227",
                    Levels = new[] { new RevitLevelInfo("Level 1", 0.0) }
                }
            };
        }
    }
}
