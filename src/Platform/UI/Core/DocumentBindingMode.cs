namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Controls how a modeless dispatcher validates the active Revit document before invoking an adapter turn.
    /// </summary>
    public enum DocumentBindingMode
    {
        /// <summary>
        /// Requires the active Revit document to match the document pinned at dispatcher construction.
        /// </summary>
        PinnedDocument,

        /// <summary>
        /// Accepts whichever valid Revit document is currently active on the Revit UI thread.
        /// </summary>
        ActiveDocument
    }
}
