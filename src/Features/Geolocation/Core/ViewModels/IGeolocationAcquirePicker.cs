using System.Collections.Generic;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.Geolocation.ViewModels
{
    /// <summary>
    /// UI port for selecting a linked or open Revit model candidate when acquiring geolocation.
    /// </summary>
    public interface IGeolocationAcquirePicker
    {
        /// <summary>
        /// Prompts the user to select a candidate from <paramref name="candidates"/>, or returns <c>null</c> if cancelled.
        /// </summary>
        GeolocationAcquireCandidate? PickCandidate(IReadOnlyList<GeolocationAcquireCandidate> candidates);
    }
}
