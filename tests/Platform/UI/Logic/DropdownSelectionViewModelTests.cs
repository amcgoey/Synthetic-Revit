using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Platform.UI;

namespace SyntheticTests.Platform.UI
{
    [TestFixture]
    [UnitTest]
    [Parallelizable(ParallelScope.All)]
    public class DropdownSelectionViewModelTests
    {
        [Test]
        public void Items_UnkeyedAssignment_PreservesExistingBehaviorAndSelectedKey()
        {
            var vm = new DropdownSelectionViewModel();
            vm.Items = new[] { "Beta", "Alpha" };

            Assert.AreEqual("Beta", vm.SelectedItem);
            Assert.AreEqual("Beta", vm.SelectedKey);

            vm.SelectedItem = "Alpha";
            Assert.AreEqual("Alpha", vm.SelectedKey);
        }

        [Test]
        public void SetKeyedItems_DuplicateDisplayNames_DisambiguatesAndResolvesExactKey()
        {
            var vm = new DropdownSelectionViewModel
            {
                IsSorted = true
            };

            vm.SetKeyedItems(new[]
            {
                ("Wall Type A", "uid-2"),
                ("Wall Type A", "uid-1"),
                ("Wall Type B", "uid-3")
            });

            List<string> items = vm.Items.ToList();
            Assert.AreEqual(3, items.Count);
            Assert.AreEqual(3, items.Distinct().Count(), "Duplicate display names must be disambiguated.");

            string firstDisambiguated = items.First(x => x.Contains("uid-1"));
            vm.SelectedItem = firstDisambiguated;
            Assert.AreEqual("uid-1", vm.SelectedKey);

            string secondDisambiguated = items.First(x => x.Contains("uid-2"));
            vm.SelectedItem = secondDisambiguated;
            Assert.AreEqual("uid-2", vm.SelectedKey);

            vm.SelectedItem = "Wall Type B";
            Assert.AreEqual("uid-3", vm.SelectedKey);
        }

        [Test]
        public void SetKeyedItems_IsSortedToggledAfterwards_PreservesKeyMapping()
        {
            var vm = new DropdownSelectionViewModel();
            vm.SetKeyedItems(new[]
            {
                ("Duplicate", "k-2"),
                ("Duplicate", "k-1"),
                ("Alpha", "k-0")
            });

            vm.IsSorted = true;
            List<string> items = vm.Items.ToList();
            Assert.AreEqual("Alpha", items[0]);
            Assert.AreEqual("k-0", vm.SelectedKey);

            vm.SelectedItem = items.First(x => x.Contains("k-2"));
            Assert.AreEqual("k-2", vm.SelectedKey);
        }
    }
}
