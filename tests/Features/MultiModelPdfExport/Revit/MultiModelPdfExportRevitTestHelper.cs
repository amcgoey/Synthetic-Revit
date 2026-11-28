using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.MultiModelPdfExport.Models;
using Synthetic.Platform.Revit;
using View = Autodesk.Revit.DB.View;

namespace SyntheticTests.Features.MultiModelPdfExport
{
    /// <summary>
    /// Shared stateless seeding, job construction, and PDF header assertion helpers
    /// for Multi-Model PDF Export isolated-document Revit integration tests.
    /// </summary>
    internal static class MultiModelPdfExportRevitTestHelper
    {
        /// <summary>
        /// Seeds an isolated document with ordered and mixed-skip Print Sets, a placeholder sheet,
        /// a non-printable schedule, and a named <see cref="ExportPDFSettings"/> setup.
        /// </summary>
        public static ExportFixtureSuite SeedExportFixtureSuite(Document doc)
        {
            ExportFixtureSuite? suite = null;
            doc.ExecuteTransaction("Seed MultiModelPdfExport Fixture", FailurePipelines.ObserveOnly(), () =>
            {
                ElementId titleBlockId = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .WhereElementIsElementType()
                    .FirstElementId() ?? ElementId.InvalidElementId;

                ViewSheet sheetA101 = ViewSheet.Create(doc, titleBlockId);
                sheetA101.SheetNumber = "PDF-101";
                sheetA101.Name = "FLOOR PLAN LEVEL 1";

                ViewSheet sheetA201 = ViewSheet.Create(doc, titleBlockId);
                sheetA201.SheetNumber = "PDF-201";
                sheetA201.Name = "EXTERIOR ELEVATIONS";

                ViewSheet placeholderSheet = ViewSheet.CreatePlaceholder(doc);
                placeholderSheet.SheetNumber = "PDF-900";
                placeholderSheet.Name = "UNPLACED PLACEHOLDER";

                ViewSchedule wallSchedule = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_Walls));
                wallSchedule.Name = "WALL SCHEDULE";

                PrintManager printManager = doc.PrintManager;
                printManager.PrintRange = PrintRange.Select;
                printManager.Apply();
                ViewSheetSetting setting = printManager.ViewSheetSetting;

                // 1. Ordered manual Print Set: Sheet PDF-201 then Sheet PDF-101
                var orderedSet = new ViewSet();
                orderedSet.Insert(sheetA201);
                orderedSet.Insert(sheetA101);
                setting.CurrentViewSheetSet = setting.InSession;
                setting.CurrentViewSheetSet.Views = orderedSet;
                Assert.IsTrue(setting.SaveAs("CD Ordered Set"), "Failed to seed 'CD Ordered Set'.");

                ViewSheetSet savedOrdered = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheetSet))
                    .Cast<ViewSheetSet>()
                    .First(s => string.Equals(s.Name, "CD Ordered Set", StringComparison.Ordinal));
                savedOrdered.IsAutomatic = false;
                savedOrdered.OrderedViewList = new List<View> { sheetA201, sheetA101 };

                // 2. Mixed Print Set with printable sheet + unplaced placeholder sheet + non-printable schedule
                var mixedSet = new ViewSet();
                mixedSet.Insert(sheetA101);
                mixedSet.Insert(placeholderSheet);
                if (!wallSchedule.CanBePrinted)
                {
                    mixedSet.Insert(wallSchedule);
                }
                setting.CurrentViewSheetSet = setting.InSession;
                setting.CurrentViewSheetSet.Views = mixedSet;
                Assert.IsTrue(setting.SaveAs("Mixed Skip Set"), "Failed to seed 'Mixed Skip Set'.");

                // 3. Named ExportPDFSettings option
                var pdfOpts = new PDFExportOptions
                {
                    PaperFormat = ExportPaperFormat.ARCH_D,
                    ZoomType = ZoomType.Zoom,
                    ZoomPercentage = 100,
                    Combine = true
                };
                ExportPDFSettings.Create(doc, "INC_SmokeSetup", pdfOpts);

