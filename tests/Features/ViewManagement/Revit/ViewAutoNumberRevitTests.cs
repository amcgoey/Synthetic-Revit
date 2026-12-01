using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Commands;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.ViewManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using SyntheticTests.Fixtures;
using View = Autodesk.Revit.DB.View;

namespace SyntheticTests.Features.ViewManagement
{
    [TestFixture]
    [RevitAdapterTest]
    public class ViewAutoNumberRevitTests : RevitTemplateRollbackFixture
    {
        private bool _previousSuppressDiskFallback;

        protected override RevitBaselineDocumentKind BaselineKind => RevitBaselineDocumentKind.TestTemplateCopy;

        protected override void OnTestSetUp()
        {
            _previousSuppressDiskFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            SettingsManager.ClearCache();
        }

        protected override void OnTestTearDown()
        {
            SettingsManager.ClearCache();
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = _previousSuppressDiskFallback;
        }

        [Test]
        public void ExecuteAutoNumber_MultiViewportWithReservedLegend_NumbersGridAndAvoidsReserved()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, _) = ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);
                ViewSheet sheet = CreateTestSheetWithOrigin(doc, symbol, new XYZ(0.0, 0.0, 0.0));

                ViewDrafting draftingA1 = CreateDraftingView(doc, "AutoNum Drafting A1");
                ViewDrafting draftingB2 = CreateDraftingView(doc, "AutoNum Drafting B2");
                View? legend = FindFirstLegend(doc);
                Assert.IsNotNull(legend, "Expected TestTemplate to contain at least one Legend view.");

                Viewport vpA1 = PlaceViewport(doc, sheet, draftingA1, new XYZ(0.5, 0.5, 0.0), "99");
                Viewport vpB2 = PlaceViewport(doc, sheet, draftingB2, new XYZ(1.5, 1.5, 0.0), "98");
                Viewport? vpLegend = Viewport.CanAddViewToSheet(doc, sheet.Id, legend!.Id)
                    ? PlaceViewport(doc, sheet, legend, new XYZ(0.5, 0.5, 0.0), "A1")
                    : null;

                var settings = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);
                ViewAutoNumberOutcome outcome = ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, settings);

                Assert.IsTrue(outcome.Succeeded, outcome.Message);
                Assert.AreEqual(2, outcome.RenumberedCount);
                Assert.AreEqual("B2", GetDetailNumber(vpB2));

                if (vpLegend != null)
                {
                    Assert.AreEqual("A1", GetDetailNumber(vpLegend));
                    Assert.AreEqual("A1.1", GetDetailNumber(vpA1));
                    Assert.AreEqual(1, outcome.Collisions.Count);
                }
                else
                {
                    Assert.AreEqual("A1", GetDetailNumber(vpA1));
                    Assert.IsEmpty(outcome.Collisions);
                }
            });
        }

        [Test]
        public void ExecuteAutoNumber_SameCellCollisionAndNegativeCoords_DisambiguatesAndReports()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, _) = ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);
                ViewSheet sheet = CreateTestSheetWithOrigin(doc, symbol, new XYZ(5.0, 5.0, 0.0));

                ViewDrafting v1 = CreateDraftingView(doc, "Collision View 1");
                ViewDrafting v2 = CreateDraftingView(doc, "Collision View 2");
                ViewDrafting vNeg = CreateDraftingView(doc, "Negative Coord View");

                Viewport vp1 = PlaceViewport(doc, sheet, v1, new XYZ(6.2, 6.2, 0.0), "1");
                Viewport vp2 = PlaceViewport(doc, sheet, v2, new XYZ(6.4, 6.4, 0.0), "2");
                Viewport vpNeg = PlaceViewport(doc, sheet, vNeg, new XYZ(3.5, 3.5, 0.0), "3");

                var settings = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);
                ViewAutoNumberOutcome outcome = ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, settings);

                Assert.IsTrue(outcome.Succeeded, outcome.Message);
                Assert.AreEqual(3, outcome.RenumberedCount);
                Assert.AreEqual("B2.1", GetDetailNumber(vp1));
                Assert.AreEqual("B2.2", GetDetailNumber(vp2));
                Assert.AreEqual("-A-1", GetDetailNumber(vpNeg));
                Assert.AreEqual(2, outcome.Collisions.Count);
                Assert.AreEqual(1, outcome.NegativeCoordinateViewports.Count);
            });
        }

        [Test]
        public void ExecuteAutoNumber_HiddenTitleViewport_FallsBackToBoxCenter()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, _) = ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);
                ViewSheet sheet = CreateTestSheetWithOrigin(doc, symbol, new XYZ(0.0, 0.0, 0.0));

                ViewDrafting view = CreateDraftingView(doc, "Hidden Title View");
                Viewport vp = PlaceViewport(doc, sheet, view, new XYZ(1.5, 1.5, 0.0), "10");

                doc.ExecuteTransaction("Hide viewport title", FailurePipelines.ObserveOnly(), () =>
                {
                    ElementType? vpType = doc.GetElement(vp.GetTypeId()) as ElementType;
                    ElementType? noTitleType = vpType?.Duplicate("Synthetic_NoTitle_Test");
                    Parameter? showLabel = noTitleType?.get_Parameter(BuiltInParameter.VIEWPORT_ATTR_SHOW_LABEL);
                    if (noTitleType != null && showLabel != null && !showLabel.IsReadOnly)
                    {
                        showLabel.Set(0);
                        vp.ChangeTypeId(noTitleType.Id);
                    }
                });

                var settings = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);
                ViewAutoNumberOutcome outcome = ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, settings);

                Assert.IsTrue(outcome.Succeeded, outcome.Message);
                Assert.AreEqual(1, outcome.RenumberedCount);
                Assert.AreEqual("B2", GetDetailNumber(vp));
            });
        }

        [Test]
        public void ExecuteAutoNumber_DefensiveGuards_RejectInvalidInputsBeforeTransaction()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, string nonDoubleParam) =
                    ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);
                ViewSheet? sheet = null;
                doc.ExecuteTransaction("Create empty sheet", FailurePipelines.ObserveOnly(), () =>
                {
                    sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                });
                ViewDrafting nonSheetView = CreateDraftingView(doc, "NonSheet Active View");

                var validSettings = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);

                // 1. Non-sheet active view
                Assert.AreEqual(
                    ViewAutoNumberStatus.NotASheetView,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, nonSheetView, validSettings).Status);

                // 2. Invalid settings
                Assert.AreEqual(
                    ViewAutoNumberStatus.InvalidSettings,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, new ViewAutoNumSettings("", "", "", "")).Status);

                // 3. Missing family
                Assert.AreEqual(
                    ViewAutoNumberStatus.FamilyNotFound,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, new ViewAutoNumSettings("MissingFam", "MissingType", paramX, paramY)).Status);

                // 4. Missing spacing parameter
                Assert.AreEqual(
                    ViewAutoNumberStatus.InvalidSpacingParameter,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, "MissingParam", paramY)).Status);

                // 5. Non-Double spacing parameter
                Assert.AreEqual(
                    ViewAutoNumberStatus.InvalidSpacingParameter,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, nonDoubleParam, paramY)).Status);

                // 6. Missing origin marker on sheet
                Assert.AreEqual(
                    ViewAutoNumberStatus.OriginMarkerNotFoundOnSheet,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, validSettings).Status);

                // 7. Non-positive spacing parameter
                doc.ExecuteTransaction("Set zero spacing", FailurePipelines.ObserveOnly(), () =>
                {
                    Parameter p = symbol.GetParameters(paramX).First(x => x.StorageType == StorageType.Double);
                    p.Set(0.0);
                });
                Assert.AreEqual(
                    ViewAutoNumberStatus.InvalidSpacingParameter,
                    ViewsAutoNumber.ExecuteAutoNumber(doc, sheet, validSettings).Status);
            });
        }

        [Test]
        public void ExecuteAutoNumber_CancelledMidRun_RollsBackCleanlyWithZeroTempResidue()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, _) = ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);
                ViewSheet sheet = CreateTestSheetWithOrigin(doc, symbol, new XYZ(0.0, 0.0, 0.0));

                ViewDrafting v1 = CreateDraftingView(doc, "Cancel View 1");
                ViewDrafting v2 = CreateDraftingView(doc, "Cancel View 2");
                Viewport vp1 = PlaceViewport(doc, sheet, v1, new XYZ(0.5, 0.5, 0.0), "11");
                Viewport vp2 = PlaceViewport(doc, sheet, v2, new XYZ(1.5, 1.5, 0.0), "12");

                int checks = 0;
                var settings = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);
                ViewAutoNumberOutcome outcome = ViewsAutoNumber.ExecuteAutoNumber(
                    doc,
                    sheet,
                    settings,
                    isCancelled: () => ++checks >= 2);

                Assert.AreEqual(ViewAutoNumberStatus.Cancelled, outcome.Status);
                Assert.AreEqual("11", GetDetailNumber(vp1));
                Assert.AreEqual("12", GetDetailNumber(vp2));
                Assert.IsFalse(GetDetailNumber(vp1).StartsWith("!!", StringComparison.Ordinal));
                Assert.IsFalse(GetDetailNumber(vp2).StartsWith("!!", StringComparison.Ordinal));
            });
        }

        private static (FamilySymbol Symbol, string ParamX, string ParamY, string NonDoubleParam) ResolveTestOriginSymbol(
            Document doc,
            double xSpacing,
            double ySpacing)
        {
            List<FamilySymbol> annotationSymbols = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                .Cast<FamilySymbol>()
                .ToList();

            FamilySymbol? chosen = null;
            List<Parameter>? doubleParams = null;
            Parameter? nonDoubleParam = null;

            foreach (FamilySymbol fs in annotationSymbols)
            {
                List<Parameter> writableDoubles = fs.Parameters
                    .Cast<Parameter>()
                    .Where(p => p?.Definition != null && p.StorageType == StorageType.Double && !p.IsReadOnly)
                    .ToList();

                Parameter? nonDouble = fs.Parameters
                    .Cast<Parameter>()
                    .FirstOrDefault(p => p?.Definition != null && p.StorageType != StorageType.Double);

                if (writableDoubles.Count >= 2 && nonDouble != null)
                {
                    chosen = fs;
                    doubleParams = writableDoubles;
                    nonDoubleParam = nonDouble;
                    break;
                }
            }

            Assert.IsNotNull(chosen, "Expected TestTemplate to contain a Generic Annotation symbol with >= 2 writable Double parameters.");

            doc.ExecuteTransaction("Configure test origin symbol", FailurePipelines.ObserveOnly(), () =>
            {
                if (!chosen!.IsActive)
                {
                    chosen.Activate();
                }

                doubleParams![0].Set(xSpacing);
                doubleParams[1].Set(ySpacing);
            });

            return (chosen!, doubleParams![0].Definition.Name, doubleParams[1].Definition.Name, nonDoubleParam!.Definition.Name);
        }

        private static ViewSheet CreateTestSheetWithOrigin(Document doc, FamilySymbol symbol, XYZ originPoint)
        {
            ViewSheet? sheet = null;
            doc.ExecuteTransaction("Create test sheet and origin marker", FailurePipelines.ObserveOnly(), () =>
            {
                sheet = ViewSheet.Create(doc, ElementId.InvalidElementId);
                doc.Create.NewFamilyInstance(originPoint, symbol, sheet);
            });
            return sheet!;
        }

        private static ViewDrafting CreateDraftingView(Document doc, string name)
        {
            ViewDrafting? drafting = null;
            doc.ExecuteTransaction("Create test drafting view", FailurePipelines.ObserveOnly(), () =>
            {
                ViewFamilyType draftingType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType))
                    .Cast<ViewFamilyType>()
                    .First(vft => vft.ViewFamily == ViewFamily.Drafting);
                drafting = ViewDrafting.Create(doc, draftingType.Id);
                drafting.Name = name;
                doc.Create.NewDetailCurve(drafting, Line.CreateBound(XYZ.Zero, new XYZ(1.0, 0.0, 0.0)));
            });
            return drafting!;
        }

        private static Viewport PlaceViewport(Document doc, ViewSheet sheet, View view, XYZ center, string detailNumber)
        {
            Viewport? vp = null;
            doc.ExecuteTransaction("Place test viewport", FailurePipelines.ObserveOnly(), () =>
            {
                vp = Viewport.Create(doc, sheet.Id, view.Id, center);
                Parameter? param = vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                if (param != null && !param.IsReadOnly)
                {
                    param.Set(detailNumber);
                }
            });
            return vp!;
        }

        private static View? FindFirstLegend(Document doc) =>
            new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.Legend);

        private static string GetDetailNumber(Viewport vp) =>
            vp.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER)?.AsString() ?? string.Empty;
    }
}
