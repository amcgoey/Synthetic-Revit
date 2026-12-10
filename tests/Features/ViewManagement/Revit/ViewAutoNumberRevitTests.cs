using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Commands;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.ViewManagement.Utilities;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using View = Autodesk.Revit.DB.View;

namespace SyntheticTests.Features.ViewManagement
{
    /// <summary>
    /// Live Revit integration tests for View Auto-Number execution, configuration, and settings persistence.
    /// </summary>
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

        [Test]
        public void BuildAnnotationSymbolChoices_ReturnsGenericAnnotationSymbolsKeyedByUniqueId_AndPreservesDuplicatesInDropdownViewModel()
        {
            WithRolledBackDocument(doc =>
            {
                List<FamilySymbol> genericSymbols = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .ToList();

                Assert.GreaterOrEqual(
                    genericSymbols.Count,
                    2,
                    "TestTemplate should contain at least two Generic Annotation symbols.");

                IReadOnlyList<(string DisplayName, string Key)> choices =
                    ViewAutoNumberConfig.BuildAnnotationSymbolChoices(doc);

                Assert.AreEqual(genericSymbols.Count, choices.Count);
                foreach (FamilySymbol symbol in genericSymbols)
                {
                    string expectedDisplay = $"{symbol.Family.Name} | {symbol.Name}";
                    Assert.IsTrue(
                        choices.Any(c => c.DisplayName == expectedDisplay && c.Key == symbol.UniqueId),
                        $"Expected choice '{expectedDisplay}' with UniqueId '{symbol.UniqueId}'.");
                }

                // Verify DropdownSelectionViewModel.SetKeyedItems preserves duplicate "Family | Type" display names
                // using distinct FamilySymbol.UniqueId keys and resolves each back via doc.GetElement(SelectedKey).
                FamilySymbol first = genericSymbols[0];
                FamilySymbol second = genericSymbols[1];
                var duplicateChoices = new List<(string DisplayName, string Key)>
                {
                    ($"{first.Family.Name} | {first.Name}", first.UniqueId),
                    ($"{first.Family.Name} | {first.Name}", second.UniqueId)
                };

                var vm = new DropdownSelectionViewModel();
                vm.SetKeyedItems(duplicateChoices);

                List<string> vmItems = vm.Items.ToList();
                Assert.AreEqual(2, vmItems.Count);
                Assert.AreNotEqual(vmItems[0], vmItems[1]);

                var resolvedIds = new List<ElementId>();
                foreach (string item in vmItems)
                {
                    vm.SelectedItem = item;
                    Element? resolved = doc.GetElement(vm.SelectedKey);
                    Assert.IsInstanceOf<FamilySymbol>(resolved);
                    resolvedIds.Add(resolved!.Id);
                }

                CollectionAssert.AreEquivalent(
                    new[] { first.Id, second.Id },
                    resolvedIds);
            });
        }

