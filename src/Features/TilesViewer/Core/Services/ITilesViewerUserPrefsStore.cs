using Synthetic.Features.TilesViewer.Models;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Port for reading and persisting machine-local <see cref="TilesViewerUserPrefs"/>.
    /// </summary>
    public interface ITilesViewerUserPrefsStore
    {
        TilesViewerUserPrefs Load();
        bool TrySave(TilesViewerUserPrefs prefs);
    }
}
