using System;
using System.Collections.Generic;

namespace Synthetic.Features.FamilyManagement.Utilities
{
    /// <summary>
    /// Records an isolated per-family failure encountered during annotation family reinsertion.
    /// </summary>
    public sealed class AnnotationReinsertError
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="AnnotationReinsertError"/> class.
        /// </summary>
        public AnnotationReinsertError(string familyName, string errorMessage)
        {
            FamilyName = familyName ?? string.Empty;
            ErrorMessage = errorMessage ?? string.Empty;
        }

        /// <summary>
        /// Gets the name of the family that failed to reload.
        /// </summary>
        public string FamilyName { get; }

        /// <summary>
        /// Gets the error message describing why the reload failed.
        /// </summary>
        public string ErrorMessage { get; }
    }

    /// <summary>
    /// Typed outcome returned by <see cref="AnnotationFamilyReinserter.ForceReinsertAnnotation"/>.
    /// </summary>
    public sealed class AnnotationReinsertOutcome
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="AnnotationReinsertOutcome"/> class.
        /// </summary>
        public AnnotationReinsertOutcome(
            IReadOnlyList<string>? reloadedFamilies = null,
            IReadOnlyList<AnnotationReinsertError>? errors = null,
            string? worksetCheckoutError = null,
            bool wasCancelled = false)
        {
            ReloadedFamilies = reloadedFamilies ?? Array.Empty<string>();
            Errors = errors ?? Array.Empty<AnnotationReinsertError>();
            WorksetCheckoutError = worksetCheckoutError;
            WasCancelled = wasCancelled;
        }

        /// <summary>
        /// Gets the names of annotation families that were successfully reloaded.
        /// </summary>
        public IReadOnlyList<string> ReloadedFamilies { get; }

        /// <summary>
        /// Gets the per-family error records for families that failed to reload.
        /// </summary>
        public IReadOnlyList<AnnotationReinsertError> Errors { get; }

        /// <summary>
        /// Gets the workset checkout error message if batch checkout failed before reloading.
        /// </summary>
        public string? WorksetCheckoutError { get; }

        /// <summary>
        /// Gets a value indicating whether the operation was cancelled and rolled back.
        /// </summary>
        public bool WasCancelled { get; }

        /// <summary>
        /// Gets a value indicating whether any workset checkout or per-family errors occurred.
        /// </summary>
        public bool HasErrors => !string.IsNullOrEmpty(WorksetCheckoutError) || Errors.Count > 0;
    }
}
