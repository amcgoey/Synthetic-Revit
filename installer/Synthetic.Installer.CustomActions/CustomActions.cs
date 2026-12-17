using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using WixToolset.Dtf.WindowsInstaller;

namespace Synthetic.Installer.CustomActions
{
    public static class CustomActions
    {
        private const string TargetPathKey = "TargetPath";
        private const string BackupPathKey = "BackupPath";
        private const string CreatedMarkerPathKey = "CreatedMarkerPath";
        private const string ContentBase64Key = "ContentBase64";
        private const string FirmwideValidProperty = "FIRMWIDE_SETTINGS_VALID";
        private const string FirmwideErrorProperty = "FIRMWIDE_SETTINGS_ERROR";

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [CustomAction]
        public static ActionResult BrowseFirmwideSettings(Session session)
        {
            var initialPath = (session["FIRMWIDE_SETTINGS_FILE"] ?? string.Empty).Trim();
            var ownerHwnd = GetForegroundWindow();
            string? selectedPath = null;

            var staThread = new Thread(() =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Select Firmwide SyntheticSettings.json",
                    Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };

                if (!string.IsNullOrEmpty(initialPath))
                {
                    var dir = Directory.Exists(initialPath) ? initialPath : Path.GetDirectoryName(initialPath);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        dialog.InitialDirectory = dir;
                    }
                    if (File.Exists(initialPath))
                    {
                        dialog.FileName = Path.GetFileName(initialPath);
                    }
                }

