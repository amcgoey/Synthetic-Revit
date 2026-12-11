using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using Synthetic.Installer.CustomActions;
using WixToolset.Dtf.WindowsInstaller;

namespace Synthetic.Installer.CustomActions.Tests
{
    [TestFixture]
    public class FirmwideSettingsServiceTests
    {
        private string _tempDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SyntheticCaTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [Test]
        public void ValidateAndRead_ValidJsonFile_ReturnsSuccessAndExactBytes()
        {
            var filePath = Path.Combine(_tempDir, "SyntheticSettings.json");
            var expectedBytes = Encoding.UTF8.GetBytes("{\"Settings\":{\"Worksets\":{\"WorksetFile\":\"Firm.xlsx\"}}}");
            File.WriteAllBytes(filePath, expectedBytes);

            var result = FirmwideSettingsService.ValidateAndRead(filePath);

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.ErrorMessage, Is.Null.Or.Empty);
            Assert.That(result.Content, Is.EqualTo(expectedBytes));
        }

        [Test]
        public void ValidateAndRead_ValidJsonWithUtf8Bom_ReturnsSuccess()
        {
            var filePath = Path.Combine(_tempDir, "BomSettings.json");
            var bom = Encoding.UTF8.GetPreamble();
            var body = Encoding.UTF8.GetBytes("{\"Settings\":{}}");
            var bytes = new byte[bom.Length + body.Length];
            Buffer.BlockCopy(bom, 0, bytes, 0, bom.Length);
            Buffer.BlockCopy(body, 0, bytes, bom.Length, body.Length);
            File.WriteAllBytes(filePath, bytes);

            var result = FirmwideSettingsService.ValidateAndRead(filePath);

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Content, Is.EqualTo(bytes));
        }

        [TestCase("SyntheticSettings.json")]
        [TestCase(@"relative\SyntheticSettings.json")]
        [TestCase(@"\SyntheticSettings.json")]
        public void ValidateAndRead_NonRootedPath_ReturnsFailure(string path)
        {
            var result = FirmwideSettingsService.ValidateAndRead(path);

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("rooted"));
        }

        [Test]
        public void ValidateAndRead_DirectoryPath_ReturnsFailure()
        {
            var result = FirmwideSettingsService.ValidateAndRead(_tempDir);

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("directory"));
        }

        [Test]
        public void ValidateAndRead_MissingFile_ReturnsFailure()
        {
            var missingPath = Path.Combine(_tempDir, "DoesNotExist.json");

            var result = FirmwideSettingsService.ValidateAndRead(missingPath);

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("not found"));
        }

        [Test]
        public void ValidateAndRead_LockedUnreadableFile_ReturnsFailure()
        {
            var lockedPath = Path.Combine(_tempDir, "Locked.json");
            using (var fs = new FileStream(lockedPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes("{}");
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush();

                var result = FirmwideSettingsService.ValidateAndRead(lockedPath);

                Assert.That(result.IsSuccess, Is.False);
                Assert.That(result.ErrorMessage, Does.Contain("could not be read"));
            }
        }

        [TestCase("")]
        [TestCase("   \r\n  ")]
        [TestCase("{ \"Settings\": ")]
        [TestCase("{\"a\":1} trailing")]
        [TestCase("not json at all")]
        public void ValidateAndRead_MalformedOrEmptyJson_ReturnsFailure(string content)
        {
            var filePath = Path.Combine(_tempDir, "Bad.json");
            File.WriteAllText(filePath, content, Encoding.UTF8);

            var result = FirmwideSettingsService.ValidateAndRead(filePath);

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("invalid JSON"));
        }

        [Test]
        public void Apply_NoPriorFile_WritesTargetAndRollbackDeletesIt()
        {
            var dataDir = Path.Combine(_tempDir, "ProgramDataSynthetic");
            var targetPath = Path.Combine(dataDir, "SyntheticSettings.json");
            var backupPath = Path.Combine(dataDir, "SyntheticSettings.json.msi-bak");
            var markerPath = backupPath + ".created";
            var content = Encoding.UTF8.GetBytes("{\"Settings\":{\"New\":true}}");

            FirmwideSettingsService.Apply(content, targetPath, backupPath, markerPath);

            Assert.That(File.Exists(targetPath), Is.True);
            Assert.That(File.ReadAllBytes(targetPath), Is.EqualTo(content));
            Assert.That(File.Exists(backupPath), Is.False);
            Assert.That(File.Exists(markerPath), Is.True);

            FirmwideSettingsService.Rollback(targetPath, backupPath, markerPath);

            Assert.That(File.Exists(targetPath), Is.False);
            Assert.That(File.Exists(markerPath), Is.False);
        }

        [Test]
        public void Apply_PriorFileExists_OverwritesAndRollbackRestoresPrior()
        {
            var dataDir = Path.Combine(_tempDir, "ProgramDataSynthetic");
            Directory.CreateDirectory(dataDir);
            var targetPath = Path.Combine(dataDir, "SyntheticSettings.json");
            var backupPath = Path.Combine(dataDir, "SyntheticSettings.json.msi-bak");
            var markerPath = backupPath + ".created";

            var priorContent = Encoding.UTF8.GetBytes("{\"Settings\":{\"Prior\":1}}");
            var newContent = Encoding.UTF8.GetBytes("{\"Settings\":{\"New\":2}}");
            File.WriteAllBytes(targetPath, priorContent);

            FirmwideSettingsService.Apply(newContent, targetPath, backupPath, markerPath);

            Assert.That(File.ReadAllBytes(targetPath), Is.EqualTo(newContent));
            Assert.That(File.Exists(backupPath), Is.True);
            Assert.That(File.ReadAllBytes(backupPath), Is.EqualTo(priorContent));
            Assert.That(File.Exists(markerPath), Is.False);

            FirmwideSettingsService.Rollback(targetPath, backupPath, markerPath);

            Assert.That(File.Exists(targetPath), Is.True);
            Assert.That(File.ReadAllBytes(targetPath), Is.EqualTo(priorContent));
            Assert.That(File.Exists(backupPath), Is.False);
        }

        [Test]
        public void Commit_CleansUpBackupAndMarkerFiles()
        {
            var dataDir = Path.Combine(_tempDir, "ProgramDataSynthetic");
            Directory.CreateDirectory(dataDir);
            var targetPath = Path.Combine(dataDir, "SyntheticSettings.json");
            var backupPath = Path.Combine(dataDir, "SyntheticSettings.json.msi-bak");
            var markerPath = backupPath + ".created";

            File.WriteAllText(targetPath, "{\"Settings\":{}}");
            FirmwideSettingsService.Apply(Encoding.UTF8.GetBytes("{\"Settings\":{\"Updated\":true}}"), targetPath, backupPath, markerPath);

            Assert.That(File.Exists(backupPath), Is.True);

            FirmwideSettingsService.Commit(backupPath, markerPath);

            Assert.That(File.Exists(targetPath), Is.True);
            Assert.That(File.Exists(backupPath), Is.False);
            Assert.That(File.Exists(markerPath), Is.False);
        }

        [Test]
        public void Remove_DeletesTargetAndEmptyParentDirectory()
        {
            var dataDir = Path.Combine(_tempDir, "ProgramDataSynthetic");
            Directory.CreateDirectory(dataDir);
            var targetPath = Path.Combine(dataDir, "SyntheticSettings.json");
            File.WriteAllText(targetPath, "{}");

            FirmwideSettingsService.Remove(targetPath);

            Assert.That(File.Exists(targetPath), Is.False);
            Assert.That(Directory.Exists(dataDir), Is.False);
        }

        [Test]
        public void Remove_LeavesDirectoryIntactWhenOtherFilesExist()
        {
            var dataDir = Path.Combine(_tempDir, "ProgramDataSynthetic");
            Directory.CreateDirectory(dataDir);
            var targetPath = Path.Combine(dataDir, "SyntheticSettings.json");
            var otherFile = Path.Combine(dataDir, "keep.txt");
            File.WriteAllText(targetPath, "{}");
            File.WriteAllText(otherFile, "keep");

            FirmwideSettingsService.Remove(targetPath);

            Assert.That(File.Exists(targetPath), Is.False);
            Assert.That(Directory.Exists(dataDir), Is.True);
            Assert.That(File.Exists(otherFile), Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   \t  ")]
        public void ValidateOptionalPath_BlankOrWhitespace_ReturnsSuccessWithEmptyContent(string? rawPath)
        {
            var result = FirmwideSettingsService.ValidateOptionalPath(rawPath);

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.ErrorMessage, Is.Null.Or.Empty);
            Assert.That(result.Content, Is.Not.Null);
            Assert.That(result.Content!, Is.Empty);
        }

        [Test]
        public void ValidateOptionalPath_InvalidNonBlankPath_ReturnsFailure()
        {
            var missingPath = Path.Combine(_tempDir, "MissingFirm.json");

            var result = FirmwideSettingsService.ValidateOptionalPath(missingPath);

            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("not found"));
        }

        [Test]
        public void ValidateOptionalPath_ValidJsonFile_ReturnsSuccessWithBytes()
        {
            var filePath = Path.Combine(_tempDir, "Firm.json");
            var expectedBytes = Encoding.UTF8.GetBytes("{\"Settings\":{\"Worksets\":{}}}");
            File.WriteAllBytes(filePath, expectedBytes);

            var result = FirmwideSettingsService.ValidateOptionalPath(filePath);

            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Content, Is.EqualTo(expectedBytes));
        }

        [TestCase(InstallState.Absent, InstallState.Local, ExpectedResult = true)]
        [TestCase(InstallState.Absent, InstallState.Absent, ExpectedResult = false)]
        [TestCase(InstallState.Absent, InstallState.Unknown, ExpectedResult = false)]
        [TestCase(InstallState.Local, InstallState.Unknown, ExpectedResult = true)]
        [TestCase(InstallState.Local, InstallState.Absent, ExpectedResult = false)]
        [TestCase(InstallState.Local, InstallState.Local, ExpectedResult = true)]
        public bool WillFeatureBeInstalled_EvaluatesCurrentAndRequestedStates(InstallState current, InstallState requested)
        {
            return CustomActions.WillFeatureBeInstalled(current, requested);
        }
    }
}
