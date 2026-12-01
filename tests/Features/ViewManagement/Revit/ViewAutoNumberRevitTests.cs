using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Features.ViewManagement.Commands;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Platform.Revit;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.ViewManagement
{
    /// <summary>
    /// Live Revit integration tests for View Auto-Number configuration and settings persistence.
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
    }
}
