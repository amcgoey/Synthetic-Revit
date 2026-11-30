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
        public void Constructor_PopulatesSortedDistinctFamiliesAndSelectsTargetFamilyAndType()
        {
            var settings = new ViewAutoNumSettings("Marker B", "Type B2", "Grid X", "Grid Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Marker B", "Marker A", "Marker B", "", "  " },
                family => family == "Marker B"
                    ? new[] { "Type B2", "Type B1", "Type B2" }
                    : new[] { "Type A1" });

            CollectionAssert.AreEqual(new[] { "Marker A", "Marker B" }, vm.AvailableFamilies);
            Assert.AreEqual("Marker B", vm.SelectedFamily);
            CollectionAssert.AreEqual(new[] { "Type B1", "Type B2" }, vm.AvailableTypes);
            Assert.AreEqual("Type B2", vm.SelectedType);
            Assert.AreEqual("Grid X", vm.XGridName);
            Assert.AreEqual("Grid Y", vm.YGridName);
        }

        [Test]
        public void Constructor_WhenTargetFamilyMissing_FallsBackToFirstFamilyAndFirstType()
        {
            var settings = new ViewAutoNumSettings("Missing Family", "Missing Type", "X", "Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Zebra Marker", "Alpha Marker" },
                family => family == "Alpha Marker"
                    ? new[] { "Beta Type", "Alpha Type" }
                    : Array.Empty<string>());

            Assert.AreEqual("Alpha Marker", vm.SelectedFamily);
            CollectionAssert.AreEqual(new[] { "Alpha Type", "Beta Type" }, vm.AvailableTypes);
            Assert.AreEqual("Alpha Type", vm.SelectedType);
        }

        [Test]
        public void SelectedFamily_WhenChanged_ReloadsAvailableTypesAndSelectsValidType()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type 1B", "X", "Y");

            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1", "Family 2" },
                family => family == "Family 1"
                    ? new[] { "Type 1A", "Type 1B" }
                    : new[] { "Type 2A", "Type 2B" });

            vm.SelectedFamily = "Family 2";

            CollectionAssert.AreEqual(new[] { "Type 2A", "Type 2B" }, vm.AvailableTypes);
            Assert.AreEqual("Type 2A", vm.SelectedType);
        }

        [Test]
        public void OkCommand_CanExecuteOnlyWhenAllFieldsPopulated_AndRaisesRequestCloseTrue()
        {
            var settings = new ViewAutoNumSettings("Family 1", "Type 1A", "X", "Y");
            var vm = new ViewAutoNumWizardViewModel(
                settings,
                () => new[] { "Family 1" },
                _ => new[] { "Type 1A" });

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
                _ => new[] { "Type 1A" });

            bool? closedResult = null;
            vm.RequestClose += result => closedResult = result;

            vm.CancelCommand.Execute(null);
            Assert.AreEqual(false, closedResult);
        }
    }
}
