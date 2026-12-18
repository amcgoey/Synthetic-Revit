using System;
using System.IO;
using NUnit.Framework;
using Synthetic.Platform.IO;
using Synthetic.Platform.Settings;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [UnitTest]
    [NonParallelizable]
    public class ConfigRootResolutionTests
    {
        private string? _originalEnvRoot;
        private string? _originalFirmwideSettingsPath;
        private object? _originalAppContextRoot;

        private static object? GetRootData()
        {
#if NETFRAMEWORK
            return AppDomain.CurrentDomain.GetData("SYNTHETIC_ADDIN_ROOT");
#else
            return AppContext.GetData("SYNTHETIC_ADDIN_ROOT");
#endif
        }

        private static void SetRootData(object? value)
        {
#if NETFRAMEWORK
            AppDomain.CurrentDomain.SetData("SYNTHETIC_ADDIN_ROOT", value);
#else
            AppContext.SetData("SYNTHETIC_ADDIN_ROOT", value);
#endif
        }

        [SetUp]
        public void SetUp()
        {
            _originalEnvRoot = Environment.GetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT");
            _originalFirmwideSettingsPath = Environment.GetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH");
            _originalAppContextRoot = GetRootData();
            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", null);
            Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", null);
            SetRootData(null);
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", _originalEnvRoot);
            Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", _originalFirmwideSettingsPath);
            SetRootData(_originalAppContextRoot);
        }

        [Test]
        public void AddinPath_EnvironmentVariableTakesPrecedenceOverAppContextAndAssemblyDir()
        {
            string envDir = Path.Combine(Path.GetTempPath(), "SyntheticEnvRoot");
            string ctxDir = Path.Combine(Path.GetTempPath(), "SyntheticCtxRoot");

            SetRootData(ctxDir);
            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", envDir);

            Assert.AreEqual(envDir, Config.addinPath);
            Assert.AreEqual(Path.Combine(envDir, Config.defaultSettingsFile), Config.defaultSettingsPath);
            Assert.AreEqual(Path.Combine(envDir, Config.defaultSettingsFile), Config.FilePathDefaults());
        }

        [Test]
        public void AddinPath_FallsBackToAppContextWhenEnvVarIsMissingOrWhitespace()
        {
            string ctxDir = Path.Combine(Path.GetTempPath(), "SyntheticCtxRoot");

            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", "   ");
            SetRootData(ctxDir);

            Assert.AreEqual(ctxDir, Config.addinPath);
        }

        [Test]
        public void AddinPath_FallsBackToAssemblyDirectoryWhenBothOverridesAreUnset()
        {
            string expectedAssemblyDir = Path.GetDirectoryName(typeof(Config).Assembly.Location) ?? string.Empty;

            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", null);
            SetRootData("  ");

            Assert.AreEqual(expectedAssemblyDir, Config.addinPath);
        }

        [Test]
        public void DiagnosticLogsDir_ResolvesToLocalAppDataIndependentOfAddinRoot()
        {
            string envDir = Path.Combine(Path.GetTempPath(), "SyntheticEnvRootLogsTest");
            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", envDir);

            string expectedLocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string expectedLogsDir = Path.Combine(expectedLocalAppData, "Synthetic", "Logs");

            string resolvedLogsDir = DiagnosticLogPaths.ResolveLogsDir();
            Assert.AreEqual(expectedLogsDir, resolvedLogsDir);
            Assert.AreNotEqual(envDir, resolvedLogsDir);
            Assert.AreEqual(envDir, Config.addinPath);

            string customLocalAppData = Path.Combine(Path.GetTempPath(), "CustomLocalAppData");
            Assert.AreEqual(
                Path.Combine(customLocalAppData, "Synthetic", "Logs"),
                DiagnosticLogPaths.ResolveLogsDir(customLocalAppData));
        }

        [Test]
        public void Step6ResultsLogPath_ResolvesToLocalAppDataIndependentOfAddinRoot()
        {
            string envDir = Path.Combine(Path.GetTempPath(), "SyntheticEnvRootStep6Test");
            Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", envDir);

            string expectedLocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string expectedLogPath = Path.Combine(
                expectedLocalAppData,
                "Synthetic",
                "Logs",
                "MergeDuplicates_Step6_ExecutionResult.json");

            string resolvedLogPath = DiagnosticLogPaths.GetStep6ResultsLogPath();
            Assert.AreEqual(expectedLogPath, resolvedLogPath);
            Assert.AreNotEqual(envDir, Path.GetDirectoryName(resolvedLogPath));
            Assert.AreEqual(envDir, Config.addinPath);

            string customLocalAppData = Path.Combine(Path.GetTempPath(), "CustomStep6LocalAppData");
            Assert.AreEqual(
                Path.Combine(customLocalAppData, "Synthetic", "Logs", "MergeDuplicates_Step6_ExecutionResult.json"),
                DiagnosticLogPaths.GetStep6ResultsLogPath(customLocalAppData));
        }

        [Test]
        public void DefaultSettingsPath_FirmwideEnvVarIsTerminalOverrideEvenWhenAbsent()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticFirmwideEnvTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string envDir = Path.Combine(tempDir, "EnvRoot");
                string machineOverride = Path.Combine(tempDir, "ProgramData", "SyntheticSettings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(machineOverride)!);
                File.WriteAllText(machineOverride, "{\"Settings\":{}}");

                string absentFirmwidePath = Path.Combine(tempDir, "NonExistent", "SyntheticSettings.json");
                Environment.SetEnvironmentVariable("SYNTHETIC_FIRMWIDE_SETTINGS_PATH", absentFirmwidePath);
                Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", envDir);

                Assert.AreEqual(absentFirmwidePath, Config.ResolveDefaultSettingsPath(machineOverride));
                Assert.AreEqual(absentFirmwidePath, Config.defaultSettingsPath);
                Assert.AreEqual(absentFirmwidePath, Config.FilePathDefaults());
                Assert.IsNull(Config.ReadAppConfig());
            }
            finally
            {
                Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void DefaultSettingsPath_AddinRootEnvVarIsolatesFromMachineWideOverride()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticEnvIsolationTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string envDir = Path.Combine(tempDir, "EnvRoot");
                string machineOverride = Path.Combine(tempDir, "ProgramData", "SyntheticSettings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(machineOverride)!);
                File.WriteAllText(machineOverride, "{\"Settings\":{}}");

                Environment.SetEnvironmentVariable("SYNTHETIC_ADDIN_ROOT", envDir);

                string expectedEnvSettings = Path.Combine(envDir, Config.defaultSettingsFile);
                Assert.AreEqual(expectedEnvSettings, Config.ResolveDefaultSettingsPath(machineOverride));
            }
            finally
            {
                Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void DefaultSettingsPath_UsesMachineWideOverrideWhenPresentWithoutAnchoringAddinPath()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticMachineOverrideTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string payloadRoot = Path.Combine(tempDir, "Payload", "2027");
                string machineOverride = Path.Combine(tempDir, "ProgramData", "Synthetic", "SyntheticSettings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(machineOverride)!);
                File.WriteAllText(machineOverride, "{\"Settings\":{}}");

                SetRootData(payloadRoot);

                Assert.AreEqual(machineOverride, Config.ResolveDefaultSettingsPath(machineOverride));
                Assert.AreEqual(payloadRoot, Config.addinPath);
            }
            finally
            {
                Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void DefaultSettingsPath_FallsBackToPayloadDefaultWhenMachineWideOverrideIsAbsent()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "SyntheticPayloadFallbackTest_" + Guid.NewGuid().ToString("N"));
            string payloadRoot = Path.Combine(tempDir, "Payload", "2027");
            string absentMachineOverride = Path.Combine(tempDir, "ProgramData", "Synthetic", "SyntheticSettings.json");
            SetRootData(payloadRoot);

            Assert.AreEqual(
                Path.Combine(payloadRoot, Config.defaultSettingsFile),
                Config.ResolveDefaultSettingsPath(absentMachineOverride));
        }

        [Test]
        public void WriteAppConfig_ThrowsNotSupportedException()
        {
            Assert.Throws<NotSupportedException>(() => Config.WriteAppConfig(new Config()));
        }
    }
}