                IWin32Window? owner = ownerHwnd != IntPtr.Zero ? new Win32WindowWrapper(ownerHwnd) : null;
                var result = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
                if (result == DialogResult.OK)
                {
                    selectedPath = dialog.FileName;
                }
            });

            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            staThread.Join();

            if (!string.IsNullOrEmpty(selectedPath))
            {
                session["FIRMWIDE_SETTINGS_FILE"] = selectedPath;
                ApplyUiValidationState(session, selectedPath);
                session.Log($"BrowseFirmwideSettings: Selected '{selectedPath}'.");
            }

            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult ValidateFirmwideSettings(Session session)
        {
            var rawPath = session["FIRMWIDE_SETTINGS_FILE"];
            ApplyUiValidationState(session, rawPath);
            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult CheckRevitFeaturesSelected(Session session)
        {
            var revitFeatureNames = new[] { "Revit2023", "Revit2024", "Revit2025", "Revit2026", "Revit2027" };
            var anySelected = false;

            foreach (var featureName in revitFeatureNames)
            {
                var feature = session.Features[featureName];
                if (feature == null)
                {
                    continue;
                }

                if (WillFeatureBeInstalled(feature.CurrentState, feature.RequestState))
                {
                    anySelected = true;
                    break;
                }
            }

            session["SYNTHETIC_HAS_REVIT"] = anySelected ? "1" : "0";
            session.Log($"CheckRevitFeaturesSelected: SYNTHETIC_HAS_REVIT={session["SYNTHETIC_HAS_REVIT"]}.");
            return ActionResult.Success;
        }

        internal static bool WillFeatureBeInstalled(InstallState currentState, InstallState requestState)
        {
            if (requestState == InstallState.Local)
            {
                return true;
            }

            return currentState == InstallState.Local && requestState == InstallState.Unknown;
        }

        private static void ApplyUiValidationState(Session session, string? rawPath)
        {
            var validation = FirmwideSettingsService.ValidateOptionalPath(rawPath);
            if (validation.IsSuccess)
            {
                session[FirmwideValidProperty] = "1";
                session[FirmwideErrorProperty] = string.Empty;
                session.Log("ValidateFirmwideSettings: Valid (or blank for generic defaults).");
            }
            else
            {
                var errorMessage = validation.ErrorMessage ?? "Invalid Firmwide Settings file.";
                session[FirmwideValidProperty] = "0";
                session[FirmwideErrorProperty] = errorMessage;
                session.Log("ValidateFirmwideSettings: Invalid - " + errorMessage);
            }
        }

        private sealed class Win32WindowWrapper : IWin32Window
        {
            public IntPtr Handle { get; }

            public Win32WindowWrapper(IntPtr handle)
            {
                Handle = handle;
            }
        }

        [CustomAction]
        public static ActionResult StageFirmwideSettings(Session session)
        {
            var rawPath = session["FIRMWIDE_SETTINGS_FILE"];
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                session.Log("StageFirmwideSettings: FIRMWIDE_SETTINGS_FILE is empty; skipping override staging.");
                return ActionResult.Success;
            }

            var validation = FirmwideSettingsService.ValidateAndRead(rawPath);
            if (!validation.IsSuccess || validation.Content == null)
            {
                var errorMessage = validation.ErrorMessage ?? "FIRMWIDE_SETTINGS_FILE validation failed.";
                session.Log("StageFirmwideSettings ERROR: " + errorMessage);
                using (var record = new Record(1))
                {
                    record.SetString(0, errorMessage);
                    session.Message(InstallMessage.Error, record);
                }
                return ActionResult.Failure;
            }

            var dataDir = ResolveSyntheticDataDir(session);
            var targetPath = Path.Combine(dataDir, "SyntheticSettings.json");
            var suffix = Guid.NewGuid().ToString("N");
            var backupPath = Path.Combine(dataDir, $"SyntheticSettings.json.msi-bak.{suffix}");
            var createdMarkerPath = backupPath + ".created";

            var rollbackData = new CustomActionData
            {
                { TargetPathKey, targetPath },
                { BackupPathKey, backupPath },
                { CreatedMarkerPathKey, createdMarkerPath }
            };
            session["RollbackFirmwideSettings"] = rollbackData.ToString();

            var writeData = new CustomActionData
            {
                { TargetPathKey, targetPath },
                { BackupPathKey, backupPath },
                { CreatedMarkerPathKey, createdMarkerPath },
                { ContentBase64Key, Convert.ToBase64String(validation.Content) }
            };
            session["WriteFirmwideSettings"] = writeData.ToString();

            var commitData = new CustomActionData
            {
                { BackupPathKey, backupPath },
                { CreatedMarkerPathKey, createdMarkerPath }
            };
            session["CommitFirmwideSettings"] = commitData.ToString();

            session.Log($"StageFirmwideSettings: Staged {validation.Content.Length} bytes for '{targetPath}'.");
            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult WriteFirmwideSettings(Session session)
        {
            var data = session.CustomActionData;
            if (!data.ContainsKey(TargetPathKey) || !data.ContainsKey(ContentBase64Key))
            {
                session.Log("WriteFirmwideSettings: No staged Firmwide Settings payload; skipping.");
                return ActionResult.Success;
            }

            try
            {
                var targetPath = data[TargetPathKey];
                var backupPath = data[BackupPathKey];
                var createdMarkerPath = data[CreatedMarkerPathKey];
                var content = Convert.FromBase64String(data[ContentBase64Key]);

                FirmwideSettingsService.Apply(content, targetPath, backupPath, createdMarkerPath);
                session.Log($"WriteFirmwideSettings: Wrote '{targetPath}' ({content.Length} bytes).");
                return ActionResult.Success;
            }
            catch (Exception ex)
            {
                session.Log("WriteFirmwideSettings ERROR: " + ex);
                return ActionResult.Failure;
            }
        }

        [CustomAction]
        public static ActionResult RollbackFirmwideSettings(Session session)
        {
            var data = session.CustomActionData;
            if (!data.ContainsKey(TargetPathKey) || !data.ContainsKey(BackupPathKey) || !data.ContainsKey(CreatedMarkerPathKey))
            {
                return ActionResult.Success;
            }

            try
            {
                FirmwideSettingsService.Rollback(
                    data[TargetPathKey],
                    data[BackupPathKey],
                    data[CreatedMarkerPathKey]);
                session.Log("RollbackFirmwideSettings: Completed.");
            }
            catch (Exception ex)
            {
                session.Log("RollbackFirmwideSettings WARNING: " + ex);
            }

            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult CommitFirmwideSettings(Session session)
        {
            var data = session.CustomActionData;
            if (!data.ContainsKey(BackupPathKey) || !data.ContainsKey(CreatedMarkerPathKey))
            {
                return ActionResult.Success;
            }

            try
            {
                FirmwideSettingsService.Commit(data[BackupPathKey], data[CreatedMarkerPathKey]);
                session.Log("CommitFirmwideSettings: Cleaned up backup/marker files.");
            }
            catch (Exception ex)
            {
                session.Log("CommitFirmwideSettings WARNING: " + ex);
            }

            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult RemoveFirmwideSettings(Session session)
        {
            var data = session.CustomActionData;
            if (!data.ContainsKey(TargetPathKey))
            {
                return ActionResult.Success;
            }

            try
            {
                var targetPath = data[TargetPathKey];
                FirmwideSettingsService.Remove(targetPath);
                session.Log($"RemoveFirmwideSettings: Removed '{targetPath}' and cleaned empty directory.");
            }
            catch (Exception ex)
            {
                session.Log("RemoveFirmwideSettings WARNING: " + ex);
            }

            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult NormalizeGoogleMapsApiKey(Session session)
        {
            var normalized = GoogleMapsRegistryService.NormalizeApiKey(session["GOOGLE_MAPS_API_KEY"]);
            session["GOOGLE_MAPS_API_KEY"] = normalized;
            session.Log(string.IsNullOrEmpty(normalized)
                ? "NormalizeGoogleMapsApiKey: GOOGLE_MAPS_API_KEY is empty; existing key (if any) will be preserved."
                : "NormalizeGoogleMapsApiKey: GOOGLE_MAPS_API_KEY normalized (value redacted).");
            return ActionResult.Success;
        }

        [CustomAction]
        public static ActionResult WriteGoogleMapsApiKey(Session session)
        {
            var rawKey = session["CustomActionData"];
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                session.Log("WriteGoogleMapsApiKey: No effective API key provided; skipping.");
                return ActionResult.Success;
            }

            try
            {
                var written = GoogleMapsRegistryService.WriteApiKey(rawKey);
                session.Log(written
                    ? "WriteGoogleMapsApiKey: Updated 64-bit HKLM\\SOFTWARE\\Synthetic\\GoogleMaps\\ApiKey (value redacted)."
                    : "WriteGoogleMapsApiKey: Normalized API key was empty; skipping.");
                return ActionResult.Success;
            }
            catch (Exception ex)
            {
                session.Log("WriteGoogleMapsApiKey ERROR: " + ex);
                return ActionResult.Failure;
            }
        }

        [CustomAction]
        public static ActionResult RemoveGoogleMapsRegistry(Session session)
        {
            try
            {
                GoogleMapsRegistryService.RemoveGoogleMapsKey();
                session.Log("RemoveGoogleMapsRegistry: Removed 64-bit HKLM\\SOFTWARE\\Synthetic\\GoogleMaps.");
            }
            catch (Exception ex)
            {
                session.Log("RemoveGoogleMapsRegistry WARNING: " + ex);
            }

            return ActionResult.Success;
        }

        private static string ResolveSyntheticDataDir(Session session)
        {
            var dir = session["SyntheticDataDir"];
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Synthetic");
        }
    }
}
