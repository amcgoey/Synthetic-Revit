using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [RevitIsolatedDocTest]
    public class FamilyPlatformHelpersRevitTests : RevitIsolatedDocumentFixture
    {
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
                if (famDoc != null && famDoc.IsValidObject)
                {
                    famDoc.Close(false);
                }

                famDoc?.Dispose();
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
