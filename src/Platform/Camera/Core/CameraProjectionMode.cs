namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Projection modes supported for synchronized Revit 3D camera views.
    /// </summary>
    public enum CameraProjectionMode
    {
        /// <summary>
        /// Standard three-point perspective projection.
        /// </summary>
        ThreePoint = 0,

        /// <summary>
        /// Architectural two-point perspective projection (leveled horizon with vertical lens shift).
        /// </summary>
        TwoPoint = 1,

        /// <summary>
        /// Parallel orthographic projection.
        /// </summary>
        Orthographic = 2
    }

    /// <summary>
    /// Primary axis used to drive a perspective viewer's field of view.
    /// </summary>
    public enum CameraFovMode
    {
        /// <summary>
        /// Lock horizontal field of view (Enscape-parity default).
        /// </summary>
        Hfov = 0,

        /// <summary>
        /// Lock vertical field of view (Revit native crop matching).
        /// </summary>
        Vfov = 1
    }
}
