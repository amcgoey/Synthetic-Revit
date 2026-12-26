using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [RevitAdapterTest]
    public class ElementIdAndWorksetIdExtensionsRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ToLong_ValidInvalidAndNull_FollowsContract()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                long levelIdValue = level.Id.ToLong();
                Assert.Greater(levelIdValue, 0L);
                Assert.AreEqual(level.Id, levelIdValue.ToElementId());

                Assert.AreEqual(-1L, ElementId.InvalidElementId.ToLong());

                ElementId nullId = null!;
                Assert.Throws<ArgumentNullException>(() => nullId.ToLong());
            });
        }

        [Test]
        public void ToElementId_IntLongAndEnums_HandlesBoundaryMatrixPerRevitVersion()
        {
            Assert.AreEqual(42L, 42.ToElementId().ToLong());
            Assert.AreEqual(ElementId.InvalidElementId, (-1).ToElementId());
            Assert.AreEqual(ElementId.InvalidElementId, (-1L).ToElementId());

            Assert.AreEqual((long)int.MinValue, ((long)int.MinValue).ToElementId().ToLong());
            Assert.AreEqual((long)int.MaxValue, ((long)int.MaxValue).ToElementId().ToLong());

            Assert.AreEqual((long)BuiltInCategory.OST_Walls, BuiltInCategory.OST_Walls.ToElementId().ToLong());
            Assert.AreEqual(
                (long)BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS,
                BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS.ToElementId().ToLong());

            long belowIntMin = (long)int.MinValue - 1L;
            long aboveIntMax = (long)int.MaxValue + 1L;
            long large64Bit = 3_000_000_000L;

#if REVIT2023
            Assert.Throws<OverflowException>(() => belowIntMin.ToElementId());
            Assert.Throws<OverflowException>(() => aboveIntMax.ToElementId());
            Assert.Throws<OverflowException>(() => large64Bit.ToElementId());
#else
            Assert.AreEqual(belowIntMin, belowIntMin.ToElementId().ToLong());
            Assert.AreEqual(aboveIntMax, aboveIntMax.ToElementId().ToLong());
            Assert.AreEqual(large64Bit, large64Bit.ToElementId().ToLong());
#endif
        }

        [Test]
        public void TryToElementId_HandlesBoundaryMatrixPerRevitVersion()
        {
            Assert.IsTrue((-1L).TryToElementId(out ElementId invalidId));
            Assert.AreEqual(ElementId.InvalidElementId, invalidId);

            Assert.IsTrue(((long)int.MinValue).TryToElementId(out ElementId minId));
            Assert.AreEqual((long)int.MinValue, minId.ToLong());

            Assert.IsTrue(((long)int.MaxValue).TryToElementId(out ElementId maxId));
            Assert.AreEqual((long)int.MaxValue, maxId.ToLong());

            long belowIntMin = (long)int.MinValue - 1L;
            long aboveIntMax = (long)int.MaxValue + 1L;
            long large64Bit = 3_000_000_000L;

#if REVIT2023
            Assert.IsFalse(belowIntMin.TryToElementId(out ElementId belowId));
            Assert.AreEqual(ElementId.InvalidElementId, belowId);

            Assert.IsFalse(aboveIntMax.TryToElementId(out ElementId aboveId));
            Assert.AreEqual(ElementId.InvalidElementId, aboveId);

            Assert.IsFalse(large64Bit.TryToElementId(out ElementId hugeId));
            Assert.AreEqual(ElementId.InvalidElementId, hugeId);
#else
            Assert.IsTrue(belowIntMin.TryToElementId(out ElementId belowId));
            Assert.AreEqual(belowIntMin, belowId.ToLong());

            Assert.IsTrue(aboveIntMax.TryToElementId(out ElementId aboveId));
            Assert.AreEqual(aboveIntMax, aboveId.ToLong());

            Assert.IsTrue(large64Bit.TryToElementId(out ElementId hugeId));
            Assert.AreEqual(large64Bit, hugeId.ToLong());
#endif
        }

        [Test]
        public void ToElement_StrictContract_EnforcesTypedResolutionAndExceptions()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                Level resolvedLevel = level.Id.ToElement<Level>(doc);
                Assert.AreEqual(level.Id, resolvedLevel.Id);

                Element resolvedElement = level.Id.ToElement<Element>(doc);
                Assert.AreEqual(level.Id, resolvedElement.Id);

                ElementId nullId = null!;
                Document nullDoc = null!;
                ElementId missingId = 999_999_999.ToElementId();

                Assert.Throws<ArgumentNullException>(() => nullId.ToElement<Level>(doc));
                Assert.Throws<ArgumentNullException>(() => level.Id.ToElement<Level>(nullDoc));
                Assert.Throws<InvalidOperationException>(() => ElementId.InvalidElementId.ToElement<Level>(doc));
                Assert.Throws<InvalidOperationException>(() => missingId.ToElement<Level>(doc));
                Assert.Throws<InvalidCastException>(() => level.Id.ToElement<Wall>(doc));
            });
        }

        [Test]
        public void ToElementOrDefault_SafeContract_ReturnsNullExceptOnNullDocument()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                Level? resolved = level.Id.ToElementOrDefault<Level>(doc);
                Assert.IsNotNull(resolved);
                Assert.AreEqual(level.Id, resolved!.Id);

                ElementId? nullId = null;
                Document nullDoc = null!;
                ElementId missingId = 999_999_999.ToElementId();

                Assert.IsNull(nullId.ToElementOrDefault<Level>(doc));
                Assert.IsNull(ElementId.InvalidElementId.ToElementOrDefault<Level>(doc));
                Assert.IsNull(missingId.ToElementOrDefault<Level>(doc));
                Assert.IsNull(level.Id.ToElementOrDefault<Wall>(doc));

                Assert.Throws<ArgumentNullException>(() => level.Id.ToElementOrDefault<Level>(nullDoc));
                Assert.Throws<ArgumentNullException>(() => nullId.ToElementOrDefault<Level>(nullDoc));
            });
        }

        [Test]
        public void IsBuiltInCategory_ElementIdAndCategory_HandlesNullAndInvalidSentinel()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                Category wallsCategory = Category.GetCategory(doc, BuiltInCategory.OST_Walls);

                ElementId? nullId = null;
                Category? nullCategory = null;

                Assert.IsFalse(nullId.IsBuiltInCategory(BuiltInCategory.OST_Walls));
                Assert.IsFalse(nullId.IsBuiltInCategory(BuiltInCategory.INVALID));
                Assert.IsFalse(ElementId.InvalidElementId.IsBuiltInCategory(BuiltInCategory.INVALID));
                Assert.IsFalse(ElementId.InvalidElementId.IsBuiltInCategory(BuiltInCategory.OST_Walls));

                Assert.IsTrue(BuiltInCategory.OST_Walls.ToElementId().IsBuiltInCategory(BuiltInCategory.OST_Walls));
                Assert.IsFalse(BuiltInCategory.OST_Walls.ToElementId().IsBuiltInCategory(BuiltInCategory.OST_Doors));
                Assert.IsFalse(level.Id.IsBuiltInCategory(BuiltInCategory.OST_Levels));

                Assert.IsFalse(nullCategory.IsBuiltInCategory(BuiltInCategory.OST_Walls));
                Assert.IsFalse(nullCategory.IsBuiltInCategory(BuiltInCategory.INVALID));
                Assert.IsTrue(wallsCategory.IsBuiltInCategory(BuiltInCategory.OST_Walls));
                Assert.IsFalse(wallsCategory.IsBuiltInCategory(BuiltInCategory.OST_Doors));
                Assert.IsTrue(level.Category.IsBuiltInCategory(BuiltInCategory.OST_Levels));
            });
        }

        [Test]
        public void WorksetIdExtensions_ToIntToWorksetIdAndNull_FollowsContract()
        {
            Assert.AreEqual(42, 42.ToWorksetId().ToInt());
            Assert.AreEqual(0, 0.ToWorksetId().ToInt());
            Assert.AreEqual(WorksetId.InvalidWorksetId, (-1).ToWorksetId());
            Assert.AreEqual(-1, WorksetId.InvalidWorksetId.ToInt());

            WorksetId nullWorksetId = null!;
            Assert.Throws<ArgumentNullException>(() => nullWorksetId.ToInt());
        }

        [Test]
        public void ElementUtil_CopyElementsAndSetCategory_WorkThroughGraduatedExtensions()
        {
            WithRolledBackDocumentPair((sourceDoc, destDoc) =>
            {
                Level sourceLevel = FindFirstLevel(sourceDoc);
                Wall? groupedWall = null;
                Wall? wallToCopy = null;

                sourceDoc.ExecuteTransaction("Create Walls", FailurePipelines.ObserveOnly(), () =>
                {
                    groupedWall = Wall.Create(sourceDoc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), sourceLevel.Id, false);
                    wallToCopy = Wall.Create(sourceDoc, Line.CreateBound(new XYZ(0, 20, 0), new XYZ(10, 20, 0)), sourceLevel.Id, false);
                });

                Assert.IsNotNull(groupedWall);
                Assert.IsNotNull(wallToCopy);

                sourceDoc.ExecuteTransaction("Group Wall", FailurePipelines.SuppressConstraints(), () =>
                {
                    sourceDoc.Create.NewGroup(new List<ElementId> { groupedWall!.Id });
                });

                // Grouped element causes SetCategory to route through element.GroupId.ToLong() != -1 -> Failed list.
                var categoryResult = ElementUtil.SetCategory(groupedWall!, sourceLevel.Category);
                var failed = (List<Element>)categoryResult["Failed"]!;
                var succeeded = (List<Element>)categoryResult["Succeeded"]!;
                Assert.AreEqual(0, succeeded.Count);
                Assert.AreEqual(1, failed.Count);
                Assert.AreEqual(groupedWall!.Id, failed[0].Id);

                int wallIntId = checked((int)wallToCopy!.Id.ToLong());
                List<ElementId> copiedIds = new List<ElementId>();
                destDoc.ExecuteTransaction("Copy Wall Between Documents", FailurePipelines.ObserveOnly(), () =>
                {
                    copiedIds = ElementUtil.CopyElements(sourceDoc, new List<int> { wallIntId }, destDoc);
                });

                Assert.AreEqual(1, copiedIds.Count);
                Assert.IsNotNull(copiedIds[0].ToElementOrDefault<Wall>(destDoc));
            });
        }

        [Test]
        public void FailureRecordAdapter_ToFailureRecord_HandlesNullAccessorAndNativeFailingIds()
        {
            FailureRecord emptyRecord = FailureRecordAdapter.ToFailureRecord(null, "test-ctx");
            Assert.AreEqual("test-ctx", emptyRecord.ContextTag);
            Assert.AreEqual(0, emptyRecord.FailingElementIds.Count);

            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                ElementId wall1Id = ElementId.InvalidElementId;
                ElementId wall2Id = ElementId.InvalidElementId;
                var capturedRecords = new List<FailureRecord>();

                var preprocessor = new CapturingFailuresPreprocessor(capturedRecords);

                EventHandler<FailuresProcessingEventArgs> phase2Cleanup = (_, e) =>
                {
                    FailuresAccessor fa = e.GetFailuresAccessor();
                    bool deleted = false;
                    foreach (FailureMessageAccessor msg in fa.GetFailureMessages())
                    {
                        if (msg.GetSeverity() == FailureSeverity.Warning)
                        {
                            fa.DeleteWarning(msg);
                            deleted = true;
                        }
                    }

                    if (deleted)
                    {
                        e.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
                    }
                };

                UiApp.Application.FailuresProcessing += phase2Cleanup;
                try
                {
                    doc.ExecuteTransaction("Trigger WallsOverlap", preprocessor, () =>
                    {
                        Line line = Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0));
                        wall1Id = Wall.Create(doc, line, level.Id, false).Id;
                        wall2Id = Wall.Create(doc, line, level.Id, false).Id;
                    });
                }
                finally
                {
                    UiApp.Application.FailuresProcessing -= phase2Cleanup;
                }

                FailureRecord? overlap = capturedRecords.FirstOrDefault(
                    r => r.FailureDefinitionId == BuiltInFailures.OverlapFailures.WallsOverlap.Guid);
                Assert.IsNotNull(overlap);
                CollectionAssert.AreEquivalent(
                    new[] { wall1Id.ToLong(), wall2Id.ToLong() },
                    overlap!.FailingElementIds);
            });
        }

        [Test]
        public void BuiltInIdHelper_TryGetNamesAndTryParse_EnforcesValidationRules()
        {
            // Reject null, InvalidElementId, and >= -1
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(null, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(ElementId.InvalidElementId, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(-1L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(0L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(36L, out _));

            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(null, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(ElementId.InvalidElementId, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(-1L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(0L, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(12345L, out _));

#if REVIT2023
            long belowIntMin = (long)int.MinValue - 1L;
            long aboveIntMax = (long)int.MaxValue + 1L;
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(belowIntMin, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInParameterName(aboveIntMax, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(belowIntMin, out _));
            Assert.IsFalse(BuiltInIdHelper.TryGetBuiltInCategoryName(aboveIntMax, out _));
#endif

            // Valid ElementId and long lookups
            Assert.IsTrue(BuiltInIdHelper.TryGetBuiltInParameterName(BuiltInParameter.VIEW_SCALE.ToElementId(), out string? scaleName));
            Assert.AreEqual("VIEW_SCALE", scaleName);
            Assert.IsTrue(BuiltInIdHelper.TryGetBuiltInCategoryName(BuiltInCategory.OST_Doors.ToElementId(), out string? doorsName));
            Assert.AreEqual("OST_Doors", doorsName);

            // Reject blank, INVALID, prefix-only, numeric strings, and unknown tokens
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter(null, out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("   ", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("BuiltInParameter.INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("BuiltInParameter.   ", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("36", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter("-1", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInParameter(((long)BuiltInParameter.VIEW_SCALE).ToString(), out _));

            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory(null, out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("   ", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("BuiltInCategory.INVALID", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("BuiltInCategory.   ", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("36", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory("-1", out _));
            Assert.IsFalse(BuiltInIdHelper.TryParseBuiltInCategory(((long)BuiltInCategory.OST_Doors).ToString(), out _));

            // Accept trimmed, case-insensitive, bare and prefixed enum tokens
            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInParameter("VIEW_SCALE", out BuiltInParameter parsedScale));
            Assert.AreEqual(BuiltInParameter.VIEW_SCALE, parsedScale);
            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInParameter("  BuiltInParameter. view_scale  ", out BuiltInParameter parsedScalePrefixed));
            Assert.AreEqual(BuiltInParameter.VIEW_SCALE, parsedScalePrefixed);

            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInCategory("OST_Doors", out BuiltInCategory parsedDoors));
            Assert.AreEqual(BuiltInCategory.OST_Doors, parsedDoors);
            Assert.IsTrue(BuiltInIdHelper.TryParseBuiltInCategory("  BuiltInCategory. ost_doors ", out BuiltInCategory parsedDoorsPrefixed));
            Assert.AreEqual(BuiltInCategory.OST_Doors, parsedDoorsPrefixed);
        }

        [Test]
        public void ElementIdModelExtensions_ToElementId_EnforcesNullAndOverflowContract()
        {
            ElementIdModel nullModel = null!;
            Assert.Throws<ArgumentNullException>(() => nullModel.ToElementId());

            var validModel = new ElementIdModel { Id = 42L };
            Assert.AreEqual(42L, validModel.ToElementId().ToLong());

            var invalidModel = new ElementIdModel { Id = -1L };
            Assert.AreEqual(ElementId.InvalidElementId, invalidModel.ToElementId());

            var belowIntMin = new ElementIdModel { Id = (long)int.MinValue - 1L };
            var aboveIntMax = new ElementIdModel { Id = (long)int.MaxValue + 1L };
            var large64Bit = new ElementIdModel { Id = 3_000_000_000L };

#if REVIT2023
            Assert.Throws<OverflowException>(() => belowIntMin.ToElementId());
            Assert.Throws<OverflowException>(() => aboveIntMax.ToElementId());
            Assert.Throws<OverflowException>(() => large64Bit.ToElementId());
#else
            Assert.AreEqual(belowIntMin.Id, belowIntMin.ToElementId().ToLong());
            Assert.AreEqual(aboveIntMax.Id, aboveIntMax.ToElementId().ToLong());
            Assert.AreEqual(large64Bit.Id, large64Bit.ToElementId().ToLong());
#endif
        }

        private sealed class CapturingFailuresPreprocessor : IFailuresPreprocessor
        {
            private readonly List<FailureRecord> _records;

            public CapturingFailuresPreprocessor(List<FailureRecord> records)
            {
                _records = records;
            }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
            {
                foreach (FailureMessageAccessor msg in failuresAccessor.GetFailureMessages())
                {
                    _records.Add(FailureRecordAdapter.ToFailureRecord(msg, "adapter-test"));
                }

                return FailureProcessingResult.Continue;
            }
        }

        private static Level FindFirstLevel(Document doc)
        {
            Level? level = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .FirstOrDefault();
            Assert.IsNotNull(level, "Metric project template must contain at least one Level.");
            return level!;
        }
    }
}
