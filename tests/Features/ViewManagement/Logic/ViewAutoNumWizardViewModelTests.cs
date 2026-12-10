using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Settings;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.ViewManagement
{
    [TestFixture]
    [UnitTest]
    public class ViewAutoNumWizardViewModelTests
    {
        [Test]
        public void Constructor_PopulatesSortedDistinctFamiliesTypesAndGridParameters_AndSelectsTargets()
        {
            var settings = new ViewAutoNumSettings("Marker B", "Type B2", "Grid X", "Grid Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Marker B", "Marker A", "Marker B", "", "  " },
                family => family == "Marker B"
                    ? new[] { "Type B2", "Type B1", "Type B2" }
                    : new[] { "Type A1" },
                (family, type) => family == "Marker B" && type == "Type B2"
                    ? new[] { "Grid Y", "Grid X", "Grid Y", "", "  " }
                    : new[] { "Other Param" });

            CollectionAssert.AreEqual(new[] { "Marker A", "Marker B" }, vm.AvailableFamilies);
            Assert.AreEqual("Marker B", vm.SelectedFamily);
            CollectionAssert.AreEqual(new[] { "Type B1", "Type B2" }, vm.AvailableTypes);
            Assert.AreEqual("Type B2", vm.SelectedType);
            CollectionAssert.AreEqual(new[] { "Grid X", "Grid Y" }, vm.AvailableGridParameters);
            Assert.AreEqual("Grid X", vm.XGridName);
            Assert.AreEqual("Grid Y", vm.YGridName);
            Assert.IsTrue(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void Constructor_WhenTargetFamilyMissing_FallsBackToFirstFamilyAndFirstType_AndClearsUnmatchedGridParams()
        {
            var settings = new ViewAutoNumSettings("Missing Family", "Missing Type", "X", "Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Zebra Marker", "Alpha Marker" },
                family => family == "Alpha Marker"
                    ? new[] { "Beta Type", "Alpha Type" }
                    : Array.Empty<string>(),
                (family, type) => family == "Alpha Marker" && type == "Alpha Type"
                    ? new[] { "Width", "Height" }
                    : Array.Empty<string>());

            Assert.AreEqual("Alpha Marker", vm.SelectedFamily);
            CollectionAssert.AreEqual(new[] { "Alpha Type", "Beta Type" }, vm.AvailableTypes);
            Assert.AreEqual("Alpha Type", vm.SelectedType);
            CollectionAssert.AreEqual(new[] { "Height", "Width" }, vm.AvailableGridParameters);
            Assert.AreEqual(string.Empty, vm.XGridName);
            Assert.AreEqual(string.Empty, vm.YGridName);
            Assert.IsFalse(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void SelectedFamily_WhenChanged_ReloadsAvailableTypesAndGridParameters()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type 1B", "X", "Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1", "Family 2" },
                family => family == "Family 1"
                    ? new[] { "Type 1A", "Type 1B" }
                    : new[] { "Type 2A", "Type 2B" },
                (family, type) => family == "Family 1"
                    ? new[] { "X", "Y" }
                    : new[] { "X", "Z" });

            vm.SelectedFamily = "Family 2";

            CollectionAssert.AreEqual(new[] { "Type 2A", "Type 2B" }, vm.AvailableTypes);
            Assert.AreEqual("Type 2A", vm.SelectedType);
            CollectionAssert.AreEqual(new[] { "X", "Z" }, vm.AvailableGridParameters);
            Assert.AreEqual("X", vm.XGridName);
            Assert.AreEqual(string.Empty, vm.YGridName);
            Assert.IsFalse(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void OkCommand_CanExecuteOnlyWhenAllFieldsPopulated_AndRaisesRequestCloseTrue()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type 1A", "X", "Y");
            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1" },
                _ => new[] { "Type 1A" },
                (_, __) => new[] { "X", "Y" });

            bool? closedResult = null;
            vm.RequestClose += result => closedResult = result;

            Assert.IsTrue(vm.OkCommand.CanExecute(null));

            vm.XGridName = string.Empty;
            Assert.IsFalse(vm.OkCommand.CanExecute(null));

            vm.XGridName = "X";
            vm.YGridName = string.Empty;
            Assert.IsFalse(vm.OkCommand.CanExecute(null));

            vm.YGridName = "Y";
            Assert.IsTrue(vm.OkCommand.CanExecute(null));

            vm.OkCommand.Execute(null);
            Assert.AreEqual(true, closedResult);
        }

        [Test]
        public void CancelCommand_RaisesRequestCloseFalse()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type 1A", "X", "Y");
            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1" },
                _ => new[] { "Type 1A" },
                (_, __) => new[] { "X", "Y" });

            bool? closedResult = null;
            vm.RequestClose += result => closedResult = result;

            vm.CancelCommand.Execute(null);
            Assert.AreEqual(false, closedResult);
        }

        [Test]
        public void Constructor_PreSelectsFamilyTypeAndGridParametersCaseInsensitively_PreferringOrdinalMatch()
        {
            var settings = new ViewAutoNumSettings("marker a", "type a1", "grid x", "GRID Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Marker A", "marker b" },
                _ => new[] { "Type A1" },
                (_, __) => new[] { "grid x", "Grid X", "Grid Y" });

            Assert.AreEqual("Marker A", vm.SelectedFamily);
            Assert.AreEqual("Type A1", vm.SelectedType);
            Assert.AreEqual("grid x", vm.XGridName);
            Assert.AreEqual("Grid Y", vm.YGridName);
            Assert.IsTrue(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void SelectedFamily_WhenChangedBetweenFamiliesSharingTypeName_RefreshesGridParameters()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Standard", "Spacing X", "Spacing Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1", "Family 2" },
                _ => new[] { "Standard" },
                (family, type) => family == "Family 1"
                    ? new[] { "Spacing X", "Spacing Y" }
                    : new[] { "spacing x", "Width" });

            Assert.AreEqual("Standard", vm.SelectedType);
            CollectionAssert.AreEqual(new[] { "Spacing X", "Spacing Y" }, vm.AvailableGridParameters);

            vm.SelectedFamily = "Family 2";

            Assert.AreEqual("Standard", vm.SelectedType);
            CollectionAssert.AreEqual(new[] { "Width", "spacing x" }, vm.AvailableGridParameters);
            Assert.AreEqual("spacing x", vm.XGridName);
            Assert.AreEqual(string.Empty, vm.YGridName);
            Assert.IsFalse(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void SelectedType_WhenChanged_RefreshesGridParametersAndReconcilesSelections()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type A", "Grid X", "Grid Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1" },
                _ => new[] { "Type A", "Type B" },
                (_, type) => type == "Type A"
                    ? new[] { "Grid X", "Grid Y" }
                    : new[] { "Grid X", "Grid Z" });

            vm.SelectedType = "Type B";

            CollectionAssert.AreEqual(new[] { "Grid X", "Grid Z" }, vm.AvailableGridParameters);
            Assert.AreEqual("Grid X", vm.XGridName);
            Assert.AreEqual(string.Empty, vm.YGridName);
            Assert.IsFalse(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void CollectionResetNotifications_DuringReload_DoNotEraseValidSelections()
        {
            var settings = new ViewAutoNumSettings("Family 1", "SharedType", "Grid X", "Grid Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1", "Family 2" },
                _ => new[] { "SharedType" },
                (family, _) => family == "Family 1"
                    ? new[] { "Grid X", "Grid Y" }
                    : new[] { "Grid X", "Grid Y", "Grid Z" });

            // Simulate WPF TwoWay ComboBox clearing SelectedItem when ObservableCollection.Clear() raises Reset.
            vm.AvailableTypes.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                {
                    vm.SelectedType = null!;
                }
            };
            vm.AvailableGridParameters.CollectionChanged += (_, e) =>
            {
                if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                {
                    vm.XGridName = null!;
                    vm.YGridName = null!;
                }
            };

            vm.SelectedFamily = "Family 2";

            Assert.AreEqual("SharedType", vm.SelectedType);
            Assert.AreEqual("Grid X", vm.XGridName);
            Assert.AreEqual("Grid Y", vm.YGridName);
            Assert.IsTrue(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void Constructor_WhenNoFamiliesExist_LeavesCollectionsEmptyAndDisablesOk()
        {
            var settings = new ViewAutoNumSettings("Missing", "Missing", "X", "Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => Array.Empty<string>(),
                _ => Array.Empty<string>(),
                (_, __) => Array.Empty<string>());

            Assert.IsEmpty(vm.AvailableFamilies);
            Assert.IsEmpty(vm.AvailableTypes);
            Assert.IsEmpty(vm.AvailableGridParameters);
            Assert.AreEqual(string.Empty, vm.SelectedFamily);
            Assert.AreEqual(string.Empty, vm.SelectedType);
            Assert.AreEqual(string.Empty, vm.XGridName);
            Assert.AreEqual(string.Empty, vm.YGridName);
            Assert.IsFalse(vm.OkCommand.CanExecute(null));
        }

        [Test]
        public void OkCommand_PermitsSameParameterForXAndY_AndRejectsWhitespaceOnlyValues()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type 1A", "Grid Size", "Grid Size");
            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1" },
                _ => new[] { "Type 1A" },
                (_, __) => new[] { "Grid Size" });

            Assert.AreEqual("Grid Size", vm.XGridName);
            Assert.AreEqual("Grid Size", vm.YGridName);
            Assert.IsTrue(vm.OkCommand.CanExecute(null));

            vm.XGridName = "   ";
            Assert.IsFalse(vm.OkCommand.CanExecute(null));

            vm.XGridName = "Grid Size";
            vm.YGridName = "\t ";
            Assert.IsFalse(vm.OkCommand.CanExecute(null));

            vm.YGridName = "Grid Size";
            vm.SelectedType = "   ";
            Assert.IsFalse(vm.OkCommand.CanExecute(null));

            vm.SelectedType = "Type 1A";
            vm.SelectedFamily = "   ";
            Assert.IsFalse(vm.OkCommand.CanExecute(null));
        }
    }
}
