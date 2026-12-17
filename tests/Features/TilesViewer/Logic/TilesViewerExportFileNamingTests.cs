using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Services;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class TilesViewerExportFileNamingTests
    {
        [Test]
        public void ResolveUniqueFilePath_FormatsExpectedPatternAndFallsBackToAdHoc()
        {
            var fixedTime = new DateTime(2026, 12, 17, 14, 5, 9);
            string path = TilesViewerExportFileNaming.ResolveUniqueFilePath(
                @"C:\Exports",
                "Tower Project",
                null,
                1920,
                1080,
                () => fixedTime,
                _ => false);

            Assert.AreEqual(@"C:\Exports\Tower Project_AdHoc_1920x1080_20261217_140509.png", path);
        }

        [Test]
        public void ResolveUniqueFilePath_NeutralizesWindowsReservedNamesAndInvalidChars()
        {
            var fixedTime = new DateTime(2026, 12, 17, 14, 5, 9);
            string path = TilesViewerExportFileNaming.ResolveUniqueFilePath(
                @"C:\Exports",
                "CON",
                "NUL:View*1.",
                3840,
                2160,
                () => fixedTime,
                _ => false);

            string fileName = Path.GetFileName(path);
            StringAssert.StartsWith("_CON_", fileName);
            Assert.IsFalse(fileName.Contains(":"));
            Assert.IsFalse(fileName.Contains("*"));
        }

        [Test]
        public void ResolveUniqueFilePath_AppendsCollisionSuffixes()
        {
            var fixedTime = new DateTime(2026, 12, 17, 14, 5, 9);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"C:\Exports\Proj_View1_1920x1080_20261217_140509.png",
                @"C:\Exports\Proj_View1_1920x1080_20261217_140509_2.png"
            };

            string path = TilesViewerExportFileNaming.ResolveUniqueFilePath(
                @"C:\Exports",
                "Proj",
                "View1",
                1920,
                1080,
                () => fixedTime,
                existing.Contains);

            Assert.AreEqual(@"C:\Exports\Proj_View1_1920x1080_20261217_140509_3.png", path);
        }

        [Test]
        public void ResolveUniqueFilePath_BudgetsTotalPathLengthTo250AndThrowsWhenFolderTooLong()
        {
            var fixedTime = new DateTime(2026, 12, 17, 14, 5, 9);
            string longFolder = @"C:\" + new string('a', 190);
            string path = TilesViewerExportFileNaming.ResolveUniqueFilePath(
                longFolder,
                new string('P', 80),
                new string('V', 80),
                1920,
                1080,
                () => fixedTime,
                _ => false);

            Assert.LessOrEqual(path.Length, TilesViewerExportFileNaming.MaxTotalPathLength);

            string impossibleFolder = @"C:\" + new string('a', 235);
            Assert.Throws<PathTooLongException>(() =>
                TilesViewerExportFileNaming.ResolveUniqueFilePath(
                    impossibleFolder,
                    "Proj",
                    "View",
                    1920,
                    1080,
                    () => fixedTime,
                    _ => false));
        }
    }
}
