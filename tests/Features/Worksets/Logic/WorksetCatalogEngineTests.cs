using System.Collections.Generic;
using NUnit.Framework;
using Synthetic.Features.Worksets.Models;
using Synthetic.Features.Worksets.Utilities;

namespace SyntheticTests.Features.Worksets
{
    [TestFixture]
    [UnitTest]
    public class WorksetCatalogEngineTests
    {
        [Test]
        public void Parse_TrimsFields_NormalizesEmptyAlias_AndSkipsBlankNames()
        {
            var cells = new List<IReadOnlyList<object>>
            {
                new object[] { "  Shared Levels and Grids  ", " true ", "   ", "  Datum elements  " },
                new object[] { "   ", "FALSE", "OldName", "Should be skipped" },
                new object[] { "", "true", "", "Also skipped" },
                new object[] { "  A-Wall  ", "FALSE", "  LegacyWall  ", "  Architectural walls  " }
            };

            WorksetCatalogParseResult result = WorksetCatalogEngine.Parse(cells);

            Assert.AreEqual(2, result.Worksets.Count);
            Assert.IsEmpty(result.Warnings);

            Assert.AreEqual("Shared Levels and Grids", result.Worksets[0].Name);
            Assert.IsTrue(result.Worksets[0].Visibility);
            Assert.IsNull(result.Worksets[0].Alias);
            Assert.AreEqual("Datum elements", result.Worksets[0].Description);

            Assert.AreEqual("A-Wall", result.Worksets[1].Name);
            Assert.IsFalse(result.Worksets[1].Visibility);
            Assert.AreEqual("LegacyWall", result.Worksets[1].Alias);
            Assert.AreEqual("Architectural walls", result.Worksets[1].Description);
        }

        [TestCase("True", true)]
        [TestCase("true", true)]
        [TestCase("TRUE", true)]
        [TestCase("1", true)]
        [TestCase("", true)]
        [TestCase("False", false)]
        [TestCase("false", false)]
        [TestCase("FALSE", false)]
        [TestCase("0", false)]
        public void Parse_ParsesVisibilityCaseInsensitiveAndBinaryFlags(string rawVisibility, bool expected)
        {
            var cells = new List<IReadOnlyList<object>>
            {
                new object[] { "Workset1", rawVisibility }
            };

            WorksetCatalogParseResult result = WorksetCatalogEngine.Parse(cells);

            Assert.AreEqual(1, result.Worksets.Count);
            Assert.AreEqual(expected, result.Worksets[0].Visibility);
        }

        [Test]
        public void Parse_DeduplicatesCaseInsensitivelyKeepingFirstAndEmittingWarning()
        {
            var cells = new List<IReadOnlyList<object>>
            {
                new object[] { "M-HVAC", "true", "HVAC_Old", "First definition" },
                new object[] { "m-hvac", "false", "HVAC_New", "Duplicate definition" },
                new object[] { "M-Plumbing", "0", "", "Plumbing" }
            };

            WorksetCatalogParseResult result = WorksetCatalogEngine.Parse(cells);

            Assert.AreEqual(2, result.Worksets.Count);
            Assert.AreEqual("M-HVAC", result.Worksets[0].Name);
            Assert.IsTrue(result.Worksets[0].Visibility);
            Assert.AreEqual("HVAC_Old", result.Worksets[0].Alias);
            Assert.AreEqual("First definition", result.Worksets[0].Description);

            Assert.AreEqual("M-Plumbing", result.Worksets[1].Name);
            Assert.IsFalse(result.Worksets[1].Visibility);

            Assert.AreEqual(1, result.Warnings.Count);
            StringAssert.Contains("m-hvac", result.Warnings[0]);
        }

        [Test]
        public void FormatProjectInfo_JoinsWithNewlineAndZeroLeadingNewlines()
        {
            var worksets = new[]
            {
                new WorksetModel("Shared Levels and Grids", true, null, "Datums"),
                new WorksetModel("A-Core", false, "Core", "Core elements"),
                new WorksetModel("A-Shell", true, null, null)
            };

            WorksetProjectInfoText formatted = WorksetCatalogEngine.FormatProjectInfo(worksets);

            Assert.AreEqual("Shared Levels and Grids\nA-Core\nA-Shell", formatted.Names);
            Assert.AreEqual("True\nFalse\nTrue", formatted.Visibilities);
            Assert.AreEqual("Datums\nCore elements\n", formatted.Descriptions);
            Assert.IsFalse(formatted.Visibilities.StartsWith("\n"));
            Assert.IsFalse(formatted.Descriptions.StartsWith("\n"));
        }

        [Test]
        public void FormatProjectInfo_WhenEmpty_ReturnsEmptyStrings()
        {
            WorksetProjectInfoText formatted = WorksetCatalogEngine.FormatProjectInfo(new WorksetModel[0]);

            Assert.AreEqual(string.Empty, formatted.Names);
            Assert.AreEqual(string.Empty, formatted.Visibilities);
            Assert.AreEqual(string.Empty, formatted.Descriptions);
        }
    }
}
