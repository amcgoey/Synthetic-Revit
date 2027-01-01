using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using NUnit.Framework;
using Synthetic.Platform.Revit;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Platform.Revit
{
    [TestFixture]
    [RevitAdapterTest]
    public class DocumentTransactionExtensionsRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void ExecuteCommittedBatchGroup_AssimilatesTransactionsAndPersistsChanges()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                doc.ExecuteCommittedBatchGroup("Create Wall Batch", () =>
                {
                    doc.ExecuteTransaction("Wall 1", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    });

                    doc.ExecuteTransaction("Wall 2", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(doc, Line.CreateBound(new XYZ(0, 10, 0), new XYZ(10, 10, 0)), level.Id, false);
                    });
                });

                int wallCount = new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount();
                Assert.AreEqual(2, wallCount, "Assimilated batch group must persist both walls.");
                Assert.IsFalse(doc.IsModifiable, "Document must not remain modifiable after group assimilation.");
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_RollsBackGroupOnException_AndDoesNotMaskInnerExceptionWhenInnerTransactionOpen()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                // Part 1: Clean inner transaction followed by exception rolls back earlier committed work
                Assert.Throws<InvalidOperationException>(() =>
                {
                    doc.ExecuteCommittedBatchGroup("Failing Wall Batch", () =>
                    {
                        doc.ExecuteTransaction("Wall 1", FailurePipelines.ObserveOnly(), () =>
                        {
                            Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                        });

                        throw new InvalidOperationException("Simulated batch failure");
                    });
                });

                int wallCount = new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount();
                Assert.AreEqual(0, wallCount, "Rolled-back batch group must undo earlier inner transactions.");

                // Part 2: Inner Transaction inside using block throws ApplicationException;
                // inner tx rolls back cleanly on unwind and TransactionGroup rolls back without masking ApplicationException.
                var thrown = Assert.Throws<ApplicationException>(() =>
                {
                    doc.ExecuteCommittedBatchGroup("Inner Tx Exception Batch", () =>
                    {
                        using (var innerTx = doc.CreateTransaction("Inner Failing Tx", FailurePipelines.ObserveOnly()))
                        {
                            innerTx.Start();
                            Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                            throw new ApplicationException("Original inner exception");
                        }
                    });
                });

                Assert.AreEqual("Original inner exception", thrown!.Message);
                Assert.AreEqual(0, new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount());
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void ExecuteRolledBackGroup_RollsBackCommittedInnerTransactionsUnconditionally()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                int countInsideGroup = 0;

                doc.ExecuteRolledBackGroup("Ephemeral Wall Batch", () =>
                {
                    doc.ExecuteTransaction("Create Ephemeral Wall", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    });

                    countInsideGroup = new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount();
                });

                int countAfterGroup = new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount();
                Assert.AreEqual(1, countInsideGroup, "Wall should exist while inside the TransactionGroup.");
                Assert.AreEqual(0, countAfterGroup, "ExecuteRolledBackGroup must roll back all changes unconditionally.");
                Assert.IsFalse(doc.IsModifiable, "Document must not remain modifiable after group rollback.");
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_FuncBoolTrue_AssimilatesAndReturnsTrue()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                bool assimilated = doc.ExecuteCommittedBatchGroup("Predicate True Batch", () =>
                {
                    doc.ExecuteTransaction("Wall 1", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    });

                    return true;
                });

                Assert.IsTrue(assimilated, "Returning true must assimilate the TransactionGroup and return true.");
                Assert.AreEqual(1, new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount());
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_FuncDocumentBoolTrue_AssimilatesAndReturnsTrue()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                bool assimilated = doc.ExecuteCommittedBatchGroup("Predicate Document True Batch", d =>
                {
                    Assert.AreSame(doc, d);
                    d.ExecuteTransaction("Wall 1", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(d, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    });

                    return true;
                });

                Assert.IsTrue(assimilated, "Func<Document, bool> returning true must assimilate and return true.");
                Assert.AreEqual(1, new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount());
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_FuncBoolFalse_RollsBackChangesDirectlyAndReturnsFalse()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                bool assimilated = doc.ExecuteCommittedBatchGroup("Predicate False Batch", () =>
                {
                    doc.ExecuteTransaction("Wall 1", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    });

                    return false;
                });

                Assert.IsFalse(assimilated, "Returning false must roll back the TransactionGroup and return false.");
                Assert.AreEqual(0, new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount(), "Rolled-back predicate group must undo inner committed transactions.");
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_FuncDocumentBoolFalse_RollsBackChangesDirectlyAndReturnsFalse()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                bool assimilated = doc.ExecuteCommittedBatchGroup("Predicate Document False Batch", d =>
                {
                    Assert.AreSame(doc, d);
                    d.ExecuteTransaction("Wall 1", FailurePipelines.ObserveOnly(), () =>
                    {
                        Wall.Create(d, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                    });

                    return false;
                });

                Assert.IsFalse(assimilated, "Func<Document, bool> returning false must roll back and return false.");
                Assert.AreEqual(0, new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount());
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_FuncBoolRollsBackOnException_WithoutMaskingInnerTransactionUnwind()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                var thrown = Assert.Throws<ApplicationException>(() =>
                {
                    doc.ExecuteCommittedBatchGroup("Predicate Inner Tx Exception Batch", () =>
                    {
                        doc.ExecuteTransaction("Committed Before Failure", FailurePipelines.ObserveOnly(), () =>
                        {
                            Wall.Create(doc, Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0)), level.Id, false);
                        });

                        using (var innerTx = doc.CreateTransaction("Inner Failing Tx", FailurePipelines.ObserveOnly()))
                        {
                            innerTx.Start();
                            Wall.Create(doc, Line.CreateBound(new XYZ(0, 10, 0), new XYZ(10, 10, 0)), level.Id, false);
                            throw new ApplicationException("Original predicate inner exception");
                        }
                    });
                });

                Assert.AreEqual("Original predicate inner exception", thrown!.Message);
                Assert.AreEqual(0, new FilteredElementCollector(doc).OfClass(typeof(Wall)).GetElementCount());
                Assert.IsFalse(doc.IsModifiable);
            });
        }

        [Test]
        public void TransactionGroups_RejectModifiableDocumentOnEntry()
        {
            WithRolledBackDocument(doc =>
            {
                Assert.Throws<ArgumentNullException>(() => doc.ExecuteCommittedBatchGroup("Null Func", (Func<bool>)null!));
                Assert.Throws<ArgumentNullException>(() => doc.ExecuteCommittedBatchGroup("Null Doc Func", (Func<Document, bool>)null!));
                Assert.Throws<ArgumentException>(() => doc.ExecuteCommittedBatchGroup("   ", () => false));

                using (var activeTx = new Transaction(doc, "Outer Open Transaction"))
                {
                    activeTx.Start();
                    try
                    {
                        Assert.IsTrue(doc.IsModifiable);

                        Assert.Throws<InvalidOperationException>(() =>
                            doc.ExecuteCommittedBatchGroup("Nested Committed Group", () => { }));

                        Assert.Throws<InvalidOperationException>(() =>
                            doc.ExecuteCommittedBatchGroup("Nested Predicate Group", () => true));

                        Assert.Throws<InvalidOperationException>(() =>
                            doc.ExecuteCommittedBatchGroup("Nested Doc Predicate Group", _ => false));

                        Assert.Throws<InvalidOperationException>(() =>
                            doc.ExecuteRolledBackGroup("Nested RolledBack Group", () => { }));
                    }
                    finally
                    {
                        if (activeTx.GetStatus() == TransactionStatus.Started)
                        {
                            activeTx.RollBack();
                        }
                    }
                }
            });
        }

        [Test]
        public void ExecuteCommittedBatchGroup_FuncBool_SurfacesWarningsOnBothCommitAndRollback()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);

                // 1. Predicate returns false -> group rolls back, yet recorded warnings surface cleanly
                FailureProcessingReport? rollbackReport = null;
                bool assimilatedOnFalse = doc.ExecuteCommittedBatchGroup("Predicate Rollback With Warning", () =>
                {
                    CompositeFailuresPreprocessor preprocessor = FailurePipelines.DeleteAllWarningsRecorded(out FailureProcessingReport report);
                    preprocessor.SetContext("SyncSite:RollbackWarn");
                    rollbackReport = report;

                    doc.ExecuteTransaction("Create Site And Post Warning", preprocessor, () =>
                    {
                        doc.ActiveProjectLocation.Duplicate("RolledBackWarnSite");
                        doc.PostFailure(new FailureMessage(BuiltInFailures.RoomFailures.RoomNotEnclosed));
                    });

                    return false;
                });

                Assert.IsFalse(assimilatedOnFalse);
                Assert.IsNotNull(rollbackReport);
                Assert.IsTrue(rollbackReport!.WarningTripped, "DeleteAllWarningsRecorded must capture warning before rollback.");
                Assert.IsTrue(rollbackReport.Records.Any(r => r.ContextTag == "SyncSite:RollbackWarn" && r.ActionTaken == FailureHandlingAction.Deleted));
                CollectionAssert.DoesNotContain(
                    GetProjectLocationNames(doc),
                    "RolledBackWarnSite",
                    "Returning false must roll back inner committed site creation.");

                // 2. Predicate returns true -> group assimilates, site persists, warnings surface
                FailureProcessingReport? commitReport = null;
                bool assimilatedOnTrue = doc.ExecuteCommittedBatchGroup("Predicate Commit With Warning", () =>
                {
                    CompositeFailuresPreprocessor preprocessor = FailurePipelines.DeleteAllWarningsRecorded(out FailureProcessingReport report);
                    preprocessor.SetContext("SyncSite:CommitWarn");
                    commitReport = report;

                    doc.ExecuteTransaction("Create Room And Post Warning", preprocessor, () =>
                    {
                        doc.Create.NewRoom(level, new UV(0, 0));
                        doc.ActiveProjectLocation.Duplicate("CommittedWarnSite");
                    });

                    return true;
                });

                Assert.IsTrue(assimilatedOnTrue);
                Assert.IsNotNull(commitReport);
                Assert.IsTrue(commitReport!.WarningTripped);
                Assert.IsTrue(commitReport.Records.Any(r => r.ContextTag == "SyncSite:CommitWarn" && r.ActionTaken == FailureHandlingAction.Deleted));
                CollectionAssert.Contains(
                    GetProjectLocationNames(doc),
                    "CommittedWarnSite");
            });
        }

        [Test]
        public void ExecuteTransaction_WithCaptureReport_PreservesCapturedFailureRecordsWhenCommitThrows()
        {
            WithRolledBackDocument(doc =>
            {
                Level level = FindFirstLevel(doc);
                var captureReport = new FailureProcessingReport();

                // Clean up Phase 2 warning so Revit does not open a modal Error dialog during the inner commit.
                EventHandler<global::Autodesk.Revit.DB.Events.FailuresProcessingEventArgs> phase2Cleanup = (_, e) =>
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
                    // Inner tx.Commit() triggers Phase 1 preprocessor capture; outer tx.Commit() then throws InvalidOperationException.
                    Assert.Throws<global::Autodesk.Revit.Exceptions.InvalidOperationException>(() =>
                    {
                        doc.ExecuteTransaction(
                            "Failing Commit With Capture",
                            FailurePipelines.ObserveOnly(),
                            (Transaction tx) =>
                            {
                                Line line = Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0));
                                Wall.Create(doc, line, level.Id, false);
                                Wall.Create(doc, line, level.Id, false);
                                tx.Commit();
                            },
                            captureReport);
                    });
                }
                finally
                {
                    UiApp.Application.FailuresProcessing -= phase2Cleanup;
                }

                Assert.IsFalse(doc.IsModifiable, "Failed commit must leave document non-modifiable.");
                Assert.IsTrue(
                    captureReport.Records.Any(r =>
                        r.FailureDefinitionId == BuiltInFailures.OverlapFailures.WallsOverlap.Guid &&
                        r.Severity == FailureSeverityLevel.Warning &&
                        r.ActionTaken == FailureHandlingAction.PassedThrough),
                    "Captured FailureRecord from Phase 1 must be preserved in caller's FailureProcessingReport when tx.Commit() throws.");

                // Verify Action<Document> and Action capture overloads + non-duplication when sharing the same report instance.
                var sharedReport = new FailureProcessingReport();
                CompositeFailuresPreprocessor sharedPreprocessor = FailurePipelines.DeleteAllWarningsRecorded(sharedReport);

                UiApp.Application.FailuresProcessing += phase2Cleanup;
                try
                {
                    FailureProcessingReport returnedByDocOverload = doc.ExecuteTransaction(
                        "Doc Overload Capture",
                        sharedPreprocessor,
                        d =>
                        {
                            Line line = Line.CreateBound(new XYZ(0, 20, 0), new XYZ(10, 20, 0));
                            Wall.Create(d, line, level.Id, false);
                            Wall.Create(d, line, level.Id, false);
                        },
                        sharedReport);

                    Assert.AreSame(sharedReport, returnedByDocOverload);
                    Assert.AreEqual(1, sharedReport.Records.Count, "Sharing the same FailureProcessingReport must not duplicate records.");

                    var separateReport = new FailureProcessingReport();
                    FailureProcessingReport returnedByActionOverload = doc.ExecuteTransaction(
                        "Action Overload Capture",
                        FailurePipelines.DeleteAllWarningsRecorded(),
                        () =>
                        {
                            Line line = Line.CreateBound(new XYZ(0, 40, 0), new XYZ(10, 40, 0));
                            Wall.Create(doc, line, level.Id, false);
                            Wall.Create(doc, line, level.Id, false);
                        },
                        separateReport);

                    Assert.AreSame(separateReport, returnedByActionOverload);
                    Assert.IsTrue(separateReport.WarningTripped);
                    Assert.AreEqual(1, separateReport.Records.Count);
                }
                finally
                {
                    UiApp.Application.FailuresProcessing -= phase2Cleanup;
                }

                Assert.Throws<ArgumentNullException>(() =>
                    doc.ExecuteTransaction("Null Report", FailurePipelines.ObserveOnly(), () => { }, (FailureProcessingReport)null!));
            });
        }

        [Test]
        public void CreateTransaction_ConfiguresNamePreprocessorAndClearAfterRollback()
        {
            WithRolledBackDocument(doc =>
            {
                IFailuresPreprocessor observeOnly = FailurePipelines.ObserveOnly();
                using (Transaction defaultTx = doc.CreateTransaction("Default Transaction", observeOnly))
                {
                    Assert.IsNotNull(defaultTx);
                    Assert.AreEqual("Default Transaction", defaultTx.GetName());
                    FailureHandlingOptions options = defaultTx.GetFailureHandlingOptions();
                    Assert.IsNotNull(options);
                    Assert.AreSame(observeOnly, options.GetFailuresPreprocessor());
                    Assert.IsFalse(options.GetClearAfterRollback());
                }

                IFailuresPreprocessor purge = FailurePipelines.Purge();
                using (Transaction purgeTx = doc.CreateTransaction("Purge Transaction", purge))
                {
                    FailureHandlingOptions options = purgeTx.GetFailureHandlingOptions();
                    Assert.AreSame(purge, options.GetFailuresPreprocessor());
                    Assert.IsFalse(options.GetClearAfterRollback());
                }

                IFailuresPreprocessor deleteAll = FailurePipelines.DeleteAllWarningsRecorded();
                using (Transaction clearTx = doc.CreateTransaction("Composite ClearRollback Transaction", deleteAll, clearAfterRollback: true))
                {
                    FailureHandlingOptions options = clearTx.GetFailureHandlingOptions();
                    Assert.AreSame(deleteAll, options.GetFailuresPreprocessor());
                    Assert.IsTrue(options.GetClearAfterRollback());
                }

                Document nullDoc = null!;
#pragma warning disable CS8625
                Assert.Throws<ArgumentNullException>(() => nullDoc.CreateTransaction("Null Doc Tx", observeOnly));
                Assert.Throws<ArgumentNullException>(() => doc.CreateTransaction("Null Preprocessor Tx", null));
                Assert.Throws<ArgumentException>(() => doc.CreateTransaction("   ", observeOnly));
#pragma warning restore CS8625
            });
        }

        [Test]
        public void ExecuteTransaction_AllDelegateOverloads_CommitAndReturnPreprocessorReport()
        {
            WithRolledBackDocument(doc =>
            {
                bool txActionExecuted = false;
                var statusDuringAction = (TransactionStatus)(-1);
                FailureProcessingReport txReport = doc.ExecuteTransaction("Tx Action Test", FailurePipelines.ObserveOnly(), (Transaction tx) =>
                {
                    txActionExecuted = true;
                    statusDuringAction = tx.GetStatus();
                });
                Assert.IsTrue(txActionExecuted);
                Assert.AreEqual(TransactionStatus.Started, statusDuringAction);
                Assert.IsNotNull(txReport);

                Document? passedDoc = null;
                FailureProcessingReport docReport = doc.ExecuteTransaction("Doc Action Test", FailurePipelines.ObserveOnly(), (Document d) =>
                {
                    passedDoc = d;
                });
                Assert.AreSame(doc, passedDoc);
                Assert.IsNotNull(docReport);

                bool voidActionExecuted = false;
                FailureProcessingReport voidReport = doc.ExecuteTransaction("Parameterless Action Test", FailurePipelines.ObserveOnly(), () =>
                {
                    voidActionExecuted = true;
                });
                Assert.IsTrue(voidActionExecuted);
                Assert.IsNotNull(voidReport);

                CompositeFailuresPreprocessor composite = FailurePipelines.Purge();
                FailureProcessingReport compositeReport = doc.ExecuteTransaction("Composite Preprocessor Test", composite, (Transaction _) => { });
                Assert.AreSame(composite.Report, compositeReport);
            });
        }

        [Test]
        public void ExecuteTransaction_OnDelegateFailure_RollsBackAndGuardsNullArguments()
        {
            WithRolledBackDocument(doc =>
            {
                var statusDuringAction = (TransactionStatus)(-1);
                Transaction? capturedTx = null;

                Assert.Throws<InvalidOperationException>(() =>
                {
                    doc.ExecuteTransaction("Failing Transaction", FailurePipelines.ObserveOnly(), (Transaction tx) =>
                    {
                        capturedTx = tx;
                        statusDuringAction = tx.GetStatus();
                        throw new InvalidOperationException("Simulated transaction failure");
                    });
                });

                Assert.AreEqual(TransactionStatus.Started, statusDuringAction);
                Assert.IsNotNull(capturedTx);
                Assert.IsFalse(doc.IsModifiable);

                Document nullDoc = null!;
                IFailuresPreprocessor preprocessor = FailurePipelines.ObserveOnly();
#pragma warning disable CS8625
                Assert.Throws<ArgumentNullException>(() => nullDoc.ExecuteTransaction("Null Doc Tx", preprocessor, (Transaction _) => { }));
                Assert.Throws<ArgumentNullException>(() => nullDoc.ExecuteTransaction("Null Doc Doc", preprocessor, (Document _) => { }));
                Assert.Throws<ArgumentNullException>(() => nullDoc.ExecuteTransaction("Null Doc Void", preprocessor, () => { }));

                Assert.Throws<ArgumentNullException>(() => doc.ExecuteTransaction("Null Preprocessor Tx", null, (Transaction _) => { }));
                Assert.Throws<ArgumentNullException>(() => doc.ExecuteTransaction("Null Preprocessor Doc", null, (Document _) => { }));
                Assert.Throws<ArgumentNullException>(() => doc.ExecuteTransaction("Null Preprocessor Void", null, () => { }));

                Assert.Throws<ArgumentNullException>(() => doc.ExecuteTransaction("Null Action Tx", preprocessor, (Action<Transaction>)null));
                Assert.Throws<ArgumentNullException>(() => doc.ExecuteTransaction("Null Action Doc", preprocessor, (Action<Document>)null));
                Assert.Throws<ArgumentNullException>(() => doc.ExecuteTransaction("Null Action Void", preprocessor, (Action)null));
                Assert.Throws<ArgumentException>(() => doc.ExecuteTransaction("   ", preprocessor, () => { }));
#pragma warning restore CS8625
            });
        }

        [Test]
        public void HasOpenTransactionGroup_GuardsNullAndClosedDocuments()
        {
            Document nullDoc = null!;
#pragma warning disable CS8625
            Assert.Throws<ArgumentNullException>(() => nullDoc.HasOpenTransactionGroup());
#pragma warning restore CS8625

            Document tempDoc = App.NewProjectDocument(UnitSystem.Metric);
            try
            {
                Assert.IsFalse(tempDoc.HasOpenTransactionGroup(), "Freshly opened document must not report an open TransactionGroup.");
            }
            finally
            {
                if (tempDoc.IsValidObject)
                {
                    tempDoc.Close(false);
                }
            }

            Assert.IsFalse(tempDoc.HasOpenTransactionGroup(), "Closed document wrapper must return false without throwing.");
            tempDoc.Dispose();
            Assert.IsFalse(tempDoc.HasOpenTransactionGroup(), "Disposed document wrapper must return false without throwing.");
        }

        [Test]
        public void HasOpenTransactionGroup_TracksNestedCommittedAndRolledBackGroups()
        {
            Document doc = EnsureBaselineDocument();
            Assert.IsFalse(doc.HasOpenTransactionGroup(), "Document must report false outside any managed TransactionGroup.");

            bool sawOuterCommitted = false;
            bool sawNestedRolledBack = false;
            bool sawAfterNestedRolledBack = false;

            doc.ExecuteCommittedBatchGroup("Outer Committed", () =>
            {
                sawOuterCommitted = doc.HasOpenTransactionGroup();

                doc.ExecuteRolledBackGroup("Inner RolledBack", () =>
                {
                    sawNestedRolledBack = doc.HasOpenTransactionGroup();
                });

                sawAfterNestedRolledBack = doc.HasOpenTransactionGroup();
            });

            Assert.IsTrue(sawOuterCommitted);
            Assert.IsTrue(sawNestedRolledBack);
            Assert.IsTrue(sawAfterNestedRolledBack, "Closing inner group must keep outer group reported as open.");
            Assert.IsFalse(doc.HasOpenTransactionGroup(), "Closing outer committed group must reset depth to false.");

            bool sawOuterRolledBack = false;
            bool sawNestedCommittedTrue = false;
            bool sawAfterNestedCommittedTrue = false;
            bool sawNestedCommittedFalse = false;
            bool sawAfterNestedCommittedFalse = false;

            doc.ExecuteRolledBackGroup("Outer RolledBack", () =>
            {
                sawOuterRolledBack = doc.HasOpenTransactionGroup();

                bool assimilated = doc.ExecuteCommittedBatchGroup("Inner Committed True", () =>
                {
                    sawNestedCommittedTrue = doc.HasOpenTransactionGroup();
                    return true;
                });
                Assert.IsTrue(assimilated);
                sawAfterNestedCommittedTrue = doc.HasOpenTransactionGroup();

                bool rolledBack = doc.ExecuteCommittedBatchGroup("Inner Committed False", () =>
                {
                    sawNestedCommittedFalse = doc.HasOpenTransactionGroup();
                    return false;
                });
                Assert.IsFalse(rolledBack);
                sawAfterNestedCommittedFalse = doc.HasOpenTransactionGroup();
            });

            Assert.IsTrue(sawOuterRolledBack);
            Assert.IsTrue(sawNestedCommittedTrue);
            Assert.IsTrue(sawAfterNestedCommittedTrue);
            Assert.IsTrue(sawNestedCommittedFalse);
            Assert.IsTrue(sawAfterNestedCommittedFalse);
            Assert.IsFalse(doc.HasOpenTransactionGroup(), "Closing outer rolled-back group must reset depth to false.");
        }

        [Test]
        public void HasOpenTransactionGroup_UnwindsCleanlyOnInnerExceptions()
        {
            Document doc = EnsureBaselineDocument();
            Assert.IsFalse(doc.HasOpenTransactionGroup());

            bool sawInsideCommitted = false;
            Assert.Throws<ApplicationException>(() =>
            {
                doc.ExecuteCommittedBatchGroup("Throwing Committed Group", () =>
                {
                    sawInsideCommitted = doc.HasOpenTransactionGroup();
                    throw new ApplicationException("Committed boom");
                });
            });
            Assert.IsTrue(sawInsideCommitted);
            Assert.IsFalse(doc.HasOpenTransactionGroup(), "Exception escaping ExecuteCommittedBatchGroup must restore false.");

            bool sawInsideRolledBack = false;
            Assert.Throws<ApplicationException>(() =>
            {
                doc.ExecuteRolledBackGroup("Throwing RolledBack Group", () =>
                {
                    sawInsideRolledBack = doc.HasOpenTransactionGroup();
                    throw new ApplicationException("RolledBack boom");
                });
            });
            Assert.IsTrue(sawInsideRolledBack);
            Assert.IsFalse(doc.HasOpenTransactionGroup(), "Exception escaping ExecuteRolledBackGroup must restore false.");

            // Caught inner exception must preserve outer depth and still unwind outer to false.
            bool sawAfterCaughtInner = false;
            doc.ExecuteCommittedBatchGroup("Outer Surviving Caught Inner", () =>
            {
                Assert.Throws<ApplicationException>(() =>
                {
                    doc.ExecuteRolledBackGroup("Inner Throwing Group", () =>
                    {
                        Assert.IsTrue(doc.HasOpenTransactionGroup());
                        throw new ApplicationException("Inner caught boom");
                    });
                });

                sawAfterCaughtInner = doc.HasOpenTransactionGroup();
            });
            Assert.IsTrue(sawAfterCaughtInner, "Outer group must remain reported open after catching inner exception.");
            Assert.IsFalse(doc.HasOpenTransactionGroup());

            // Uncaught exception traversing nested groups must reset depth cleanly to false.
            Assert.Throws<ApplicationException>(() =>
            {
                doc.ExecuteRolledBackGroup("Outer Propagating", () =>
                {
                    doc.ExecuteCommittedBatchGroup("Inner Propagating", () =>
                    {
                        Assert.IsTrue(doc.HasOpenTransactionGroup());
                        throw new ApplicationException("Nested boom");
                    });
                });
            });
            Assert.IsFalse(doc.HasOpenTransactionGroup(), "Exception unwinding nested groups must restore false.");
        }

        [Test]
        public void HasOpenTransactionGroup_IsolatesFamilyDocumentFromParentDocument()
        {
            string tempRoot = RevitIsolatedDocumentFixture.CreateIsolatedRunDirectory();
            Document? parentDoc = null;
            Document? familyDoc = null;
            try
            {
                string templatePath = RevitIsolatedDocumentFixture.GetTestTemplatePath(App);
                parentDoc = RevitIsolatedDocumentFixture.OpenIsolatedModelCopy(
                    App,
                    templatePath,
                    tempRoot,
                    detachFromCentral: true);

                Family? editableFamily = new FilteredElementCollector(parentDoc)
                    .OfClass(typeof(Family))
                    .Cast<Family>()
                    .FirstOrDefault(f => f.IsEditable && !f.IsInPlace);
                Assert.IsNotNull(editableFamily, "TestTemplate must contain at least one editable non-in-place family.");

                familyDoc = parentDoc.EditFamily(editableFamily!);
                Assert.IsNotNull(familyDoc);
                Assert.IsTrue(familyDoc!.IsFamilyDocument);

                Assert.IsFalse(parentDoc.HasOpenTransactionGroup());
                Assert.IsFalse(familyDoc.HasOpenTransactionGroup());

                // Group open only on parentDoc must not report open on familyDoc.
                parentDoc.ExecuteRolledBackGroup("Parent Only Group", () =>
                {
                    Assert.IsTrue(parentDoc.HasOpenTransactionGroup());
                    Assert.IsFalse(familyDoc.HasOpenTransactionGroup());

                    familyDoc.ExecuteCommittedBatchGroup("Family Nested Inside Parent", () =>
                    {
                        Assert.IsTrue(parentDoc.HasOpenTransactionGroup());
                        Assert.IsTrue(familyDoc.HasOpenTransactionGroup());
                        return false;
                    });

                    Assert.IsTrue(parentDoc.HasOpenTransactionGroup());
                    Assert.IsFalse(familyDoc.HasOpenTransactionGroup());
                });

                Assert.IsFalse(parentDoc.HasOpenTransactionGroup());
                Assert.IsFalse(familyDoc.HasOpenTransactionGroup());

                // Group open only on familyDoc must not report open on parentDoc.
                familyDoc.ExecuteRolledBackGroup("Family Only Group", () =>
                {
                    Assert.IsTrue(familyDoc.HasOpenTransactionGroup());
                    Assert.IsFalse(parentDoc.HasOpenTransactionGroup());
                });

                Assert.IsFalse(parentDoc.HasOpenTransactionGroup());
                Assert.IsFalse(familyDoc.HasOpenTransactionGroup());
            }
            finally
            {
                CloseAndDisposeQuietly(familyDoc);
                CloseAndDisposeQuietly(parentDoc);
                try
                {
                    if (Directory.Exists(tempRoot))
                    {
                        Directory.Delete(tempRoot, recursive: true);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup
                }
            }
        }

        private static void CloseAndDisposeQuietly(Document? doc)
        {
            if (doc == null)
            {
                return;
            }

            try
            {
                if (doc.IsValidObject)
                {
                    doc.Close(false);
                }
            }
            catch
            {
                // Best-effort cleanup; BaseOneTimeTearDown asserts final Documents.Size
            }
            finally
            {
                try
                {
                    doc.Dispose();
                }
                catch
                {
                    // Best-effort disposal
                }
            }
        }

        private static IReadOnlyList<string> GetProjectLocationNames(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(ProjectLocation))
                .Cast<ProjectLocation>()
                .Select(loc => loc.Name)
                .ToList();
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
