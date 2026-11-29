namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Typed outcome returned by <see cref="ElementUtil.PaintElementFaces"/> and
    /// <see cref="ElementUtil.RemovePaintElementFaces"/> describing geometry presence and per-face invocation counts.
    /// </summary>
    public sealed class ElementFacePaintOutcome
    {
        /// <summary>
        /// Gets a value indicating whether the element returned a non-null <c>GeometryElement</c>.
        /// </summary>
        public bool HasGeometry { get; }

        /// <summary>
        /// Gets the total number of direct top-level faces collected from the element.
        /// </summary>
        public int CollectedFaceCount { get; }

        /// <summary>
        /// Gets the number of collected faces passed to <c>Document.Paint</c> or <c>Document.RemovePaint</c>.
        /// For <see cref="ElementUtil.RemovePaintElementFaces"/>, this equals invocation count
        /// (<see cref="CollectedFaceCount"/>) because <c>Document.RemovePaint</c> is a no-op on unpainted faces.
        /// </summary>
        public int AppliedFaceCount { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ElementFacePaintOutcome"/> class.
        /// </summary>
        /// <param name="hasGeometry">Whether the element exposed non-null geometry.</param>
        /// <param name="collectedFaceCount">Number of direct faces collected from top-level geometry.</param>
        /// <param name="appliedFaceCount">Number of face paint/unpaint operations invoked.</param>
        public ElementFacePaintOutcome(bool hasGeometry, int collectedFaceCount, int appliedFaceCount)
        {
            HasGeometry = hasGeometry;
            CollectedFaceCount = collectedFaceCount;
            AppliedFaceCount = appliedFaceCount;
        }
    }
}