                suite = new ExportFixtureSuite
                {
                    SheetA101 = sheetA101,
                    SheetA201 = sheetA201,
                    PlaceholderSheet = placeholderSheet,
                    WallSchedule = wallSchedule
                };
            });

            return suite!;
        }

        /// <summary>
        /// Seeds a single <see cref="ViewSheet"/> and saves it into a named Print Set inside <paramref name="doc"/>.
        /// </summary>
        public static void SeedSimpleSheetAndSet(Document doc, string sheetNumber, string sheetName, string printSetName)
        {
            doc.ExecuteTransaction("Seed Sheet and Print Set", FailurePipelines.ObserveOnly(), () =>
            {
                ElementId titleBlockId = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .WhereElementIsElementType()
                    .FirstElementId() ?? ElementId.InvalidElementId;

                ViewSheet sheet = ViewSheet.Create(doc, titleBlockId);
                sheet.SheetNumber = sheetNumber;
                sheet.Name = sheetName;

                PrintManager pm = doc.PrintManager;
                pm.PrintRange = PrintRange.Select;
                pm.Apply();
                ViewSheetSetting setting = pm.ViewSheetSetting;
                var viewSet = new ViewSet();
                viewSet.Insert(sheet);
                setting.CurrentViewSheetSet = setting.InSession;
                setting.CurrentViewSheetSet.Views = viewSet;
                Assert.IsTrue(setting.SaveAs(printSetName), $"Failed to save Print Set '{printSetName}'.");
            });
        }

        /// <summary>
        /// Creates a <see cref="MultiModelPdfDocumentJob"/> from a harvested <see cref="MultiModelPdfDocumentSnapshot"/>.
        /// </summary>
        public static MultiModelPdfDocumentJob CreateJob(
            MultiModelPdfDocumentSnapshot docSnapshot,
            string printSetName,
            string pdfSetupId,
            MultiModelPdfFileMode fileMode,
            string outputFolder,
            string outputFileToken)
        {
            return new MultiModelPdfDocumentJob(
                documentKey: docSnapshot.DocumentKey,
                documentTitle: docSnapshot.DocumentTitle,
                origin: docSnapshot.Origin,
                storage: docSnapshot.Storage,
                printSetName: printSetName,
                pdfSetupId: pdfSetupId,
                fileMode: fileMode,
                outputFolder: outputFolder,
                outputFileToken: outputFileToken);
        }

        /// <summary>
        /// Asserts that <paramref name="pdfPath"/> exists, is non-trivial in size, and starts with a valid <c>%PDF-</c> header.
        /// </summary>
        public static void AssertPdfHeaderValid(string pdfPath)
        {
            Assert.IsTrue(File.Exists(pdfPath), $"Expected generated PDF at '{pdfPath}'.");
            byte[] bytes = File.ReadAllBytes(pdfPath);
            Assert.Greater(bytes.Length, 100, $"Expected non-trivial PDF size at '{pdfPath}'.");
            string header = Encoding.ASCII.GetString(bytes, 0, Math.Min(5, bytes.Length));
            Assert.AreEqual("%PDF-", header, $"Expected valid %PDF- magic header in '{pdfPath}'.");
        }
    }

    /// <summary>
    /// Seeded Revit elements produced by <see cref="MultiModelPdfExportRevitTestHelper.SeedExportFixtureSuite"/>.
    /// </summary>
    internal sealed class ExportFixtureSuite
    {
        public ViewSheet SheetA101 { get; set; } = null!;
        public ViewSheet SheetA201 { get; set; } = null!;
        public ViewSheet PlaceholderSheet { get; set; } = null!;
        public ViewSchedule WallSchedule { get; set; } = null!;
    }
}
