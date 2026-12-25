namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Identifies the 6 redirection phases executed by <c>AliasSwapEngine</c> (ADR 0022).
    /// </summary>
    public enum RedirectionPhase
    {
        /// <summary>
        /// Remapping Group, AssemblyInstance, FamilyInstance symbol, and non-type element type references.
        /// </summary>
        InstanceAndTypeRemapping,

        /// <summary>
        /// Swapping writeable <c>ElementId</c> parameter references across elements and types.
        /// </summary>
        Parameters,

        /// <summary>
        /// Swapping category default material and projection/cut line pattern references.
        /// </summary>
        CategoryDefaultStyles,

        /// <summary>
        /// Swapping compound structure layer material and deck profile references on host types.
        /// </summary>
        CompoundStructures,

        /// <summary>
        /// Swapping view category graphic override pattern references.
        /// </summary>
        ViewCategoryOverrides,

        /// <summary>
        /// Swapping view filter and element-level graphic override pattern references.
        /// </summary>
        ViewFilterAndElementOverrides
    }
}
