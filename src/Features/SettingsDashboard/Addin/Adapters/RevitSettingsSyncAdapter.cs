using System;
using System.IO;
using System.Threading;
using Autodesk.Revit.DB;
using Synthetic.Features.SettingsDashboard.Models;
using Synthetic.Platform.Settings;

namespace Synthetic.Features.SettingsDashboard.Adapters
{
    /// <summary>
    /// Live Revit implementation of <see cref="ISettingsSyncAdapter"/> backed by <see cref="SettingsManager"/>.
    /// </summary>
    public sealed class RevitSettingsSyncAdapter : ISettingsSyncAdapter
    {
        private readonly Document _doc;

        /// <summary>
        /// Initializes a new instance of the <see cref="RevitSettingsSyncAdapter"/> class.
        /// </summary>
        /// <param name="doc">The active Revit document.</param>
        public RevitSettingsSyncAdapter(Document doc)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        }

        /// <inheritdoc />
        public SyncOperationOutcome PullFromLinkedFile(string filePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                return SyncOperationOutcome.Failed(
                    SyncOperationKind.Pull,
                    filePath ?? string.Empty,
                    "The linked settings file no longer exists.");
            }

            try
            {
                SettingsManager.PullFromLinkedFile(_doc, filePath);
                return SyncOperationOutcome.Success(SyncOperationKind.Pull, filePath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return SyncOperationOutcome.Failed(
                    SyncOperationKind.Pull,
                    filePath,
                    $"Failed to pull settings: {ex.Message}");
            }
        }

        /// <inheritdoc />
        public SyncOperationOutcome PushToLinkedFile(string filePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(filePath))
            {
                return SyncOperationOutcome.Failed(
                    SyncOperationKind.Push,
                    string.Empty,
                    "File path cannot be null or empty.");
            }

            try
            {
                SettingsManager.PushToLinkedFile(_doc, filePath);
                return SyncOperationOutcome.Success(SyncOperationKind.Push, filePath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return SyncOperationOutcome.Failed(
                    SyncOperationKind.Push,
                    filePath,
                    $"Failed to push settings: {ex.Message}");
            }
        }
    }
}
