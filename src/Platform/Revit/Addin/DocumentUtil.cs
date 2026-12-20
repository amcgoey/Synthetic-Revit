using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using eTransmitForRevitDB;
using Application = Autodesk.Revit.ApplicationServices.Application;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Utility methods for interacting with Revit <see cref="Document"/> objects.
    /// </summary>
    public class DocumentUtil
    {
        /// <summary>
        /// Opens an RVT Revit file as detached.
        /// </summary>
        /// <param name="path">Autodesk.Revit.DB.ModelPath object pointing to the Revit file to open.</param>
        /// <param name="uiApp">The Autodesk.Revit.UI.UIApplication object to open the file in.</param>
        /// <returns>The Autodesk.Revit.DB.Document object of the opened document.</returns>
        public static Document? OpenRvtDetached(ModelPath path, UIApplication uiApp)
        {
            Document? doc = null;

            try
            {
                string pathString = ModelPathUtils.ConvertModelPathToUserVisiblePath(path);
                BasicFileInfo fileInfo = BasicFileInfo.Extract(pathString);
            }
            catch { }

            return doc;
        }

        /// <summary>
        /// Retrieves the file path of the document depending on if the file is a cloud model, workshared or just a regular project.
        /// </summary>
        /// <param name="document">An Autodesk.Revit.DB.Document object.</param>
        /// <returns>A string of the path to the document.</returns>
        public static string? GetFilePath(Document document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));

            if (document.IsModelInCloud)
            {
                ModelPath? cloudPath = document.GetCloudModelPath();
                return cloudPath != null
                    ? ModelPathUtils.ConvertModelPathToUserVisiblePath(cloudPath)
                    : document.PathName;
            }

            if (document.IsWorkshared)
            {
                ModelPath? centralPath = document.GetWorksharingCentralModelPath();
                return centralPath != null && !centralPath.Empty
                    ? ModelPathUtils.ConvertModelPathToUserVisiblePath(centralPath)
                    : document.PathName;
            }

            return document.PathName;
        }

        /// <summary>
        /// Retrieves the folder path of the document depending on if the file is a cloud model, workshared or just a regular project.
        /// </summary>
        /// <param name="document">An Autodesk.Revit.DB.Document object.</param>
        /// <returns>A string of the folder path to the document, or <c>null</c> for unsaved or cloud models.</returns>
        public static string? GetFolderPath(Document document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));

            if (document.IsModelInCloud)
            {
                return null;
            }

            string? fullPath = GetFilePath(document);
            return !string.IsNullOrEmpty(fullPath) ? Path.GetDirectoryName(fullPath) : null;
        }

        /// <summary>
        /// Using eTransmit, purges the model.
        /// </summary>
        /// <param name="app">The Revit Application.</param>
        /// <param name="doc">Revit Document object.</param>
        /// <returns>True if purge was successful.</returns>
        public static bool Purge(Application app, Document doc)
        {
            ETransmitAssemblyResolver.EnsureRegistered();
            return PurgeCore(app, doc);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool PurgeCore(Application app, Document doc)
        {
            if (app == null) throw new ArgumentNullException(nameof(app));
            if (doc == null) throw new ArgumentNullException(nameof(doc));

            eTransmitUpgradeOMatic? upgrader = null;
            try
            {
                upgrader = new eTransmitUpgradeOMatic(app);
                UpgradeFailureType result = upgrader.purgeUnused(doc);
                return result == UpgradeFailureType.UpgradeSucceeded;
            }
            finally
            {
                try
                {
                    upgrader?.stopProcessingErrors();
                }
                catch (Exception cleanupEx)
                {
                    LogPurgeCleanupWarning(app, cleanupEx);
                }
            }
        }

        private static void LogPurgeCleanupWarning(Application app, Exception cleanupEx)
        {
            string sanitizedMessage = (cleanupEx.Message ?? string.Empty)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();

            string line = $"[PURGE_WARNING] Failed to stop eTransmit error processing ({cleanupEx.GetType().FullName}): {sanitizedMessage}";
            try
            {
                app.WriteJournalComment(line, false);
            }
            catch (Exception journalEx)
            {
                Trace.WriteLine($"{line} (journal write failed: {journalEx.Message})");
            }
        }
    }
}
