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
    }
}
