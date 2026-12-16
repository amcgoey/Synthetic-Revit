using System;
using System.Collections.Generic;
using Synthetic.Features.Geolocation.ViewModels;
using Synthetic.Platform.Geolocation;
using Synthetic.Platform.UI;

namespace Synthetic.Features.Geolocation.Services
{
    /// <summary>
    /// WPF implementation of <see cref="IGeolocationAcquirePicker"/> backed by <see cref="SingleItemSelectionWindow"/>.
    /// </summary>
    public sealed class WindowsGeolocationAcquirePicker : IGeolocationAcquirePicker
    {
        private readonly IntPtr _mainWindowHandle;

        public WindowsGeolocationAcquirePicker(IntPtr mainWindowHandle)
        {
            _mainWindowHandle = mainWindowHandle;
        }

        /// <inheritdoc />
        public GeolocationAcquireCandidate? PickCandidate(IReadOnlyList<GeolocationAcquireCandidate> candidates)
        {
            if (candidates == null || candidates.Count == 0 || ProgressCoordinator.SuppressUI)
            {
                return null;
            }

            var vm = new SingleItemSelectionViewModel<GeolocationAcquireCandidate>(
                candidates,
                "Select a loaded linked model or open project with a saved Geolocation Anchor:",
                c => c.DisplayLabel)
            {
                Title = "Acquire Geolocation Anchor"
            };

            var window = new SingleItemSelectionWindow(_mainWindowHandle)
            {
                DataContext = vm
            };

            bool? result = window.ShowDialog();
            return result == true ? vm.SelectedItem : null;
        }
    }
}
