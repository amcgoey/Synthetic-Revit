using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Platform.GoogleMaps;

namespace Synthetic.Features.TilesViewer.Commands
{
    /// <summary>
    /// Enables the 3D Tiles Viewer ribbon button only when a non-family Revit project document is open
    /// and a workstation Google Maps API key is configured.
    /// </summary>
    public sealed class TilesViewerCommandAvailability : IExternalCommandAvailability
    {
        private readonly IGoogleMapsConfigProvider _configProvider;

        public TilesViewerCommandAvailability()
            : this(WorkstationGoogleMapsConfigProvider.Shared)
        {
        }

        internal TilesViewerCommandAvailability(IGoogleMapsConfigProvider configProvider)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
        }

        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
        {
            Document? doc = applicationData?.ActiveUIDocument?.Document;
            return IsAvailableForDocument(doc);
        }

        internal bool IsAvailableForDocument(Document? doc)
        {
            if (doc == null || !doc.IsValidObject || doc.IsFamilyDocument)
            {
                return false;
            }

            return _configProvider.GetConfig().IsConfigured;
        }
    }
}