        [Test]
        public void GetGridSpacingParameterNames_ReturnsDistinctSortedDoubleParametersOnly()
        {
            Assert.IsEmpty(ViewAutoNumberConfig.GetGridSpacingParameterNames(null));

            WithRolledBackDocument(doc =>
            {
                FamilySymbol? symbol = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => fs.Parameters.Cast<Parameter>().Any(p => p.StorageType == StorageType.Double));

                Assert.IsNotNull(symbol, "TestTemplate should contain a Generic Annotation symbol with at least one Double parameter.");

                IReadOnlyList<string> paramNames = ViewAutoNumberConfig.GetGridSpacingParameterNames(symbol);

                List<string> expectedDoubleNames = symbol!.Parameters
                    .Cast<Parameter>()
                    .Where(p => p.StorageType == StorageType.Double && !string.IsNullOrWhiteSpace(p.Definition?.Name))
                    .Select(p => p.Definition!.Name)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToList();

                CollectionAssert.AreEqual(expectedDoubleNames, paramNames);

                List<string> nonDoubleOnlyNames = symbol.Parameters
                    .Cast<Parameter>()
                    .Where(p => p.StorageType != StorageType.Double && !string.IsNullOrWhiteSpace(p.Definition?.Name))
                    .Select(p => p.Definition!.Name)
                    .Except(expectedDoubleNames, StringComparer.Ordinal)
                    .ToList();

                foreach (string nonDouble in nonDoubleOnlyNames)
                {
                    CollectionAssert.DoesNotContain(paramNames, nonDouble);
                }
            });
        }

        [Test]
        public void ExecuteConfiguration_WhenCancelledAtAnyStep_DoesNotMutateSavedSettingsAndReturnsCancelled()
        {
            WithRolledBackDocument(doc =>
            {
                var initial = new ViewAutoNumSettings
                {
                    ViewAutoNumFamily = "InitialFamily",
                    ViewAutoNumFamilyType = "InitialType",
                    ViewAutoNumXGridName = "InitialX",
                    ViewAutoNumYGridName = "InitialY"
                };
                SettingsManager.Save(doc, initial);

                // Pick a Generic Annotation symbol that has at least 1 Double parameter
                FamilySymbol? targetSymbol = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => ViewAutoNumberConfig.GetGridSpacingParameterNames(fs).Count > 0);
                Assert.IsNotNull(targetSymbol);

                // 1. Cancel at SelectFamily
                Result cancelFamily = ViewAutoNumberConfig.ExecuteConfiguration(
                    doc,
                    _ => (false, null),
                    (_, _) => (true, "Unused"));
                Assert.AreEqual(Result.Cancelled, cancelFamily);

                // 2. Cancel at X Grid
                Result cancelX = ViewAutoNumberConfig.ExecuteConfiguration(
                    doc,
                    _ => (true, targetSymbol!.UniqueId),
                    (_, isX) => (false, null));
                Assert.AreEqual(Result.Cancelled, cancelX);

                // 3. Cancel at Y Grid
                Result cancelY = ViewAutoNumberConfig.ExecuteConfiguration(
                    doc,
                    _ => (true, targetSymbol!.UniqueId),
                    (names, isX) => isX ? (true, names[0]) : (false, null));
                Assert.AreEqual(Result.Cancelled, cancelY);

                SettingsManager.ClearCache();
                ViewAutoNumSettings afterCancels = SettingsManager.Get<ViewAutoNumSettings>(doc);
                Assert.AreEqual("InitialFamily", afterCancels.ViewAutoNumFamily);
                Assert.AreEqual("InitialType", afterCancels.ViewAutoNumFamilyType);
                Assert.AreEqual("InitialX", afterCancels.ViewAutoNumXGridName);
                Assert.AreEqual("InitialY", afterCancels.ViewAutoNumYGridName);
            });
        }

        [Test]
        public void ExecuteConfiguration_WhenConfirmed_PassesDoubleParametersToBothPromptsAndPersistsRoundTrip()
        {
            WithRolledBackDocument(doc =>
            {
                FamilySymbol? targetSymbol = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs => ViewAutoNumberConfig.GetGridSpacingParameterNames(fs).Count >= 1);
                Assert.IsNotNull(targetSymbol);

                IReadOnlyList<string> expectedParams = ViewAutoNumberConfig.GetGridSpacingParameterNames(targetSymbol);
                string chosenX = expectedParams[0];
                string chosenY = expectedParams[expectedParams.Count - 1];

                IReadOnlyList<string>? xPromptList = null;
                IReadOnlyList<string>? yPromptList = null;

                Result result = ViewAutoNumberConfig.ExecuteConfiguration(
                    doc,
                    choices =>
                    {
                        Assert.IsTrue(choices.Any(c => c.Key == targetSymbol!.UniqueId));
                        return (true, targetSymbol!.UniqueId);
                    },
                    (paramNames, isXGrid) =>
                    {
                        if (isXGrid)
                        {
                            xPromptList = paramNames;
                            return (true, chosenX);
                        }

                        yPromptList = paramNames;
                        return (true, chosenY);
                    });

                Assert.AreEqual(Result.Succeeded, result);
                CollectionAssert.AreEqual(expectedParams, xPromptList);
                CollectionAssert.AreEqual(expectedParams, yPromptList);

                SettingsManager.ClearCache();
                ViewAutoNumSettings reloaded = SettingsManager.Get<ViewAutoNumSettings>(doc);
                Assert.AreEqual(targetSymbol!.Family.Name, reloaded.ViewAutoNumFamily);
                Assert.AreEqual(targetSymbol.Name, reloaded.ViewAutoNumFamilyType);
                Assert.AreEqual(chosenX, reloaded.ViewAutoNumXGridName);
                Assert.AreEqual(chosenY, reloaded.ViewAutoNumYGridName);
            });
        }

        [Test]
        public void ExecuteConfiguration_WhenNoGenericAnnotations_ShowsDiagnosticAndReturnsCancelled()
        {
            WithRolledBackDocument(doc =>
            {
                List<ElementId> genericFamilyIds = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .Select(fs => fs.Family.Id)
                    .Distinct()
                    .ToList();

                if (genericFamilyIds.Count > 0)
                {
                    doc.ExecuteTransaction("Delete Generic Annotation Families", FailurePipelines.ObserveOnly(), () =>
                    {
                        doc.Delete(genericFamilyIds);
                    });
                }

                string? diagnosticMessage = null;
                Result result = ViewAutoNumberConfig.ExecuteConfiguration(
                    doc,
                    _ => throw new AssertionException("SelectFamily should not be called when no Generic Annotation families exist."),
                    (_, _) => throw new AssertionException("SelectGrid should not be called when no Generic Annotation families exist."),
                    (_, msg) => diagnosticMessage = msg);

                Assert.AreEqual(Result.Cancelled, result);
                Assert.IsNotNull(diagnosticMessage);
                StringAssert.Contains("Generic Annotation", diagnosticMessage);
            });
        }

        [Test]
        public void ViewAutoNumSettingsExtensions_FiltersByGenericAnnotationCategoryOnly()
        {
            WithRolledBackDocument(doc =>
            {
                IReadOnlyList<string> familyNames = ViewAutoNumSettingsExtensions.GetAnnotationFamilyNames(doc);

                List<string> expectedGenericFamilies = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .Select(fs => fs.Family?.Name)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Cast<string>()
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToList();

                CollectionAssert.AreEqual(expectedGenericFamilies, familyNames);

                // Ensure a non-Generic-Annotation annotation family (e.g., TitleBlocks) is NOT accepted by IsValid(doc)
                FamilySymbol? nonGenericAnnotation = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs =>
                        fs.Category != null &&
                        fs.Category.CategoryType == CategoryType.Annotation &&
                        !fs.Category.Id.Equals(new ElementId(BuiltInCategory.OST_GenericAnnotation)) &&
                        fs.Family != null &&
                        !expectedGenericFamilies.Contains(fs.Family.Name, StringComparer.OrdinalIgnoreCase));

                if (nonGenericAnnotation != null)
                {
                    var nonGenericSettings = new ViewAutoNumSettings
                    {
                        ViewAutoNumFamily = nonGenericAnnotation.Family.Name,
                        ViewAutoNumFamilyType = nonGenericAnnotation.Name,
                        ViewAutoNumXGridName = "X",
                        ViewAutoNumYGridName = "Y"
                    };

                    Assert.IsFalse(
                        nonGenericSettings.IsValid(doc),
                        "Non-OST_GenericAnnotation annotation families must not be treated as valid ViewAutoNumber origin markers.");
                }
            });
        }

        [Test]
        public void ResolveFamilySymbol_IgnoresNonGenericAnnotationSymbolsWithMatchingNames()
        {
            WithRolledBackDocument(doc =>
            {
                FamilySymbol? nonGeneric = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs =>
                        fs.Category != null &&
                        !fs.Category.Id.Equals(new ElementId(BuiltInCategory.OST_GenericAnnotation)) &&
                        fs.Family != null &&
                        !string.IsNullOrWhiteSpace(fs.Family.Name) &&
                        !string.IsNullOrWhiteSpace(fs.Name));

                Assert.IsNotNull(nonGeneric, "Expected TestTemplate to contain at least one non-Generic-Annotation FamilySymbol.");

                // Ensure no Generic Annotation symbol happens to share the exact same family+type name.
                bool genericCollision = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericAnnotation)
                    .Cast<FamilySymbol>()
                    .Any(fs =>
                        fs.Family != null &&
                        fs.Family.Name.Equals(nonGeneric!.Family.Name, StringComparison.OrdinalIgnoreCase) &&
                        fs.Name.Equals(nonGeneric.Name, StringComparison.OrdinalIgnoreCase));
                Assert.IsFalse(genericCollision, "Precondition: chosen non-generic symbol should not collide with an existing Generic Annotation.");

                FamilySymbol? resolved = ViewAutoNumberUtility.ResolveFamilySymbol(
                    doc,
                    nonGeneric!.Family.Name,
                    nonGeneric.Name);

                Assert.IsNull(resolved, "ResolveFamilySymbol must be scoped exclusively to OST_GenericAnnotation.");
            });
        }

        [Test]
        public void TryGetPositiveDoubleParameter_ResolvesCaseInsensitivelyAndRejectsInvalidValues()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, _, string nonDoubleParam) =
                    ResolveTestOriginSymbol(doc, xSpacing: 2.5, ySpacing: 3.0);

                string invertedCaseName = string.Equals(paramX, paramX.ToUpperInvariant(), StringComparison.Ordinal)
                    ? paramX.ToLowerInvariant()
                    : paramX.ToUpperInvariant();

                Assert.IsTrue(
                    ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, paramX, out double exactValue));
                Assert.AreEqual(2.5, exactValue, 1e-6);

                Assert.IsTrue(
                    ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, invertedCaseName, out double caseInsensitiveValue),
                    "TryGetPositiveDoubleParameter should resolve parameter names case-insensitively.");
                Assert.AreEqual(2.5, caseInsensitiveValue, 1e-6);

                Assert.IsFalse(ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, nonDoubleParam, out _));
                Assert.IsFalse(ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, "NonExistentGridParam", out _));

                doc.ExecuteTransaction("Set zero spacing", FailurePipelines.ObserveOnly(), () =>
                {
                    symbol.LookupParameter(paramX)!.Set(0.0);
                });

                Assert.IsFalse(ViewAutoNumberUtility.TryGetPositiveDoubleParameter(symbol, paramX, out _));
            });
        }

        [Test]
        public void ViewAutoNumSettingsExtensions_IsValid_ValidatesGridParametersAndCaseInsensitiveLookup()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, string nonDoubleParam) =
                    ResolveTestOriginSymbol(doc, xSpacing: 1.5, ySpacing: 2.0);

                string mixedX = paramX.ToUpperInvariant();
                string mixedY = paramY.ToLowerInvariant();

                var validMixedCase = new ViewAutoNumSettings(
                    symbol.Family.Name.ToLowerInvariant(),
                    symbol.Name.ToUpperInvariant(),
                    mixedX,
                    mixedY);
                Assert.IsTrue(validMixedCase.IsValid(doc));

                var missingParam = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, "Missing_X", paramY);
                Assert.IsFalse(missingParam.IsValid(doc));

                var nonDouble = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, nonDoubleParam, paramY);
                Assert.IsFalse(nonDouble.IsValid(doc));

                doc.ExecuteTransaction("Set non-positive Y spacing", FailurePipelines.ObserveOnly(), () =>
                {
                    symbol.LookupParameter(paramY)!.Set(0.0);
                });

                var zeroSpacing = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);
                Assert.IsFalse(zeroSpacing.IsValid(doc));
            });
        }

        [Test]
        public void ViewAutoNumSettingsExtensions_And_ResolveFamilySymbol_GuardNullAndClosedDocuments()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, _) =
                    ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);
                var settings = new ViewAutoNumSettings(symbol.Family.Name, symbol.Name, paramX, paramY);

                Document closedDoc = doc.Application.NewProjectDocument(UnitSystem.Imperial);
                Assert.IsTrue(closedDoc.Close(false));
                Assert.IsFalse(closedDoc.IsValidObject);

                Assert.IsNull(ViewAutoNumberUtility.ResolveFamilySymbol(null!, symbol.Family.Name, symbol.Name));
                Assert.IsNull(ViewAutoNumberUtility.ResolveFamilySymbol(closedDoc, symbol.Family.Name, symbol.Name));

                Assert.IsFalse(settings.IsValid(null!));
                Assert.IsFalse(settings.IsValid(closedDoc));

                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetAnnotationFamilyNames(null!));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetAnnotationFamilyNames(closedDoc));

                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetAnnotationTypeNames(null!, symbol.Family.Name));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetAnnotationTypeNames(closedDoc, symbol.Family.Name));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetAnnotationTypeNames(doc, "   "));

                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(null!, symbol.Family.Name, symbol.Name));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(closedDoc, symbol.Family.Name, symbol.Name));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(doc, "   ", symbol.Name));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(doc, symbol.Family.Name, "   "));
            });
        }

        [Test]
        public void ViewAutoNumSettingsExtensions_GetGridSpacingParameterNames_ResolvesCaseInsensitivelyAndMatchesUtility()
        {
            WithRolledBackDocument(doc =>
            {
                (FamilySymbol symbol, string paramX, string paramY, string nonDoubleParam) =
                    ResolveTestOriginSymbol(doc, xSpacing: 1.0, ySpacing: 1.0);

                IReadOnlyList<string> expected = ViewAutoNumberUtility.GetGridSpacingParameterNames(symbol);
                IReadOnlyList<string> exact = ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(
                    doc,
                    symbol.Family.Name,
                    symbol.Name);
                IReadOnlyList<string> caseInsensitive = ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(
                    doc,
                    symbol.Family.Name.ToLowerInvariant(),
                    symbol.Name.ToUpperInvariant());

                CollectionAssert.AreEqual(expected, exact);
                CollectionAssert.AreEqual(expected, caseInsensitive);
                CollectionAssert.Contains(exact, paramX);
                CollectionAssert.Contains(exact, paramY);
                CollectionAssert.DoesNotContain(exact, nonDoubleParam);

                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(
                    doc,
                    "MissingAnnotationFamily",
                    symbol.Name));
                Assert.IsEmpty(ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(
                    doc,
                    symbol.Family.Name,
                    "MissingAnnotationType"));
            });
        }
    }
}
