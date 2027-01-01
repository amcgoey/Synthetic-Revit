using Autodesk.Revit.DB;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Shared <see cref="IFamilyLoadOptions"/> presets and factory methods for loading families
    /// without duplicating slice-local callback implementations.
    /// </summary>
    public static class FamilyLoadOptions
    {
        /// <summary>
        /// Gets a cached preset that overwrites existing parameter values, prefers
        /// <see cref="FamilySource.Family"/> for shared families, and allows overwriting families in use.
        /// </summary>
        public static IFamilyLoadOptions OverwriteParameters { get; } = Create(overwriteParameterValues: true);

        /// <summary>
        /// Gets a cached preset that preserves existing parameter values, prefers
        /// <see cref="FamilySource.Family"/> for shared families, and allows overwriting families in use.
        /// </summary>
        public static IFamilyLoadOptions PreserveParameters { get; } = Create(overwriteParameterValues: false);

        /// <summary>
        /// Creates an immutable <see cref="IFamilyLoadOptions"/> instance with the specified load behavior.
        /// </summary>
        /// <param name="overwriteParameterValues">
        /// <c>true</c> to overwrite existing parameter values in the target document; <c>false</c> to preserve them.
        /// </param>
        /// <param name="sharedFamilySource">
        /// Source to use when a shared nested family already exists in the target document.
        /// </param>
        /// <param name="allowOverwriteWhenInUse">
        /// <c>true</c> to proceed when the family is already in use; <c>false</c> to cancel loading in that case.
        /// </param>
        /// <returns>An immutable <see cref="IFamilyLoadOptions"/> instance.</returns>
        public static IFamilyLoadOptions Create(
            bool overwriteParameterValues,
            FamilySource sharedFamilySource = FamilySource.Family,
            bool allowOverwriteWhenInUse = true)
        {
            return new ConfigurableFamilyLoadOptions(
                overwriteParameterValues,
                sharedFamilySource,
                allowOverwriteWhenInUse);
        }

        private sealed class ConfigurableFamilyLoadOptions : IFamilyLoadOptions
        {
            private readonly bool _overwriteParameterValues;
            private readonly FamilySource _sharedFamilySource;
            private readonly bool _allowOverwriteWhenInUse;

            public ConfigurableFamilyLoadOptions(
                bool overwriteParameterValues,
                FamilySource sharedFamilySource,
                bool allowOverwriteWhenInUse)
            {
                _overwriteParameterValues = overwriteParameterValues;
                _sharedFamilySource = sharedFamilySource;
                _allowOverwriteWhenInUse = allowOverwriteWhenInUse;
            }

            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = _overwriteParameterValues;
                return !familyInUse || _allowOverwriteWhenInUse;
            }

            public bool OnSharedFamilyFound(
                Family sharedFamily,
                bool familyInUse,
                out FamilySource source,
                out bool overwriteParameterValues)
            {
                source = _sharedFamilySource;
                overwriteParameterValues = _overwriteParameterValues;
                return !familyInUse || _allowOverwriteWhenInUse;
            }
        }
    }
}
