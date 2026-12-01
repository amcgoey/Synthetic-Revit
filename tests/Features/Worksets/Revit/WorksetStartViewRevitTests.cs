using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.Worksets.Commands;
using Synthetic.Features.Worksets.Models;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class WorksetStartViewRevitTests : RevitIsolatedDocumentFixture
    {
        [Test]
        public void ExecuteCore_WhenParametersMissing_ReportsMissingParametersAndBuildsSummary()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Metric);
            var worksets = new[]
            {
                new WorksetModel("Shared Levels and Grids", true, null, "Datums"),
                new WorksetModel("A-Core", false, null, "Core elements")
            };

            WorksetStartViewOutcome outcome = WorksetStartView.ExecuteCore(doc, worksets);

            Assert.IsTrue(outcome.ProjectInfoFound);
            Assert.AreEqual(2, outcome.WorksetCount);
            Assert.IsEmpty(outcome.UpdatedParameters);
            CollectionAssert.AreEquivalent(
                new[]
                {
                    WorksetStartView.NamesParameter,
                    WorksetStartView.VisibilityParameter,
                    WorksetStartView.DescriptionsParameter
                },
                outcome.MissingParameters);

            string summary = WorksetStartView.BuildSummaryMessage(outcome);
            StringAssert.Contains("Updated parameters (0): None", summary);
            StringAssert.Contains("Missing parameters (3):", summary);
        }

        [Test]
        public void ExecuteCore_WhenParametersBound_WritesAlignedMultilineValuesWithZeroLeadingNewlines()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Metric);
            BindProjectInfoTextParameters(
                doc,
                WorksetStartView.NamesParameter,
                WorksetStartView.VisibilityParameter,
                WorksetStartView.DescriptionsParameter);

            var worksets = new[]
            {
                new WorksetModel("Shared Levels and Grids", true, null, "Datums"),
                new WorksetModel("A-Core", false, "Core", "Core elements"),
                new WorksetModel("A-Shell", true, null, "Shell elements")
            };

            WorksetStartViewOutcome outcome = WorksetStartView.ExecuteCore(doc, worksets);

            Assert.IsTrue(outcome.ProjectInfoFound);
            Assert.AreEqual(3, outcome.WorksetCount);
            Assert.IsEmpty(outcome.MissingParameters);
            Assert.IsEmpty(outcome.ReadOnlyParameters);
            CollectionAssert.AreEquivalent(
                new[]
                {
                    WorksetStartView.NamesParameter,
                    WorksetStartView.VisibilityParameter,
                    WorksetStartView.DescriptionsParameter
                },
                outcome.UpdatedParameters);

            var projectInfo = new FilteredElementCollector(doc)
                .OfClass(typeof(ProjectInfo))
                .FirstElement() as ProjectInfo;
            Assert.IsNotNull(projectInfo);

            string? namesValue = projectInfo!.LookupParameter(WorksetStartView.NamesParameter)?.AsString();
            string? visibilityValue = projectInfo.LookupParameter(WorksetStartView.VisibilityParameter)?.AsString();
            string? descriptionsValue = projectInfo.LookupParameter(WorksetStartView.DescriptionsParameter)?.AsString();

            Assert.AreEqual("Shared Levels and Grids\nA-Core\nA-Shell", namesValue);
            Assert.AreEqual("True\nFalse\nTrue", visibilityValue);
            Assert.AreEqual("Datums\nCore elements\nShell elements", descriptionsValue);
            Assert.IsFalse(visibilityValue!.StartsWith("\n"));
            Assert.IsFalse(descriptionsValue!.StartsWith("\n"));
        }

        [Test]
        public void ExecuteCore_WhenPartiallyBound_UpdatesExistingAndReportsMissing()
        {
            Document doc = NewTrackedProjectDocument(UnitSystem.Metric);
            BindProjectInfoTextParameters(
                doc,
                WorksetStartView.NamesParameter,
                WorksetStartView.VisibilityParameter);

            var worksets = new[]
            {
                new WorksetModel("A-Wall", true, null, "Walls")
            };

            WorksetStartViewOutcome outcome = WorksetStartView.ExecuteCore(doc, worksets);

            CollectionAssert.AreEquivalent(
                new[] { WorksetStartView.NamesParameter, WorksetStartView.VisibilityParameter },
                outcome.UpdatedParameters);
            CollectionAssert.AreEqual(
                new[] { WorksetStartView.DescriptionsParameter },
                outcome.MissingParameters);

            string summary = WorksetStartView.BuildSummaryMessage(outcome);
            StringAssert.Contains("Updated parameters (2):", summary);
            StringAssert.Contains($"Missing parameters (1): {WorksetStartView.DescriptionsParameter}", summary);
        }

        private void BindProjectInfoTextParameters(Document doc, params string[] parameterNames)
        {
            string sharedParamsPath = GetTempFilePath("WorksetSharedParams.txt");
            File.WriteAllText(sharedParamsPath, string.Empty);

            string previousSharedParams = App.SharedParametersFilename;
            try
            {
                App.SharedParametersFilename = sharedParamsPath;
                DefinitionFile defFile = App.OpenSharedParameterFile();
                DefinitionGroup group = defFile.Groups.Create("WorksetsTest");

                Category? projectInfoCategory = doc.Settings.Categories.get_Item(BuiltInCategory.OST_ProjectInformation);
                Assert.IsNotNull(projectInfoCategory);

                CategorySet categories = App.Create.NewCategorySet();
                categories.Insert(projectInfoCategory);
                InstanceBinding binding = App.Create.NewInstanceBinding(categories);

                doc.ExecuteTransaction("Bind ProjectInfo Test Parameters", FailurePipelines.ObserveOnly(), () =>
                {
                    foreach (string paramName in parameterNames)
                    {
                        var options = new ExternalDefinitionCreationOptions(paramName, SpecTypeId.String.MultilineText);
                        Definition definition = group.Definitions.Create(options);
                        doc.ParameterBindings.Insert(definition, binding);
                    }
                });
            }
            finally
            {
                App.SharedParametersFilename = previousSharedParams ?? string.Empty;
            }
        }
    }
}
