using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Extension methods for Revit <see cref="Document"/> transactions and <see cref="TransactionGroup"/> lifecycles
    /// with entry guards and explicit <see cref="IFailuresPreprocessor"/> policies.
    /// </summary>
    public static class DocumentTransactionExtensions
    {
        // Managed Revit Document wrappers break ReferenceEquals while overriding Equals/GetHashCode,
        // so track per-document nesting depth in a ThreadStatic Dictionary (never ConditionalWeakTable)
        // and remove entries at depth 0 (and prune invalidated wrappers) to avoid retaining strong references.
        [ThreadStatic]
        private static Dictionary<Document, int>? _openTransactionGroupDepths;

        /// <summary>
        /// Returns <c>true</c> if <paramref name="doc"/> currently has an active <see cref="TransactionGroup"/>
        /// opened via <see cref="ExecuteCommittedBatchGroup(Document, string, Action)"/> or
        /// <see cref="ExecuteRolledBackGroup(Document, string, Action)"/> on the calling thread.
        /// </summary>
        /// <param name="doc">The Revit Document to inspect.</param>
        /// <returns><c>true</c> when at least one managed transaction group is active for <paramref name="doc"/>; otherwise <c>false</c>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="doc"/> is <c>null</c>.</exception>
        public static bool HasOpenTransactionGroup(this Document doc)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            Dictionary<Document, int>? depths = _openTransactionGroupDepths;
            if (depths == null || depths.Count == 0)
            {
                return false;
            }

            if (!IsDocumentValid(doc))
            {
                RebuildDepths(docToDecrement: null, out _);
                return false;
            }

            try
            {
                return depths.TryGetValue(doc, out int depth) && depth > 0;
            }
            catch (Autodesk.Revit.Exceptions.InvalidObjectException)
            {
                RebuildDepths(docToDecrement: null, out _);
                depths = _openTransactionGroupDepths;
                return depths != null && depths.TryGetValue(doc, out int depth) && depth > 0;
            }
        }
        /// <summary>
        /// Creates a new <see cref="Transaction"/> for the document with an explicit <see cref="IFailuresPreprocessor"/> policy.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to failure handling options.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>A newly instantiated <see cref="Transaction"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="doc"/> or <paramref name="preprocessor"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> is null or whitespace.</exception>
        public static Transaction CreateTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            bool clearAfterRollback = false)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Transaction name cannot be null or whitespace.", nameof(name));
            if (preprocessor == null) throw new ArgumentNullException(nameof(preprocessor));

            var trans = new Transaction(doc, name);
            FailureHandlingOptions options = trans.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(preprocessor);
            if (clearAfterRollback)
            {
                options.SetClearAfterRollback(true);
            }
            trans.SetFailureHandlingOptions(options);
            return trans;
        }

        /// <summary>
        /// Executes an action within a managed transaction context with an explicit <see cref="IFailuresPreprocessor"/>,
        /// automatically committing on success or rolling back on exception.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to transaction options.</param>
        /// <param name="action">The action to execute within the transaction.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>A <see cref="FailureProcessingReport"/> containing failure execution diagnostics.</returns>
        public static FailureProcessingReport ExecuteTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action<Transaction> action,
            bool clearAfterRollback = false)
        {
            return ExecuteTransactionCore(doc, name, preprocessor, action, captureReport: null, clearAfterRollback);
        }

        /// <summary>
        /// Executes an action within a managed transaction context with an explicit <see cref="IFailuresPreprocessor"/>,
        /// preserving any <see cref="FailureRecord"/>s captured in <paramref name="report"/> even if <c>tx.Commit()</c> throws.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to transaction options.</param>
        /// <param name="action">The action to execute within the transaction.</param>
        /// <param name="report">The caller-owned report populated with failure records captured during this transaction.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>The populated <paramref name="report"/>.</returns>
        public static FailureProcessingReport ExecuteTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action<Transaction> action,
            FailureProcessingReport report,
            bool clearAfterRollback = false)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            return ExecuteTransactionCore(doc, name, preprocessor, action, report, clearAfterRollback);
        }

        /// <summary>
        /// Executes an action accepting the <see cref="Document"/> within a managed transaction context
        /// with an explicit <see cref="IFailuresPreprocessor"/>.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to transaction options.</param>
        /// <param name="action">The action accepting <see cref="Document"/> to execute.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>A <see cref="FailureProcessingReport"/> containing failure execution diagnostics.</returns>
        public static FailureProcessingReport ExecuteTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action<Document> action,
            bool clearAfterRollback = false)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            return ExecuteTransaction(doc, name, preprocessor, (Transaction _) => action(doc), clearAfterRollback);
        }

        /// <summary>
        /// Executes an action accepting the <see cref="Document"/> within a managed transaction context
        /// with an explicit <see cref="IFailuresPreprocessor"/>, preserving captured <see cref="FailureRecord"/>s
        /// in <paramref name="report"/> even if <c>tx.Commit()</c> throws.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to transaction options.</param>
        /// <param name="action">The action accepting <see cref="Document"/> to execute.</param>
        /// <param name="report">The caller-owned report populated with failure records captured during this transaction.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>The populated <paramref name="report"/>.</returns>
        public static FailureProcessingReport ExecuteTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action<Document> action,
            FailureProcessingReport report,
            bool clearAfterRollback = false)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (report == null) throw new ArgumentNullException(nameof(report));
            return ExecuteTransaction(doc, name, preprocessor, (Transaction _) => action(doc), report, clearAfterRollback);
        }

        /// <summary>
        /// Executes a parameterless action within a managed transaction context
        /// with an explicit <see cref="IFailuresPreprocessor"/>.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to transaction options.</param>
        /// <param name="action">The parameterless action to execute.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>A <see cref="FailureProcessingReport"/> containing failure execution diagnostics.</returns>
        public static FailureProcessingReport ExecuteTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action action,
            bool clearAfterRollback = false)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            return ExecuteTransaction(doc, name, preprocessor, (Transaction _) => action(), clearAfterRollback);
        }

        /// <summary>
        /// Executes a parameterless action within a managed transaction context
        /// with an explicit <see cref="IFailuresPreprocessor"/>, preserving captured <see cref="FailureRecord"/>s
        /// in <paramref name="report"/> even if <c>tx.Commit()</c> throws.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction.</param>
        /// <param name="preprocessor">The required <see cref="IFailuresPreprocessor"/> to assign to transaction options.</param>
        /// <param name="action">The parameterless action to execute.</param>
        /// <param name="report">The caller-owned report populated with failure records captured during this transaction.</param>
        /// <param name="clearAfterRollback">Whether to clear unhandled failures after rollback.</param>
        /// <returns>The populated <paramref name="report"/>.</returns>
        public static FailureProcessingReport ExecuteTransaction(
            this Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action action,
            FailureProcessingReport report,
            bool clearAfterRollback = false)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (report == null) throw new ArgumentNullException(nameof(report));
            return ExecuteTransaction(doc, name, preprocessor, (Transaction _) => action(), report, clearAfterRollback);
        }

        private static FailureProcessingReport ExecuteTransactionCore(
            Document doc,
            string name,
            IFailuresPreprocessor preprocessor,
            Action<Transaction> action,
            FailureProcessingReport? captureReport,
            bool clearAfterRollback)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Transaction name cannot be null or whitespace.", nameof(name));
            if (preprocessor == null) throw new ArgumentNullException(nameof(preprocessor));
            if (action == null) throw new ArgumentNullException(nameof(action));

            EnsureDocumentWritableForEntry(doc, name);

            CompositeFailuresPreprocessor? composite = preprocessor as CompositeFailuresPreprocessor;
            int initialRecordCount = composite?.Report?.Records.Count ?? 0;

            using (Transaction tx = doc.CreateTransaction(name, preprocessor, clearAfterRollback))
            {
                tx.Start();
                try
                {
                    action(tx);
                    tx.Commit();
                }
                catch
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                    {
                        tx.RollBack();
                    }
                    throw;
                }
                finally
                {
                    if (captureReport != null &&
                        composite?.Report != null &&
                        !ReferenceEquals(composite.Report, captureReport))
                    {
                        for (int i = initialRecordCount; i < composite.Report.Records.Count; i++)
                        {
                            captureReport.AddRecord(composite.Report.Records[i]);
                        }
                    }
                }

                if (captureReport != null)
                {
                    return captureReport;
                }

                return composite?.Report ?? new FailureProcessingReport();
            }
        }

        /// <summary>
        /// Executes a multi-transaction batch inside a <see cref="TransactionGroup"/>, calling <see cref="TransactionGroup.Assimilate"/>
        /// on clean completion and rolling back on error without masking any inner exception if an inner <see cref="Transaction"/> remained open.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction group.</param>
        /// <param name="action">The batch action to execute.</param>
        public static void ExecuteCommittedBatchGroup(
            this Document doc,
            string name,
            Action action)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Transaction group name cannot be null or whitespace.", nameof(name));
            if (action == null) throw new ArgumentNullException(nameof(action));

            ExecuteCommittedBatchGroup(doc, name, () =>
            {
                action();
                return true;
            });
        }

        /// <summary>
        /// Executes a multi-transaction batch accepting the <see cref="Document"/> inside an assimilated <see cref="TransactionGroup"/>.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction group.</param>
        /// <param name="action">The batch action accepting <see cref="Document"/> to execute.</param>
        public static void ExecuteCommittedBatchGroup(
            this Document doc,
            string name,
            Action<Document> action)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            ExecuteCommittedBatchGroup(doc, name, () => action(doc));
        }

        /// <summary>
        /// Executes a multi-transaction batch inside a <see cref="TransactionGroup"/>, calling <c>TransactionGroup.Assimilate()</c>
        /// when <paramref name="action"/> returns <c>true</c> or <c>TransactionGroup.RollBack()</c> directly when it returns <c>false</c>,
        /// and rolling back on error without masking any inner exception if an inner <see cref="Transaction"/> remained open.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction group.</param>
        /// <param name="action">The batch predicate returning <c>true</c> to assimilate or <c>false</c> to roll back.</param>
        /// <returns><c>true</c> if the group was assimilated; <c>false</c> if it was rolled back.</returns>
        public static bool ExecuteCommittedBatchGroup(
            this Document doc,
            string name,
            Func<bool> action)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Transaction group name cannot be null or whitespace.", nameof(name));
            if (action == null) throw new ArgumentNullException(nameof(action));

            EnsureDocumentWritableForEntry(doc, name);

            using (var group = new TransactionGroup(doc, name))
            {
                group.Start();
                IncrementOpenTransactionGroupDepth(doc);
                try
                {
                    bool shouldAssimilate = action();
                    if (group.GetStatus() != TransactionStatus.Started)
                    {
                        return group.GetStatus() == TransactionStatus.Committed;
                    }

                    if (doc.IsModifiable)
                    {
                        throw new InvalidOperationException(
                            $"Cannot complete '{name}' while an inner transaction is still open on the document.");
                    }

                    if (shouldAssimilate)
                    {
                        group.Assimilate();
                        return true;
                    }

                    group.RollBack();
                    return false;
                }
                catch
                {
                    TryRollBackGroupWithoutMasking(group, name);
                    throw;
                }
                finally
                {
                    DecrementOpenTransactionGroupDepth(doc);
                }
            }
        }

        /// <summary>
        /// Executes a multi-transaction batch accepting the <see cref="Document"/> inside a <see cref="TransactionGroup"/>,
        /// calling <c>TransactionGroup.Assimilate()</c> when <paramref name="action"/> returns <c>true</c> or
        /// <c>TransactionGroup.RollBack()</c> directly when it returns <c>false</c>.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction group.</param>
        /// <param name="action">The batch predicate accepting <see cref="Document"/> and returning <c>true</c> to assimilate or <c>false</c> to roll back.</param>
        /// <returns><c>true</c> if the group was assimilated; <c>false</c> if it was rolled back.</returns>
        public static bool ExecuteCommittedBatchGroup(
            this Document doc,
            string name,
            Func<Document, bool> action)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            return ExecuteCommittedBatchGroup(doc, name, () => action(doc));
        }

        /// <summary>
        /// Executes an ephemeral or test batch inside a <see cref="TransactionGroup"/> that unconditionally
        /// rolls back in <c>finally</c>, protecting any inner exception from being masked during rollback.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction group.</param>
        /// <param name="action">The action to execute inside the rolled-back group.</param>
        public static void ExecuteRolledBackGroup(
            this Document doc,
            string name,
            Action action)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Transaction group name cannot be null or whitespace.", nameof(name));
            if (action == null) throw new ArgumentNullException(nameof(action));

            EnsureDocumentWritableForEntry(doc, name);

            using (var group = new TransactionGroup(doc, name))
            {
                group.Start();
                bool actionSucceeded = false;
                IncrementOpenTransactionGroupDepth(doc);
                try
                {
                    action();
                    actionSucceeded = true;
                }
                finally
                {
                    try
                    {
                        if (group.GetStatus() == TransactionStatus.Started)
                        {
                            if (actionSucceeded)
                            {
                                group.RollBack();
                            }
                            else
                            {
                                TryRollBackGroupWithoutMasking(group, name);
                            }
                        }
                    }
                    finally
                    {
                        DecrementOpenTransactionGroupDepth(doc);
                    }
                }
            }
        }

        /// <summary>
        /// Executes an ephemeral or test batch accepting the <see cref="Document"/> inside an unconditionally rolled-back <see cref="TransactionGroup"/>.
        /// </summary>
        /// <param name="doc">The Revit Document context.</param>
        /// <param name="name">The name of the transaction group.</param>
        /// <param name="action">The action accepting <see cref="Document"/> to execute.</param>
        public static void ExecuteRolledBackGroup(
            this Document doc,
            string name,
            Action<Document> action)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (action == null) throw new ArgumentNullException(nameof(action));
            ExecuteRolledBackGroup(doc, name, () => action(doc));
        }

        internal static void EnsureDocumentWritableForEntry(Document doc, string operationName)
        {
            if (doc.IsReadOnly)
            {
                throw new InvalidOperationException($"Cannot start '{operationName}' because the document is read-only.");
            }

            if (doc.IsModifiable)
            {
                throw new InvalidOperationException($"Cannot start '{operationName}' while a transaction is already open on the document.");
            }
        }

        private static void IncrementOpenTransactionGroupDepth(Document doc)
        {
            if (!IsDocumentValid(doc))
            {
                return;
            }

            Dictionary<Document, int>? depths = _openTransactionGroupDepths;
            if (depths == null)
            {
                depths = new Dictionary<Document, int>();
                _openTransactionGroupDepths = depths;
            }

            try
            {
                depths[doc] = depths.TryGetValue(doc, out int depth) ? depth + 1 : 1;
            }
            catch (Autodesk.Revit.Exceptions.InvalidObjectException)
            {
                RebuildDepths(docToDecrement: null, out _);
                if (!IsDocumentValid(doc))
                {
                    return;
                }

                depths = _openTransactionGroupDepths ?? (_openTransactionGroupDepths = new Dictionary<Document, int>());
                depths[doc] = depths.TryGetValue(doc, out int depth) ? depth + 1 : 1;
            }
        }

        private static void DecrementOpenTransactionGroupDepth(Document doc)
        {
            Dictionary<Document, int>? depths = _openTransactionGroupDepths;
            if (depths == null || depths.Count == 0)
            {
                _openTransactionGroupDepths = null;
                return;
            }

            if (!IsDocumentValid(doc))
            {
                RebuildDepths(docToDecrement: null, out _);
                return;
            }

            try
            {
                if (depths.TryGetValue(doc, out int depth))
                {
                    if (depth <= 1)
                    {
                        depths.Remove(doc);
                    }
                    else
                    {
                        depths[doc] = depth - 1;
                    }

                    if (depths.Count == 0)
                    {
                        _openTransactionGroupDepths = null;
                        return;
                    }

                    PruneIfAnyInvalid(depths);
                    return;
                }
            }
            catch (Autodesk.Revit.Exceptions.InvalidObjectException)
            {
                RebuildDepths(docToDecrement: doc, out _);
                return;
            }

            PruneIfAnyInvalid(depths);
        }

        private static void PruneIfAnyInvalid(Dictionary<Document, int> depths)
        {
            foreach (KeyValuePair<Document, int> entry in depths)
            {
                if (!IsDocumentValid(entry.Key) || entry.Value <= 0)
                {
                    RebuildDepths(docToDecrement: null, out _);
                    return;
                }
            }
        }

        private static void RebuildDepths(Document? docToDecrement, out bool decremented)
        {
            decremented = false;
            Dictionary<Document, int>? depths = _openTransactionGroupDepths;
            if (depths == null || depths.Count == 0)
            {
                _openTransactionGroupDepths = null;
                return;
            }

            bool docToDecrementValid = docToDecrement != null && IsDocumentValid(docToDecrement);
            Dictionary<Document, int>? retained = null;

            foreach (KeyValuePair<Document, int> entry in depths)
            {
                if (!IsDocumentValid(entry.Key) || entry.Value <= 0)
                {
                    continue;
                }

                int value = entry.Value;
                if (!decremented && docToDecrementValid && AreSameDocument(entry.Key, docToDecrement!))
                {
                    decremented = true;
                    value -= 1;
                    if (value <= 0)
                    {
                        continue;
                    }
                }

                retained ??= new Dictionary<Document, int>();
                try
                {
                    if (retained.TryGetValue(entry.Key, out int existing))
                    {
                        retained[entry.Key] = existing + value;
                    }
                    else
                    {
                        retained[entry.Key] = value;
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidObjectException)
                {
                    // Wrapper invalidated during rebuild; omit stale entry.
                }
            }

            _openTransactionGroupDepths = retained;
        }

        private static bool IsDocumentValid(Document doc)
        {
            try
            {
                return doc.IsValidObject;
            }
            catch (Autodesk.Revit.Exceptions.InvalidObjectException)
            {
                return false;
            }
        }

        private static bool AreSameDocument(Document left, Document right)
        {
            try
            {
                return ReferenceEquals(left, right) || left.Equals(right);
            }
            catch (Autodesk.Revit.Exceptions.InvalidObjectException)
            {
                return false;
            }
        }

        private static void TryRollBackGroupWithoutMasking(TransactionGroup group, string groupName)
        {
            if (group.GetStatus() != TransactionStatus.Started)
            {
                return;
            }

            try
            {
                group.RollBack();
            }
            catch (Exception rollbackEx)
            {
                Debug.WriteLine($"[TransactionGroup] RollBack failed during exception unwinding for '{groupName}': {rollbackEx.Message}");
            }
        }
    }
}
