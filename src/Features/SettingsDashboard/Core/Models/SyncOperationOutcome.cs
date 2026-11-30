using System;

namespace Synthetic.Features.SettingsDashboard.Models
{
    /// <summary>
    /// Direction of a settings synchronization operation.
    /// </summary>
    public enum SyncOperationKind
    {
        /// <summary>
        /// Pull settings from the linked JSON file into the active Revit document.
        /// </summary>
        Pull,

        /// <summary>
        /// Push settings from the active Revit document to the linked JSON file.
        /// </summary>
        Push
    }

    /// <summary>
    /// Typed outcome returned by <see cref="Adapters.ISettingsSyncAdapter"/> operations.
    /// </summary>
    public sealed class SyncOperationOutcome
    {
        private SyncOperationOutcome(bool succeeded, SyncOperationKind operationKind, string filePath, string? errorMessage)
        {
            Succeeded = succeeded;
            OperationKind = operationKind;
            FilePath = filePath ?? string.Empty;
            ErrorMessage = errorMessage;
        }

        /// <summary>
        /// Gets a value indicating whether the sync operation succeeded.
        /// </summary>
        public bool Succeeded { get; }

        /// <summary>
        /// Gets the direction of the sync operation.
        /// </summary>
        public SyncOperationKind OperationKind { get; }

        /// <summary>
        /// Gets the linked settings file path targeted by the operation.
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// Gets the error message when <see cref="Succeeded"/> is <c>false</c>.
        /// </summary>
        public string? ErrorMessage { get; }

        /// <summary>
        /// Creates a successful <see cref="SyncOperationOutcome"/>.
        /// </summary>
        public static SyncOperationOutcome Success(SyncOperationKind kind, string filePath)
        {
            return new SyncOperationOutcome(true, kind, filePath, null);
        }

        /// <summary>
        /// Creates a failed <see cref="SyncOperationOutcome"/>.
        /// </summary>
        public static SyncOperationOutcome Failed(SyncOperationKind kind, string filePath, string errorMessage)
        {
            return new SyncOperationOutcome(false, kind, filePath, errorMessage ?? "The settings sync operation failed.");
        }
    }
}
