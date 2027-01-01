using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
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

        #region MarkChanged Tests

        [Test]
        public void MarkChanged_NullDocument_ThrowsArgumentNullException()
        {
            Document? nullDoc = null;
            Assert.Throws<ArgumentNullException>(() => nullDoc!.MarkChanged());
        }

        [Test]
        public void MarkChanged_InvalidClosedDocument_ThrowsInvalidOperationException()
        {
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(doc);

            Document familyDoc = TrackDocument(doc.EditFamily(family));
            familyDoc.CloseAndDispose();
            Assert.IsFalse(familyDoc.IsValidObject, "Precondition: family document must be closed/invalid.");

            Assert.Throws<InvalidOperationException>(() => familyDoc.MarkChanged());
        }

        [Test]
        public void MarkChanged_NonFamilyProjectDocument_ThrowsInvalidOperationException()
        {
            Document projectDoc = OpenIsolatedFamilyFixtureCopy();
            Assert.IsFalse(projectDoc.IsFamilyDocument, "Precondition: host document must be a project document.");

            Assert.Throws<InvalidOperationException>(() => projectDoc.MarkChanged());
        }

        [Test]
        public void MarkChanged_ReadOnlyFamilyDocument_ThrowsInvalidOperationException()
        {
            Document projectDoc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(projectDoc);

            Document familyDoc = TrackDocument(projectDoc.EditFamily(family));
            try
            {
                bool handlerInvoked = false;
                bool sawReadOnly = false;
                bool sawModifiable = true;
                Exception? caught = null;

                EventHandler<DocumentChangedEventArgs> handler = (_, args) =>
                {
                    Document? changedDoc = args.GetDocument();
                    if (changedDoc == null || !changedDoc.IsValidObject || !changedDoc.Equals(familyDoc))
                    {
                        return;
                    }

                    if (handlerInvoked)
                    {
                        return;
                    }

                    handlerInvoked = true;
                    sawReadOnly = changedDoc.IsReadOnly;
                    sawModifiable = changedDoc.IsModifiable;
                    try
                    {
                        changedDoc.MarkChanged();
                    }
                    catch (Exception ex)
                    {
                        caught = ex;
                    }
                };

                App.DocumentChanged += handler;
                try
                {
                    familyDoc.ExecuteTransaction("Trigger DocumentChanged ReadOnly State", FailurePipelines.ObserveOnly(), () =>
                    {
                        familyDoc.FamilyManager.NewType("ReadOnlyGuardProbeType");
                    });
                }
                finally
                {
                    App.DocumentChanged -= handler;
                }

                Assert.IsTrue(handlerInvoked, "Precondition: DocumentChanged handler must fire for the family document.");
                Assert.IsTrue(sawReadOnly, "Precondition: Document.IsReadOnly must be true during DocumentChanged.");
                Assert.IsFalse(sawModifiable, "Precondition: Document.IsModifiable must be false during DocumentChanged.");
                Assert.IsInstanceOf<InvalidOperationException>(
                    caught,
                    $"Expected InvalidOperationException when IsReadOnly is true, got: {caught}");
            }
            finally
            {
                familyDoc.CloseAndDispose();
            }
        }

        [Test]
        public void MarkChanged_ActivelyModifiableFamilyDocument_ThrowsInvalidOperationException()
        {
            Document projectDoc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(projectDoc);

            Document familyDoc = TrackDocument(projectDoc.EditFamily(family));
            try
            {
                familyDoc.ExecuteTransaction("Open Transaction Guard Check", FailurePipelines.ObserveOnly(), () =>
                {
                    Assert.IsTrue(familyDoc.IsModifiable, "Precondition: family document must be modifiable inside an open transaction.");
                    Assert.Throws<InvalidOperationException>(() => familyDoc.MarkChanged());
                });
            }
            finally
            {
                familyDoc.CloseAndDispose();
            }
        }

        [Test]
        public void MarkChanged_ValidEditableFamilyDocument_MarksModifiedWithZeroLeftoverTempNotes()
        {
            Document projectDoc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(projectDoc);
            string tempRfaPath = GetTempFilePath("CleanFamilyToMark.rfa");

            Document seedDoc = TrackDocument(projectDoc.EditFamily(family));
            try
            {
                seedDoc.SaveAs(tempRfaPath, new SaveAsOptions { OverwriteExistingFile = true });
            }
            finally
            {
                seedDoc.CloseAndDispose();
            }

            Document familyDoc = TrackDocument(App.OpenDocumentFile(tempRfaPath));
            try
            {
                Assert.IsTrue(familyDoc.IsFamilyDocument, "Precondition: opened document must be a family document.");
                Assert.IsFalse(familyDoc.IsModified, "Precondition: freshly opened saved family document must start unmodified.");

                int notesBefore = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(TextNote))
                    .Cast<TextNote>()
                    .Count(n => string.Equals(n.Text?.Trim(), "test", StringComparison.Ordinal));

                bool marked = familyDoc.MarkChanged();

                int notesAfter = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(TextNote))
                    .Cast<TextNote>()
                    .Count(n => string.Equals(n.Text?.Trim(), "test", StringComparison.Ordinal));

                Assert.IsTrue(marked, "MarkChanged should succeed and return true on a valid editable family document.");
                Assert.IsTrue(familyDoc.IsModified, "Family document must be marked as modified after MarkChanged succeeds.");
                Assert.AreEqual(notesBefore, notesAfter, "MarkChanged must not leave any temporary 'test' TextNote behind.");
            }
            finally
            {
                familyDoc.CloseAndDispose();
            }
        }

        [Test]
        public void MarkChanged_WhenNoValidViewOrTextNoteTypeOrCreateFails_ReturnsFalseWithoutModifying()
        {
            Document projectDoc = OpenIsolatedFamilyFixtureCopy();
            Family family = FindEditableFamilyWithSymbol(projectDoc);
            string tempRfaPath = GetTempFilePath("MarkChangedNegativePaths.rfa");

            Document seedDoc = TrackDocument(projectDoc.EditFamily(family));
            try
            {
                seedDoc.SaveAs(tempRfaPath, new SaveAsOptions { OverwriteExistingFile = true });
            }
            finally
            {
                seedDoc.CloseAndDispose();
            }

            Document familyDoc = TrackDocument(App.OpenDocumentFile(tempRfaPath));
            try
            {
                Assert.IsFalse(familyDoc.IsModified, "Precondition: reopened family document must start unmodified.");

                ElementId? validViewId = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(ViewPlan))
                    .Cast<View>()
                    .Where(v => !v.IsTemplate)
                    .Select(v => v.Id)
                    .FirstOrDefault();
                ElementId validTextTypeId = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(TextNoteType))
                    .ToElementIds()
                    .First();

                Assert.IsNotNull(validViewId, "Precondition: family document must contain a non-template ViewPlan.");

                int notesBefore = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(TextNote))
                    .GetElementCount();

                // Revit forbids deleting the last TextNoteType or built-in family views, so exercise the
                // negative branches directly via the internal helper seam on a clean family document.
                Assert.IsFalse(FamilyDocumentExtensions.MarkChangedWithElements(familyDoc, null, validTextTypeId));
                Assert.IsFalse(FamilyDocumentExtensions.MarkChangedWithElements(familyDoc, ElementId.InvalidElementId, validTextTypeId));
                Assert.IsFalse(FamilyDocumentExtensions.MarkChangedWithElements(familyDoc, validViewId, ElementId.InvalidElementId));

                // Also verify rollback-safe false return when TextNote.Create fails inside the transaction group.
                View3D? view3D = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(View3D))
                    .Cast<View3D>()
                    .FirstOrDefault(v => !v.IsTemplate);
                if (view3D != null)
                {
                    Assert.IsFalse(FamilyDocumentExtensions.MarkChangedWithElements(familyDoc, view3D.Id, validTextTypeId));
                }

                int notesAfter = new FilteredElementCollector(familyDoc)
                    .OfClass(typeof(TextNote))
                    .GetElementCount();

                Assert.IsFalse(familyDoc.IsModified, "Family document must remain unmodified when MarkChanged returns false.");
                Assert.AreEqual(notesBefore, notesAfter, "No TextNote should be created or left behind when MarkChanged returns false.");
            }
            finally
            {
                familyDoc.CloseAndDispose();
            }
        }

        #endregion
    }
}
