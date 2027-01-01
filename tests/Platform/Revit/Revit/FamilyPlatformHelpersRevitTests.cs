using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.ExtensibleStorage;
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

        #region CheckoutFamilyWorksets Tests

        private static Family[] GetEditableFamilies(Document doc)
        {
            Family[] families = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f.IsEditable && !f.IsInPlace && f.WorksetId != null && f.WorksetId != WorksetId.InvalidWorksetId)
                .ToArray();

            Assert.IsNotEmpty(families, "Precondition: document must contain at least one editable family with a valid WorksetId.");
            return families;
        }

        private (string CentralPath, ModelPath CentralModelPath) CreateRelinquishedCentralModel(string subDirName)
        {
            string centralDir = Path.Combine(CurrentTestTempDirectory, subDirName);
            Directory.CreateDirectory(centralDir);
            string centralPath = Path.Combine(centralDir, "CentralWorkshared.rvt");

            Document seedDoc = TrackDocument(OpenIsolatedFamilyFixtureCopy());
            Assert.IsTrue(seedDoc.CanEnableWorksharing(), "Precondition: fixture must support enabling worksharing.");
            seedDoc.EnableWorksharing("Shared Levels and Grids", "Workset1");

            var saveCentralOpts = new SaveAsOptions { OverwriteExistingFile = true };
            saveCentralOpts.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true });
            seedDoc.SaveAs(centralPath, saveCentralOpts);

            using (var relinquishOpts = new RelinquishOptions(true))
            using (var transactOpts = new TransactWithCentralOptions())
            {
                WorksharingUtils.RelinquishOwnership(seedDoc, relinquishOpts, transactOpts);
            }

            seedDoc.CloseAndDispose();
            return (centralPath, ModelPathUtils.ConvertUserVisiblePathToModelPath(centralPath));
        }

        [Test]
        public void CheckoutFamilyWorksets_UsageGuards_ThrowExpectedExceptionsInStrictAndTry()
        {
            int docsBefore = App.Documents.Size;

            // 1. Null doc / null families
            Document doc = OpenIsolatedFamilyFixtureCopy();
            Assert.Throws<ArgumentNullException>(() => ((Document)null!).CheckoutFamilyWorksets(Array.Empty<Family>()));
            Assert.Throws<ArgumentNullException>(() => ((Document)null!).TryCheckoutFamilyWorksets(Array.Empty<Family>(), out _));
            Assert.Throws<ArgumentNullException>(() => doc.CheckoutFamilyWorksets(null!));
            Assert.Throws<ArgumentNullException>(() => doc.TryCheckoutFamilyWorksets(null!, out _));

            // 2. Open Transaction (IsModifiable == true)
            doc.ExecuteTransaction("Open Tx Guard Check", FailurePipelines.ObserveOnly(), () =>
            {
                Assert.IsTrue(doc.IsModifiable);
                Assert.Throws<InvalidOperationException>(() => doc.CheckoutFamilyWorksets(Array.Empty<Family>()));
                Assert.Throws<InvalidOperationException>(() => doc.TryCheckoutFamilyWorksets(Array.Empty<Family>(), out _));
            });

            // 3. Linked document (IsLinked == true)
            string linkPath = Path.Combine(CurrentTestTempDirectory, "LinkedGuardTarget.rvt");
            Document linkSeed = TrackDocument(OpenIsolatedTestTemplateCopy(targetFileName: "LinkedGuardSeed.rvt"));
            linkSeed.SaveAs(linkPath, new SaveAsOptions { OverwriteExistingFile = true });
            linkSeed.CloseAndDispose();

            ElementId linkInstanceId = ElementId.InvalidElementId;
            doc.ExecuteTransaction("Link Document For Guard Check", FailurePipelines.ObserveOnly(), () =>
            {
                ModelPath mp = ModelPathUtils.ConvertUserVisiblePathToModelPath(linkPath);
                LinkLoadResult loadResult = RevitLinkType.Create(doc, mp, new RevitLinkOptions(false));
                RevitLinkInstance instance = RevitLinkInstance.Create(doc, loadResult.ElementId);
                linkInstanceId = instance.Id;
            });

            var linkInstance = (RevitLinkInstance)doc.GetElement(linkInstanceId);
            Document? linkedDoc = linkInstance.GetLinkDocument();
            Assert.IsNotNull(linkedDoc, "Precondition: link document must be loaded.");
            Assert.IsTrue(linkedDoc!.IsLinked);
            Assert.Throws<ArgumentException>(() => linkedDoc.CheckoutFamilyWorksets(Array.Empty<Family>()));
            Assert.Throws<ArgumentException>(() => linkedDoc.TryCheckoutFamilyWorksets(Array.Empty<Family>(), out _));

            // 4. Read-only document (IsReadOnly == true && IsModifiable == false inside DocumentChanged)
            bool observedReadOnlyCallback = false;
            bool callbackDocIsReadOnly = false;
            bool callbackDocIsModifiable = true;
            Exception? strictReadOnlyException = null;
            Exception? tryReadOnlyException = null;

            EventHandler<DocumentChangedEventArgs> onDocChanged = (_, args) =>
            {
                Document changedDoc = args.GetDocument();
                if (!Equals(changedDoc, doc) || observedReadOnlyCallback)
                {
                    return;
                }

                observedReadOnlyCallback = true;
                callbackDocIsReadOnly = changedDoc.IsReadOnly;
                callbackDocIsModifiable = changedDoc.IsModifiable;
                try
                {
                    changedDoc.CheckoutFamilyWorksets(Array.Empty<Family>());
                }
                catch (Exception ex)
                {
                    strictReadOnlyException = ex;
                }

                try
                {
                    changedDoc.TryCheckoutFamilyWorksets(Array.Empty<Family>(), out string? _errorMessage);
                }
                catch (Exception ex)
                {
                    tryReadOnlyException = ex;
                }
            };

            App.DocumentChanged += onDocChanged;
            try
            {
                doc.ExecuteTransaction("Trigger ReadOnly DocumentChanged Guard Check", FailurePipelines.ObserveOnly(), () =>
                {
                    DataStorage.Create(doc);
                });
            }
            finally
            {
                App.DocumentChanged -= onDocChanged;
            }

            Assert.IsTrue(observedReadOnlyCallback, "Precondition: DocumentChanged must fire for the committed transaction.");
            Assert.IsTrue(callbackDocIsReadOnly, "Precondition: Document must report IsReadOnly == true inside DocumentChanged.");
            Assert.IsFalse(callbackDocIsModifiable, "Precondition: Document must report IsModifiable == false inside DocumentChanged.");
            Assert.IsInstanceOf<InvalidOperationException>(strictReadOnlyException);
            Assert.IsInstanceOf<InvalidOperationException>(tryReadOnlyException);

            // 5. Invalid / disposed document (!IsValidObject)
            Document closedDoc = TrackDocument(OpenIsolatedTestTemplateCopy(targetFileName: "ClosedGuardSeed.rvt"));
            closedDoc.CloseAndDispose();
            Assert.IsFalse(closedDoc.IsValidObject);
            Assert.Throws<InvalidOperationException>(() => closedDoc.CheckoutFamilyWorksets(Array.Empty<Family>()));
            Assert.Throws<InvalidOperationException>(() => closedDoc.TryCheckoutFamilyWorksets(Array.Empty<Family>(), out _));

            // Clean up host document opened in this test (fixture TearDown also verifies overall parity).
            doc.CloseAndDispose();
            Assert.AreEqual(docsBefore, App.Documents.Size, "Guard matrix test must leave App.Documents.Size unchanged.");
        }

        [Test]
        public void CheckoutFamilyWorksets_NonWorksharedAndUnsavedEnableWorksharing_ShortCircuitCleanly()
        {
            int docsBefore = App.Documents.Size;

            Document doc = TrackDocument(OpenIsolatedFamilyFixtureCopy());
            Family[] families = GetEditableFamilies(doc);

            // Non-workshared short-circuit
            Assert.IsFalse(doc.IsWorkshared);
            Assert.DoesNotThrow(() => doc.CheckoutFamilyWorksets(families));
            Assert.IsTrue(doc.TryCheckoutFamilyWorksets(families, out string? nonWsError));
            Assert.IsNull(nonWsError);

            // Unsaved EnableWorksharing (central model path is Empty) short-circuit
            Assert.IsTrue(doc.CanEnableWorksharing());
            doc.EnableWorksharing("Shared Levels and Grids", "Workset1");
            Assert.IsTrue(doc.IsWorkshared);
            ModelPath? centralPath = doc.GetWorksharingCentralModelPath();
            Assert.IsTrue(centralPath == null || centralPath.Empty, "Unsaved EnableWorksharing must report empty central path.");

            Assert.DoesNotThrow(() => doc.CheckoutFamilyWorksets(families));
            Assert.IsTrue(doc.TryCheckoutFamilyWorksets(families, out string? unsavedWsError));
            Assert.IsNull(unsavedWsError);

            doc.CloseAndDispose();
            Assert.AreEqual(docsBefore, App.Documents.Size);
        }

        [Test]
        public void CheckoutFamilyWorksets_SavedCentralLocalAndDetached_EnforcesOwnershipAndGroupGuards()
        {
            int docsBefore = App.Documents.Size;

            // 1. Saved central model
            var (centralPath, centralModelPath) = CreateRelinquishedCentralModel("CentralForCheckout");
            Document centralDoc = TrackDocument(App.OpenDocumentFile(centralPath));
            Assert.IsTrue(centralDoc.IsWorkshared);
            ModelPath? savedCentralMp = centralDoc.GetWorksharingCentralModelPath();
            Assert.IsNotNull(savedCentralMp);
            Assert.IsFalse(savedCentralMp!.Empty, "Saved central model must report non-empty central path.");

            Family[] centralFamilies = GetEditableFamilies(centralDoc);
            Assert.DoesNotThrow(() => centralDoc.CheckoutFamilyWorksets(centralFamilies));
            Assert.IsTrue(centralDoc.TryCheckoutFamilyWorksets(centralFamilies, out string? centralError));
            Assert.IsNull(centralError);

            using (var relinquishOpts = new RelinquishOptions(true))
            using (var transactOpts = new TransactWithCentralOptions())
            {
                WorksharingUtils.RelinquishOwnership(centralDoc, relinquishOpts, transactOpts);
            }
            centralDoc.CloseAndDispose();

            // 2. Local copy: unowned -> guards -> checkout -> owned -> re-call -> TimeSpan.Zero smoke
            string localDir = Path.Combine(CurrentTestTempDirectory, "LocalForCheckout");
            Directory.CreateDirectory(localDir);
            string localPath = Path.Combine(localDir, "LocalCopy.rvt");
            WorksharingUtils.CreateNewLocal(
                centralModelPath,
                ModelPathUtils.ConvertUserVisiblePathToModelPath(localPath));

            Document localDoc = TrackDocument(App.OpenDocumentFile(localPath));
            Assert.IsTrue(localDoc.IsWorkshared);
            Assert.IsFalse(localDoc.IsDetached);

            Family[] localFamilies = GetEditableFamilies(localDoc);
            WorksetTable worksetTable = localDoc.GetWorksetTable();
            WorksetId targetWorksetId = localFamilies[0].WorksetId;
            Workset? initialWorkset = worksetTable.GetWorkset(targetWorksetId);
            Assert.IsNotNull(initialWorkset);
            Assert.IsFalse(initialWorkset!.IsEditable, "Precondition: family workset must start unowned in fresh local copy.");

            // 2a. Synthetic ExecuteCommittedBatchGroup on UNOWNED worksets throws InvalidOperationException in both strict and Try*
            localDoc.ExecuteCommittedBatchGroup("Synthetic Group Unowned", () =>
            {
                Assert.IsTrue(localDoc.HasOpenTransactionGroup());
                Assert.Throws<InvalidOperationException>(() => localDoc.CheckoutFamilyWorksets(localFamilies));
                Assert.Throws<InvalidOperationException>(() => localDoc.TryCheckoutFamilyWorksets(localFamilies, out _));
                return false;
            });

            // 2b. External raw TransactionGroup on UNOWNED worksets throws InternalException loudly without being swallowed by Try*
            using (var rawGroup = new TransactionGroup(localDoc, "External Raw Group Unowned"))
            {
                rawGroup.Start();
                try
                {
                    Assert.IsFalse(localDoc.IsModifiable, "Precondition: IsModifiable remains false inside an external TransactionGroup.");
                    Assert.IsFalse(localDoc.HasOpenTransactionGroup(), "Precondition: external raw TransactionGroup is not tracked.");
                    Assert.Throws<Autodesk.Revit.Exceptions.InternalException>(() =>
                        localDoc.CheckoutFamilyWorksets(localFamilies));
                    Assert.Throws<Autodesk.Revit.Exceptions.InternalException>(() =>
                        localDoc.TryCheckoutFamilyWorksets(localFamilies, out _));
                }
                finally
                {
                    if (rawGroup.GetStatus() == TransactionStatus.Started)
                    {
                        rawGroup.RollBack();
                    }
                }
            }

            // 2c. Successful checkout transitions unowned -> owned (using TimeSpan.Zero lock callback smoke on uncontended central)
            Assert.DoesNotThrow(() => localDoc.CheckoutFamilyWorksets(localFamilies, lockTimeout: TimeSpan.Zero));
            Workset? ownedWorkset = worksetTable.GetWorkset(targetWorksetId);
            Assert.IsNotNull(ownedWorkset);
            Assert.IsTrue(ownedWorkset!.IsEditable, "CheckoutFamilyWorksets must acquire ownership of the family workset.");

            // 2d. Re-call while already owned succeeds cleanly as no-op
            Assert.IsTrue(localDoc.TryCheckoutFamilyWorksets(localFamilies, out string? ownedRetryError, lockTimeout: TimeSpan.Zero));
            Assert.IsNull(ownedRetryError);

            // 2e. Synthetic ExecuteCommittedBatchGroup on OWNED worksets STILL throws InvalidOperationException in both strict and Try*
            localDoc.ExecuteCommittedBatchGroup("Synthetic Group Owned", () =>
            {
                Assert.IsTrue(localDoc.HasOpenTransactionGroup());
                Assert.Throws<InvalidOperationException>(() => localDoc.CheckoutFamilyWorksets(localFamilies));
                Assert.Throws<InvalidOperationException>(() => localDoc.TryCheckoutFamilyWorksets(localFamilies, out _));
                return false;
            });

            localDoc.CloseAndDispose();

            // 3. Detached workshared (DetachAndPreserveWorksets) short-circuits cleanly
            var detachOpts = new OpenOptions
            {
                DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets
            };
            Document detachedDoc = TrackDocument(App.OpenDocumentFile(centralModelPath, detachOpts));
            Assert.IsTrue(detachedDoc.IsWorkshared);
            Assert.IsTrue(detachedDoc.IsDetached);
            ModelPath? detachedCentralMp = detachedDoc.GetWorksharingCentralModelPath();
            Assert.IsTrue(detachedCentralMp == null || detachedCentralMp.Empty,
                "Detached workshared copy must report an empty central model path.");

            Family[] detachedFamilies = GetEditableFamilies(detachedDoc);
            Assert.DoesNotThrow(() => detachedDoc.CheckoutFamilyWorksets(detachedFamilies));
            Assert.IsTrue(detachedDoc.TryCheckoutFamilyWorksets(detachedFamilies, out string? detachedError));
            Assert.IsNull(detachedError);

            detachedDoc.CloseAndDispose();
            Assert.AreEqual(docsBefore, App.Documents.Size, "Workshared checkout test must leave App.Documents.Size unchanged.");
        }

        [Test]
        public void CheckoutFamilyWorksets_CrossDocumentFamilyDoc_IsIsolatedFromParentOpenTransactionGroup()
        {
            int docsBefore = App.Documents.Size;

            Document parentDoc = TrackDocument(OpenIsolatedFamilyFixtureCopy());
            Family family = FindEditableFamilyWithSymbol(parentDoc);

            parentDoc.ExecuteCommittedBatchGroup("Parent Open Group", () =>
            {
                Assert.IsTrue(parentDoc.HasOpenTransactionGroup());
                Assert.Throws<InvalidOperationException>(() => parentDoc.CheckoutFamilyWorksets(new[] { family }));

                Document familyDoc = TrackDocument(parentDoc.EditFamily(family));
                try
                {
                    Assert.IsFalse(familyDoc.HasOpenTransactionGroup(),
                        "familyDoc must not inherit parentDoc's open TransactionGroup state.");
                    Assert.DoesNotThrow(() => familyDoc.CheckoutFamilyWorksets(Array.Empty<Family>()));
                    Assert.IsTrue(familyDoc.TryCheckoutFamilyWorksets(Array.Empty<Family>(), out string? famErr));
                    Assert.IsNull(famErr);
                }
                finally
                {
                    familyDoc.CloseAndDispose();
                }

                return false;
            });

            parentDoc.CloseAndDispose();
            Assert.AreEqual(docsBefore, App.Documents.Size, "Cross-doc isolation test must leave App.Documents.Size unchanged.");
        }

        #endregion
    }
}
