using System;
using System.IO;
using WixToolset.Dtf.WindowsInstaller;

namespace Synthetic.Installer.CustomActions
{
    public static class CustomActions
    {
        private const string TargetPathKey = "TargetPath";
        private const string BackupPathKey = "BackupPath";
        private const string CreatedMarkerPathKey = "CreatedMarkerPath";
        private const string ContentBase64Key = "ContentBase64";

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
