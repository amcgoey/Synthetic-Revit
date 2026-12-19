using System.Collections.Generic;
using Synthetic.RevitDOM.Models;

namespace Synthetic.RevitDOM.Translation
{
    /// <summary>
    /// Service contract for resolving relationships and dependencies between ObjectModels (POCOs)
    /// without relying on the active Revit Document or native element IDs.
    /// </summary>
    public interface IPocoIdentityService
    {
        /// <summary>
        /// Resolves a single ElementIdModel reference to its matching ElementModel from a candidate pool.
        /// </summary>
        /// <param name="model">The dependency element reference to resolve.</param>
        /// <param name="pool">The pool of candidate element models.</param>
        /// <param name="mode">Whether to use cross-document (default) or same-document identity rules.</param>
        /// <returns>The resolved ElementModel, or null if no match was found.</returns>
        ElementModel? ResolveElement(ElementIdModel model, IEnumerable<ElementModel> pool, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Resolves a collection of ElementIdModel references to their matching ElementModels.
        /// </summary>
        /// <param name="models">The collection of dependency references to resolve.</param>
        /// <param name="pool">The pool of candidate element models.</param>
        /// <param name="mode">Whether to use cross-document (default) or same-document identity rules.</param>
        /// <returns>A collection of successfully resolved ElementModel instances.</returns>
        IEnumerable<ElementModel> ResolveElements(IEnumerable<ElementIdModel> models, IEnumerable<ElementModel> pool, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Determines whether two <see cref="ElementIdModel"/> instances represent the same BIM identity.
        /// </summary>
        bool AreSameIdentity(ElementIdModel? a, ElementIdModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Determines whether two <see cref="ElementModel"/> instances represent the same BIM identity.
        /// </summary>
        bool AreSameIdentity(ElementModel? a, ElementModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Determines whether an <see cref="ElementIdModel"/> reference and an <see cref="ElementModel"/> represent the same BIM identity.
        /// </summary>
        bool AreSameIdentity(ElementIdModel? a, ElementModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);

        /// <summary>
        /// Determines whether an <see cref="ElementModel"/> and an <see cref="ElementIdModel"/> reference represent the same BIM identity.
        /// </summary>
        bool AreSameIdentity(ElementModel? a, ElementIdModel? b, IdentityMatchMode mode = IdentityMatchMode.CrossDocument);
    }
}
