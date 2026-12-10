namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Controls how <see cref="ICoalescedRevitDispatcher{TAdapter}"/> handles concurrent dispatch requests.
    /// </summary>
    public enum RevitDispatchMode
    {
        /// <summary>
        /// Rejects the request with <see cref="DispatchStatus.BusyRejected"/> whenever an active turn or pending slot exists.
        /// Default for database mutations and exports.
        /// </summary>
        RejectIfBusy,

        /// <summary>
        /// Supersedes any unstarted <see cref="CoalesceLatest"/> pending slot or queues behind a non-mutation turn.
        /// Rejected with <see cref="DispatchStatus.BusyRejected"/> if an active or pending <see cref="RejectIfBusy"/> turn exists.
        /// </summary>
        CoalesceLatest
    }
}
