namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Terminal status of a dispatched Revit turn.
    /// </summary>
    public enum DispatchStatus
    {
        /// <summary>
        /// The operation executed and returned a result.
        /// </summary>
        Succeeded,

        /// <summary>
        /// The operation was cancelled via <see cref="ICoalescedRevitDispatcher{TAdapter}.CancelCurrent"/>,
        /// caller cancellation, or dispatcher disposal.
        /// </summary>
        Cancelled,

        /// <summary>
        /// A queued <see cref="RevitDispatchMode.CoalesceLatest"/> request was replaced by a newer request before execution.
        /// </summary>
        Superseded,

        /// <summary>
        /// The request was rejected because the dispatcher was busy with an incompatible turn.
        /// </summary>
        BusyRejected,

        /// <summary>
        /// Revit denied or timed out raising the underlying external event.
        /// </summary>
        RaiseDenied,

        /// <summary>
        /// The pinned Revit document is no longer valid or has been closed.
        /// </summary>
        DocumentClosed,

        /// <summary>
        /// The currently active Revit document does not match the pinned document.
        /// </summary>
        DocumentMismatch,

        /// <summary>
        /// No valid active Revit document is available.
        /// </summary>
        NoActiveDocument,

        /// <summary>
        /// An unhandled exception occurred while executing the adapter operation.
        /// </summary>
        Faulted
    }
}
