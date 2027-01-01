using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class FamilyPlatformHelpersRevitTests : RevitIsolatedDocumentFixture
    {
        private const string FamilyFixtureFileName = "FamilyManagementTestFixture2023.rvt";

        private Document OpenIsolatedFamilyFixtureCopy()
        {
            string fixturePath = Path.Combine(
                TestPathHelper.GetProjectRoot(),
                "tests",
                "Assets",
                "test_models",
                FamilyFixtureFileName);

            Assert.IsTrue(
                File.Exists(fixturePath),
                $"Expected checked-in Revit 2023 family test fixture at '{fixturePath}'.");

            return OpenIsolatedModelCopy(fixturePath);
        }

        private static Family FindEditableFamilyWithSymbol(Document doc)
        {
            Family? family = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f.IsEditable && !f.IsInPlace && f.GetFamilySymbolIds().Count > 0);

            Assert.IsNotNull(family, "Precondition: fixture must contain an editable non-in-place family with at least one symbol.");
            return family!;
        }

        [Test]
        public void FamilyLoadOptions_Presets_AreCachedSingletonsWithExpectedDefaults()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(doc);

            IFamilyLoadOptions overwrite = FamilyLoadOptions.OverwriteParameters;
            IFamilyLoadOptions preserve = FamilyLoadOptions.PreserveParameters;

            Assert.AreSame(overwrite, FamilyLoadOptions.OverwriteParameters);
            Assert.AreSame(preserve, FamilyLoadOptions.PreserveParameters);
            Assert.AreNotSame(overwrite, preserve);

            Assert.IsTrue(overwrite.OnFamilyFound(familyInUse: false, out bool overwriteWhenUnused));
            Assert.IsTrue(overwriteWhenUnused);
            Assert.IsTrue(overwrite.OnFamilyFound(familyInUse: true, out bool overwriteWhenInUse));
            Assert.IsTrue(overwriteWhenInUse);

            Assert.IsTrue(overwrite.OnSharedFamilyFound(family, familyInUse: false, out FamilySource overwriteSourceUnused, out bool overwriteSharedUnused));
            Assert.AreEqual(FamilySource.Family, overwriteSourceUnused);
            Assert.IsTrue(overwriteSharedUnused);
            Assert.IsTrue(overwrite.OnSharedFamilyFound(family, familyInUse: true, out FamilySource overwriteSourceInUse, out bool overwriteSharedInUse));
            Assert.AreEqual(FamilySource.Family, overwriteSourceInUse);
            Assert.IsTrue(overwriteSharedInUse);

            Assert.IsTrue(preserve.OnFamilyFound(familyInUse: false, out bool preserveWhenUnused));
            Assert.IsFalse(preserveWhenUnused);
            Assert.IsTrue(preserve.OnFamilyFound(familyInUse: true, out bool preserveWhenInUse));
            Assert.IsFalse(preserveWhenInUse);

            Assert.IsTrue(preserve.OnSharedFamilyFound(family, familyInUse: false, out FamilySource preserveSourceUnused, out bool preserveSharedUnused));
            Assert.AreEqual(FamilySource.Family, preserveSourceUnused);
            Assert.IsFalse(preserveSharedUnused);
            Assert.IsTrue(preserve.OnSharedFamilyFound(family, familyInUse: true, out FamilySource preserveSourceInUse, out bool preserveSharedInUse));
            Assert.AreEqual(FamilySource.Family, preserveSourceInUse);
            Assert.IsFalse(preserveSharedInUse);
        }

        [Test]
        public void FamilyLoadOptions_Create_RespectsCustomSharedSourceAndAllowOverwriteWhenInUse()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(doc);

            IFamilyLoadOptions cancelInUse = FamilyLoadOptions.Create(
                overwriteParameterValues: false,
                sharedFamilySource: FamilySource.Project,
                allowOverwriteWhenInUse: false);

            Assert.IsTrue(cancelInUse.OnFamilyFound(familyInUse: false, out bool overwriteUnused));
            Assert.IsFalse(overwriteUnused);
            Assert.IsFalse(cancelInUse.OnFamilyFound(familyInUse: true, out bool overwriteInUse));
            Assert.IsFalse(overwriteInUse);

            Assert.IsTrue(cancelInUse.OnSharedFamilyFound(family, familyInUse: false, out FamilySource sourceUnused, out bool sharedOverwriteUnused));
            Assert.AreEqual(FamilySource.Project, sourceUnused);
            Assert.IsFalse(sharedOverwriteUnused);
            Assert.IsFalse(cancelInUse.OnSharedFamilyFound(family, familyInUse: true, out FamilySource sourceInUse, out bool sharedOverwriteInUse));
            Assert.AreEqual(FamilySource.Project, sourceInUse);
            Assert.IsFalse(sharedOverwriteInUse);

            IFamilyLoadOptions allowInUseProject = FamilyLoadOptions.Create(
                overwriteParameterValues: true,
                sharedFamilySource: FamilySource.Project,
                allowOverwriteWhenInUse: true);

            Assert.IsTrue(allowInUseProject.OnFamilyFound(familyInUse: true, out bool allowOverwriteInUse));
            Assert.IsTrue(allowOverwriteInUse);
            Assert.IsTrue(allowInUseProject.OnSharedFamilyFound(family, familyInUse: true, out FamilySource allowSourceInUse, out bool allowSharedOverwriteInUse));
            Assert.AreEqual(FamilySource.Project, allowSourceInUse);
            Assert.IsTrue(allowSharedOverwriteInUse);
        }

        [Test]
        public void FamilyLoadOptions_PreserveAndOverwritePresets_BehaveCorrectlyInLiveLoadFamily()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(doc);
            ElementId symbolId = family.GetFamilySymbolIds().First();
            FamilySymbol symbol = (FamilySymbol)doc.GetElement(symbolId);
            string symbolName = symbol.Name;

            doc.ExecuteTransaction("Set Project Description", FailurePipelines.ObserveOnly(), () =>
            {
                Parameter? desc = symbol.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                Assert.IsNotNull(desc, "Precondition: family symbol must expose ALL_MODEL_DESCRIPTION.");
                Assert.IsFalse(desc!.IsReadOnly, "Precondition: ALL_MODEL_DESCRIPTION must be writable.");
                desc.Set("FromProject");
            });

            Document familyDoc = TrackDocument(doc.EditFamily(family));
            try
            {
                familyDoc.ExecuteTransaction("Set Family Description For Preserve", FailurePipelines.ObserveOnly(), () =>
                {
                    FamilyManager fm = familyDoc.FamilyManager;
                    FamilyType? matchType = fm.Types.Cast<FamilyType>().FirstOrDefault(t => t.Name == symbolName)
                        ?? fm.CurrentType;
                    Assert.IsNotNull(matchType, "Precondition: family document must contain a matching FamilyType.");
                    fm.CurrentType = matchType;

                    FamilyParameter? descParam = fm.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                    Assert.IsNotNull(descParam, "Precondition: family document must expose ALL_MODEL_DESCRIPTION.");
                    fm.Set(descParam!, "FromFamilyPreserve");
                });

                Family? preservedReload = familyDoc.LoadFamily(doc, FamilyLoadOptions.PreserveParameters);
                Assert.IsNotNull(preservedReload);
                FamilySymbol symbolAfterPreserve = (FamilySymbol)doc.GetElement(symbolId);
                Assert.AreEqual(
                    "FromProject",
                    symbolAfterPreserve.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)!.AsString(),
                    "PreserveParameters must retain existing project parameter values.");

                // Mutate the family document again so Revit treats the second LoadFamily call as a dirty revision
                // and invokes IFamilyLoadOptions.OnFamilyFound rather than short-circuiting an unchanged reload.
                familyDoc.ExecuteTransaction("Set Family Description For Overwrite", FailurePipelines.ObserveOnly(), () =>
                {
                    FamilyManager fm = familyDoc.FamilyManager;
                    FamilyParameter? descParam = fm.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                    Assert.IsNotNull(descParam, "Precondition: family document must expose ALL_MODEL_DESCRIPTION.");
                    fm.Set(descParam!, "FromFamilyOverwrite");
                });

                Family? overwrittenReload = familyDoc.LoadFamily(doc, FamilyLoadOptions.OverwriteParameters);
                Assert.IsNotNull(overwrittenReload);
                FamilySymbol symbolAfterOverwrite = (FamilySymbol)doc.GetElement(symbolId);
                Assert.AreEqual(
                    "FromFamilyOverwrite",
                    symbolAfterOverwrite.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)!.AsString(),
                    "OverwriteParameters must replace existing project parameter values with family values.");
            }
            finally
            {
                familyDoc.CloseAndDispose();
            }
        }

        [Test]
        public void CloseAndDispose_NullValidAndAlreadyClosedDocuments_DoesNotThrowOrLeak()
        {
            Document? nullDoc = null;
            Assert.DoesNotThrow(() => nullDoc.CloseAndDispose());

            Document doc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(doc);
            int docsBefore = App.Documents.Size;

            Document familyDoc = TrackDocument(doc.EditFamily(family));
            Assert.IsTrue(familyDoc.IsValidObject);
            Assert.AreEqual(docsBefore + 1, App.Documents.Size);

            Assert.DoesNotThrow(() => familyDoc.CloseAndDispose());
            Assert.IsFalse(familyDoc.IsValidObject);
            Assert.AreEqual(docsBefore, App.Documents.Size);

            // Calling CloseAndDispose again on an already-closed/disposed document must be safe.
            Assert.DoesNotThrow(() => familyDoc.CloseAndDispose());
            Assert.AreEqual(docsBefore, App.Documents.Size);

            // Calling CloseAndDispose on a document closed directly by the caller must also be safe.
            Document secondFamilyDoc = TrackDocument(doc.EditFamily(family));
            Assert.IsTrue(secondFamilyDoc.Close(false));
            Assert.DoesNotThrow(() => secondFamilyDoc.CloseAndDispose());
            Assert.AreEqual(docsBefore, App.Documents.Size);
        }

        [Test]
        public void EnsureActivated_GuardsAndDefaultRegenerate_FollowsContract()
        {
            Document doc = OpenIsolatedTestTemplateCopy();

            // Null symbol throws ArgumentNullException
            FamilySymbol nullSymbol = null!;
            Assert.Throws<ArgumentNullException>(() => nullSymbol.EnsureActivated());

            // Non-modifiable document throws InvalidOperationException
            FamilySymbol existingSymbol = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .First();
            Assert.IsFalse(doc.IsModifiable);
            Assert.Throws<InvalidOperationException>(() => existingSymbol.EnsureActivated());

            // Invalid (deleted) symbol throws InvalidOperationException
            FamilySymbol duplicatedToDelete = null!;
            doc.ExecuteTransaction("Create and delete symbol", FailurePipelines.ObserveOnly(), () =>
            {
                duplicatedToDelete = (FamilySymbol)existingSymbol.Duplicate("ToDelete_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                doc.Delete(duplicatedToDelete.Id);
            });
            Assert.IsFalse(duplicatedToDelete.IsValidObject);
            Assert.Throws<InvalidOperationException>(() => duplicatedToDelete.EnsureActivated());

            // Inactive symbol activates with default regenerate=true and returns true; subsequent call returns false
            FamilySymbol inactiveSymbol = AcquireInactiveSymbol(doc);
            Assert.IsFalse(inactiveSymbol.IsActive, "Test setup requires an inactive FamilySymbol.");

            doc.ExecuteTransaction("Activate symbol via EnsureActivated", FailurePipelines.ObserveOnly(), () =>
            {
                bool activated = inactiveSymbol.EnsureActivated();
                Assert.IsTrue(activated, "EnsureActivated must return true when activating an inactive symbol.");
                Assert.IsTrue(inactiveSymbol.IsActive, "FamilySymbol.IsActive must be true after EnsureActivated.");

                bool secondCall = inactiveSymbol.EnsureActivated();
                Assert.IsFalse(secondCall, "EnsureActivated must return false when symbol is already active.");
            });
        }

        [Test]
        public void EnsureActivated_RegenerateFalse_ActivatesSymbolAndReturnsTrue()
        {
            Document doc = OpenIsolatedTestTemplateCopy();
            FamilySymbol inactiveSymbol = AcquireInactiveSymbol(doc);
            Assert.IsFalse(inactiveSymbol.IsActive, "Test setup requires an inactive FamilySymbol.");

            doc.ExecuteTransaction("Activate symbol with regenerate=false", FailurePipelines.ObserveOnly(), () =>
            {
                bool activated = inactiveSymbol.EnsureActivated(regenerate: false);
                Assert.IsTrue(activated, "EnsureActivated(regenerate: false) must return true when activating an inactive symbol.");
                Assert.IsTrue(inactiveSymbol.IsActive, "FamilySymbol.IsActive must be true after EnsureActivated(regenerate: false).");

                bool secondCall = inactiveSymbol.EnsureActivated(regenerate: false);
                Assert.IsFalse(secondCall, "EnsureActivated(regenerate: false) must return false when symbol is already active.");
            });
        }

        private FamilySymbol AcquireInactiveSymbol(Document doc)
        {
            FamilySymbol? inactiveInTemplate = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .FirstOrDefault(s => s != null && s.IsValidObject && !s.IsActive);
            if (inactiveInTemplate != null)
            {
                return inactiveInTemplate;
            }

            FamilySymbol seedSymbol = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .First(s => s.Family != null && s.Family.IsEditable && !s.Family.IsInPlace);

            FamilySymbol? duplicated = null;
            doc.ExecuteTransaction("Duplicate symbol for inactive check", FailurePipelines.ObserveOnly(), () =>
            {
                duplicated = (FamilySymbol)seedSymbol.Duplicate("InactiveCheck_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            });

            if (duplicated != null && !duplicated.IsActive)
            {
                return duplicated;
            }

            // Fallback: save a copy of an editable family under a new name and load it fresh.
            string tempRfaPath = GetTempFilePath($"FreshFamily_{Guid.NewGuid():N}.rfa");
            Document? famDoc = doc.EditFamily(seedSymbol.Family);
            Assert.IsNotNull(famDoc);
            try
            {
                famDoc!.SaveAs(tempRfaPath);
            }
            finally
            {
                famDoc.CloseAndDispose();
            }

            Family? loadedFamily = null;
            doc.ExecuteTransaction("Load fresh family for inactive symbol", FailurePipelines.ObserveOnly(), () =>
            {
                Assert.IsTrue(doc.LoadFamily(tempRfaPath, out loadedFamily));
            });

            Assert.IsNotNull(loadedFamily);
            ElementId symbolId = loadedFamily!.GetFamilySymbolIds().First();
            FamilySymbol freshSymbol = symbolId.ToElement<FamilySymbol>(doc);
            Assert.IsFalse(freshSymbol.IsActive, "Newly loaded family symbol must start inactive.");
            return freshSymbol;
        }
    }
}
