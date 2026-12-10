using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.ViewModels;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class WorksetsImportViewModelTests
    {
        [Test]
        public void Constructor_InitializesAllWorksetsSelected_AndEnablesImport()
        {
            var models = new[]
            {
                new WorksetModel("A-Walls", true, "Wall", "Wall elements"),
                new WorksetModel("A-Doors", false)
            };

            var vm = new WorksetsImportViewModel(models, "Architecture", "SyntheticWorksets.xlsx");

            Assert.AreEqual("Architecture", vm.WorksetGroupName);
            Assert.AreEqual("SyntheticWorksets.xlsx", vm.WorkbookFileName);
            Assert.AreEqual(2, vm.Worksets.Count);
            Assert.IsTrue(vm.Worksets.All(w => w.IsSelected));
            Assert.AreEqual(true, vm.AllSelected);
            Assert.AreEqual(2, vm.SelectedCount);
            Assert.IsTrue(vm.CanImport);
            Assert.IsTrue(vm.ImportCommand.CanExecute(null));
            Assert.AreEqual("2 of 2 worksets selected for import", vm.SelectionSummary);
        }

        [Test]
        public void SelectNoneAndSelectAll_UpdateCheckStateAndImportEnablement()
        {
            var models = new[]
            {
                new WorksetModel("A-Walls", true),
                new WorksetModel("A-Doors", false)
            };

            var vm = new WorksetsImportViewModel(models, "Architecture");

            vm.SelectNoneCommand.Execute(null);

            Assert.IsTrue(vm.Worksets.All(w => !w.IsSelected));
            Assert.AreEqual(false, vm.AllSelected);
            Assert.AreEqual(0, vm.SelectedCount);
            Assert.IsFalse(vm.CanImport);
            Assert.IsFalse(vm.ImportCommand.CanExecute(null));

            vm.Worksets[0].IsSelected = true;

            Assert.IsNull(vm.AllSelected);
            Assert.AreEqual(1, vm.SelectedCount);
            Assert.IsTrue(vm.CanImport);
            Assert.IsTrue(vm.ImportCommand.CanExecute(null));

            vm.SelectAllCommand.Execute(null);

            Assert.IsTrue(vm.Worksets.All(w => w.IsSelected));
            Assert.AreEqual(true, vm.AllSelected);
            Assert.AreEqual(2, vm.SelectedCount);
        }

        [Test]
        public void ImportCommand_RaisesCloseRequestedWithSelectedWorksets()
        {
            var models = new[]
            {
                new WorksetModel("A-Walls", true),
                new WorksetModel("A-Doors", false)
            };

            var vm = new WorksetsImportViewModel(models, "Architecture");
            vm.Worksets[1].IsSelected = false;

            WorksetsImportCloseResult? captured = null;
            vm.CloseRequested += result => captured = result;

            vm.ImportCommand.Execute(null);

            Assert.IsNotNull(captured);
            Assert.AreEqual(WorksetsImportDialogAction.Import, captured!.Action);
            Assert.AreEqual(1, captured.SelectedWorksets.Count);
            Assert.AreEqual("A-Walls", captured.SelectedWorksets[0].Name);
        }

        [Test]
        public void CancelCommand_RaisesCloseRequestedWithCancelAndEmptySelection()
        {
            var models = new[]
            {
                new WorksetModel("A-Walls", true)
            };

            var vm = new WorksetsImportViewModel(models, "Architecture");

            WorksetsImportCloseResult? captured = null;
            vm.CloseRequested += result => captured = result;

            vm.CancelCommand.Execute(null);

            Assert.IsNotNull(captured);
            Assert.AreEqual(WorksetsImportDialogAction.Cancel, captured!.Action);
            Assert.IsEmpty(captured.SelectedWorksets);
        }

        [Test]
        public void ConfigureCommand_RaisesCloseRequestedWithConfigureAndEmptySelection()
        {
            var models = new[]
            {
                new WorksetModel("A-Walls", true)
            };

            var vm = new WorksetsImportViewModel(models, "Architecture");

            WorksetsImportCloseResult? captured = null;
            vm.CloseRequested += result => captured = result;

            Assert.IsTrue(vm.ConfigureCommand.CanExecute(null));
            vm.ConfigureCommand.Execute(null);

            Assert.IsNotNull(captured);
            Assert.AreEqual(WorksetsImportDialogAction.Configure, captured!.Action);
            Assert.IsEmpty(captured.SelectedWorksets);
        }
    }
}
