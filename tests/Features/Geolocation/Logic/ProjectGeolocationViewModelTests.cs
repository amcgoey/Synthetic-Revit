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
        public void SaveAnchor_PreservesExistingLotBoundaries()
        {
            var existingAnchor = new GeolocationAnchor
            {
                LatitudeDegrees = 40.0,
                LongitudeDegrees = -75.0,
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
            Assert.AreEqual(VerticalDatumMode.SurveyedAsl, vm.VerticalDatumMode);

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
    }
}
