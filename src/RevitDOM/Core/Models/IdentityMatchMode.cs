namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Controls whether contextual 5-step Identity Comparison trusts document-local
    /// positive ElementIds and treats distinct non-empty UniqueIds as hard mismatches.
    /// </summary>
    public enum IdentityMatchMode
    {
        /// <summary>
        /// Default cross-document transfer mode: skips positive ElementIds (&gt; 0) and
        /// falls through distinct non-empty UniqueIds to Name/Alias matching.
        /// </summary>
        CrossDocument = 0,

        /// <summary>
        /// Opt-in same-document lookup mode: matches positive ElementIds (&gt; 0) and
        /// rejects distinct non-empty UniqueIds immediately.
        /// </summary>
        SameDocument = 1
    }
}
