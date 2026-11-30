using System.Threading;
using Synthetic.Features.SettingsDashboard.Models;

namespace Synthetic.Features.SettingsDashboard.Adapters
{
    /// <summary>
    /// Narrow Revit seam for synchronizing document settings with a linked JSON configuration file.
    /// </summary>
    public interface ISettingsSyncAdapter
    {
        /// <summary>
        /// Pulls synchronized settings from <paramref name="filePath"/> into the bound Revit document.
        /// </summary>
        SyncOperationOutcome PullFromLinkedFile(string filePath, CancellationToken cancellationToken = default);

        /// <summary>
        /// Pushes synchronized settings from the bound Revit document to <paramref name="filePath"/>.
        /// </summary>
        SyncOperationOutcome PushToLinkedFile(string filePath, CancellationToken cancellationToken = default);
    }
}
