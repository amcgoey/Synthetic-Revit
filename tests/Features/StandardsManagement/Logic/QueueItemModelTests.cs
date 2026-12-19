using System;
using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.Features.StandardsManagement.Logic
{
    [TestFixture]
    [UnitTest]
    public class QueueItemModelTests
    {
        private ElementModel _sourceElement = null!;
        private ParameterModel _sourceParam = null!;

        [SetUp]
        public void SetUp()
        {
            _sourceParam = new ParameterModel(new ParameterIdModel { Name = "LineWidth", StorageType = "Integer", Id = 12345 }, "1", null, false);
            _sourceElement = new ElementModel
            {
                Class = "Autodesk.Revit.DB.LinePatternElement",
                Name = "Dash",
                Parameters = new List<ParameterModel> { _sourceParam }
            };
        }

        [Test]
        public void Constructor_ShouldDecoupleAndDeepCloneIndependentCopies()
        {
            var queueItem = new QueueItemModel(_sourceElement, true, false);

            Assert.IsNotNull(queueItem.BaselineModel, "BaselineModel should be instantiated.");
            Assert.IsNotNull(queueItem.TargetModel, "TargetModel should be instantiated.");

            Assert.AreNotSame(_sourceElement, queueItem.BaselineModel, "BaselineModel must not share references with the source.");
            Assert.AreNotSame(_sourceElement, queueItem.TargetModel, "TargetModel must not share references with the source.");
            Assert.AreNotSame(queueItem.BaselineModel, queueItem.TargetModel, "BaselineModel and TargetModel must not share references.");
            Assert.AreSame(queueItem.TargetModel, queueItem.Model, "Model property must dynamically redirect to TargetModel.");

            var baselineElement = (ElementModel)queueItem.BaselineModel;
            var targetElement = (ElementModel)queueItem.TargetModel;

            Assert.AreNotSame(_sourceParam, baselineElement.Parameters![0], "Baseline parameters must not reference source parameters.");
            Assert.AreNotSame(_sourceParam, targetElement.Parameters![0], "Target parameters must not reference source parameters.");
            Assert.AreNotSame(baselineElement.Parameters[0], targetElement.Parameters[0], "Baseline parameters and Target parameters must be decoupled.");
        }

        [Test]
        public void WrapperMutations_ShouldUpdateTargetModelButLeaveBaselineAndSourceUnaltered()
        {
            var queueItem = new QueueItemModel(_sourceElement, true, false);
            var wrapper = queueItem.GetWrapper();

            wrapper.Parameters[0].Value = "99";
            wrapper.Name = "ModifiedName";

            var baselineElement = (ElementModel)queueItem.BaselineModel;
            var targetElement = (ElementModel)queueItem.TargetModel;

            Assert.AreEqual("99", targetElement.Parameters![0].Value);
            Assert.AreEqual("ModifiedName", targetElement.Name);

            Assert.AreEqual("1", baselineElement.Parameters![0].Value);
            Assert.AreEqual("Dash", baselineElement.Name);

            Assert.AreEqual("1", _sourceElement.Parameters![0].Value);
            Assert.AreEqual("Dash", _sourceElement.Name);
        }

        [Test]
        public void DynamicDirtyTracking_ShouldEvaluateOnTheFlyAndRevertCorrectly()
        {
            var queueItem = new QueueItemModel(_sourceElement, true, false);
            var wrapper = queueItem.GetWrapper();

            Assert.IsFalse(wrapper.IsDirty, "Wrapper should initially not be dirty.");
            Assert.IsFalse(wrapper.Parameters[0].IsDirty, "Parameter should initially not be dirty.");

            wrapper.Parameters[0].Value = "5";
            Assert.IsTrue(wrapper.Parameters[0].IsDirty, "Parameter should evaluate to dirty after modification.");
            Assert.IsTrue(wrapper.IsDirty, "Wrapper should evaluate to dirty when a parameter is dirty.");

            wrapper.Parameters[0].Value = "1";
            Assert.IsFalse(wrapper.Parameters[0].IsDirty, "Parameter should evaluate to not dirty when reverted to baseline.");
            Assert.IsFalse(wrapper.IsDirty, "Wrapper should evaluate to not dirty when all parameters are clean.");

            wrapper.Name = "RenamedDash";
            Assert.IsTrue(wrapper.IsDirty, "Wrapper should evaluate to dirty when Name is modified.");

            wrapper.Name = "Dash";
            Assert.IsFalse(wrapper.IsDirty, "Wrapper should evaluate to not dirty when Name is reverted to baseline.");
        }

        [Test]
        public void Constructor_AssignsUniqueStableItemKey_AndRevertPreservesItemKey()
        {
            var item1 = new QueueItemModel(_sourceElement, true, false);
            var item2 = new QueueItemModel(_sourceElement, true, false);

            Assert.AreNotEqual(Guid.Empty, item1.ItemKey);
            Assert.AreNotEqual(item1.ItemKey, item2.ItemKey);

            Guid originalKey = item1.ItemKey;
            ((ElementModel)item1.TargetModel).Name = "Changed";
            item1.Revert();

            Assert.AreEqual(originalKey, item1.ItemKey);
            Assert.AreEqual("Dash", item1.Name);
        }

        [Test]
        public void CanonicalKeyAndGroupName_DistinguishViewFromViewTemplate()
        {
            var view = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = false,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            };
            var template = new ViewModel
            {
                Class = "Autodesk.Revit.DB.View",
                Name = "Standard",
                IsViewTemplate = true,
                ViewType = new EnumModel("ViewType", "FloorPlan")
            };

            var viewItem = new QueueItemModel(view, true, false);
            var templateItem = new QueueItemModel(template, true, false);

            Assert.AreEqual("Views::[FloorPlan]_Standard", viewItem.CanonicalKey);
            Assert.AreEqual("ViewTemplates::[FloorPlan]_Standard", templateItem.CanonicalKey);
            Assert.AreEqual("Views", viewItem.GroupName);
            Assert.AreEqual("View Templates", templateItem.GroupName);
        }
    }
}
