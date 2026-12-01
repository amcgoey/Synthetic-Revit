using System.Linq;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.ViewModels;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class SelectRevitDocumentViewModelTests
    {
        [Test]
        public void Constructor_ShouldInitializeFilterHierarchyAndCheckAllByDefault()
        {
            var vm = new SelectRevitDocumentViewModel();

            Assert.IsNotNull(vm.FilterHierarchy);
            Assert.IsTrue(vm.FilterHierarchy.Count > 0);

            foreach (var group in vm.FilterHierarchy)
            {
                Assert.AreEqual(true, group.IsChecked, $"Group '{group.Name}' should be checked by default.");
                foreach (var classNode in group.Children.OfType<StandardClassModel>())
                {
                    Assert.AreEqual(true, classNode.IsChecked, $"Class '{classNode.Name}' under Group '{group.Name}' should be checked by default.");
                }
            }

            Assert.IsFalse(vm.ScanFamilies);
            Assert.IsFalse(vm.IncludeNestedFamilies);
        }

        [Test]
        public void Constructor_PopulatesOpenDocumentsFromDescriptors_AndTracksSelectedDocumentKeys()
        {
            var descriptors = new[]
            {
                new RevitDocumentDescriptor { DocumentKey = "key-1", Title = "Arch.rvt", PathName = @"C:\Arch.rvt", IsActive = true },
                new RevitDocumentDescriptor { DocumentKey = "key-2", Title = "Door.rfa", PathName = @"C:\Door.rfa", IsFamilyDocument = true }
            };

            var vm = new SelectRevitDocumentViewModel(descriptors);

            Assert.AreEqual(2, vm.OpenDocuments.Count);
            Assert.AreEqual("Arch.rvt", vm.OpenDocuments[0].Title);
            Assert.IsFalse(vm.OpenDocuments[0].IsSelected);
            Assert.IsEmpty(vm.SelectedDocumentKeys);

            vm.OpenDocuments[1].IsSelected = true;
            Assert.AreEqual(new[] { "key-2" }, vm.SelectedDocumentKeys);
        }

        [Test]
        public void TogglingOffScanFamilies_ShouldResetIncludeNestedFamiliesToFalse()
        {
            var vm = new SelectRevitDocumentViewModel();

            vm.ScanFamilies = true;
            vm.IncludeNestedFamilies = true;
            Assert.IsTrue(vm.ScanFamilies);
            Assert.IsTrue(vm.IncludeNestedFamilies);

            vm.ScanFamilies = false;

            Assert.IsFalse(vm.ScanFamilies);
            Assert.IsFalse(vm.IncludeNestedFamilies);
        }

        [Test]
        public void TogglingOnScanFamilies_ShouldPreserveIncludeNestedFamiliesState()
        {
            var vm = new SelectRevitDocumentViewModel();

            vm.ScanFamilies = true;
            vm.IncludeNestedFamilies = true;

            Assert.IsTrue(vm.ScanFamilies);
            Assert.IsTrue(vm.IncludeNestedFamilies);
        }

        [Test]
        public void SelectedFamilyGroupings_ShouldReflectCheckedClasses()
        {
            var vm = new SelectRevitDocumentViewModel();

            Assert.AreEqual(36, vm.SelectedFamilyGroupings.Count);

            var matGroup = vm.FilterHierarchy.First(g => g.Name == "Materials & Assets");
            var materialsClass = matGroup.Children.OfType<StandardClassModel>().First(c => c.Name == "Materials");
            materialsClass.IsChecked = false;

            var afterUncheck = vm.SelectedFamilyGroupings;
            Assert.AreEqual(35, afterUncheck.Count);
            Assert.IsFalse(afterUncheck.Contains("Materials"));
            Assert.IsTrue(afterUncheck.Contains("Appearance Assets"));

            var viewsGroup = vm.FilterHierarchy.First(g => g.Name == "Views");
            viewsGroup.IsChecked = false;

            var afterGroupUncheck = vm.SelectedFamilyGroupings;
            Assert.AreEqual(31, afterGroupUncheck.Count);
            Assert.IsFalse(afterGroupUncheck.Contains("Views"));
            Assert.IsFalse(afterGroupUncheck.Contains("View Templates"));
            Assert.IsFalse(afterGroupUncheck.Contains("View Family Types"));
            Assert.IsFalse(afterGroupUncheck.Contains("Browser Organizations"));
        }
    }
}
