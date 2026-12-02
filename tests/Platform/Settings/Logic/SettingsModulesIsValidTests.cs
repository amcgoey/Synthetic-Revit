using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Platform.Settings;

namespace SyntheticTests.Platform.Settings
{
    [TestFixture]
    [UnitTest]
    public class SettingsModulesIsValidTests
    {
        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "SyntheticSettingsIsValid_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDeleteDir(string dir)
        {
            if (Directory.Exists(dir))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                }
            }
        }

        [Test]
        public void AllNineModules_ImplementParameterlessIsValid()
        {
            ISettingModule[] modules = new ISettingModule[]
            {
                new FileUtilitySettings().Defaults(),
                new SyncSettings(),
                new WorksetSettings().Defaults(),
                new ViewAutoNumSettings().Defaults(),
                new MaterialLibrarySettings().Defaults(),
                new ProjectMaterialSettings().Defaults(),
                new StandardsSettings().Defaults(),
                new DetailItemFactorySettings().Defaults(),
                new ShadowStudySettings().Defaults()
            };

            Assert.AreEqual(9, modules.Length);
            foreach (ISettingModule module in modules)
            {
                Assert.DoesNotThrow(() => _ = module.IsValid(), $"{module.GetType().Name}.IsValid() threw unexpectedly.");
            }
        }

        [Test]
        public void FileUtilitySettings_IsValid_ReturnsTrueForDefaultsAndPopulated()
        {
            var settings = new FileUtilitySettings().Defaults();
            Assert.IsTrue(settings.IsValid());

            settings.ArchiveDirectories.Add(@"C:\Archive");
            settings.AlternatePaths[@"\\server\a"] = new List<string> { @"C:\local\a" };
            Assert.IsTrue(settings.IsValid());
        }

        [Test]
        public void SyncSettings_IsValid_TrueWhenEmptyOrExistingFile_FalseWhenMissingFile()
        {
            string tempDir = CreateTempDir();
            try
            {
                var empty = new SyncSettings { LinkedFilePath = string.Empty };
                Assert.IsTrue(empty.IsValid());

                string existingFile = Path.Combine(tempDir, "linked.json");
                File.WriteAllText(existingFile, "{}");
                var valid = new SyncSettings { LinkedFilePath = existingFile };
                Assert.IsTrue(valid.IsValid());

                var missing = new SyncSettings { LinkedFilePath = Path.Combine(tempDir, "does-not-exist.json") };
                Assert.IsFalse(missing.IsValid());
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Test]
        public void StandardsSettings_IsValid_TrueOnlyForJsonExtension()
        {
            Assert.IsFalse(new StandardsSettings().Defaults().IsValid());
            Assert.IsFalse(new StandardsSettings { StandardsFilePath = @"C:\Standards\rules.txt" }.IsValid());
            Assert.IsTrue(new StandardsSettings { StandardsFilePath = @"C:\Standards\firm.json" }.IsValid());
            Assert.IsTrue(new StandardsSettings { StandardsFilePath = @"C:\Standards\firm.JSON" }.IsValid());
        }

        [Test]
        public void MaterialLibrarySettings_IsValid_TrueWhenDirectoryExists_FalseOtherwise()
        {
            string tempDir = CreateTempDir();
            try
            {
                Assert.IsFalse(new MaterialLibrarySettings { LibraryFolderPath = string.Empty }.IsValid());
                Assert.IsFalse(new MaterialLibrarySettings { LibraryFolderPath = Path.Combine(tempDir, "missing") }.IsValid());
                Assert.IsTrue(new MaterialLibrarySettings { LibraryFolderPath = tempDir }.IsValid());
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Test]
        public void ProjectMaterialSettings_IsValid_ValidatesOverrideDirectoryOrNonEmptyRelativePath()
        {
            string tempDir = CreateTempDir();
            try
            {
                var defaults = new ProjectMaterialSettings().Defaults();
                Assert.IsTrue(defaults.IsValid());

                var blankBoth = new ProjectMaterialSettings { DefaultRelativePath = string.Empty, OverrideFolderPath = string.Empty };
                Assert.IsFalse(blankBoth.IsValid());

                var missingOverride = new ProjectMaterialSettings { OverrideFolderPath = Path.Combine(tempDir, "missing") };
                Assert.IsFalse(missingOverride.IsValid());

                var existingOverride = new ProjectMaterialSettings { OverrideFolderPath = tempDir };
                Assert.IsTrue(existingOverride.IsValid());
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Test]
        public void ViewAutoNumSettings_IsValid_TrueWhenAllFieldsNonEmpty_FalseWhenAnyBlank()
        {
            var defaults = new ViewAutoNumSettings().Defaults();
            Assert.IsTrue(defaults.IsValid());

            Assert.IsFalse(new ViewAutoNumSettings(string.Empty, "Type", "X", "Y").IsValid());
            Assert.IsFalse(new ViewAutoNumSettings("Fam", "   ", "X", "Y").IsValid());
            Assert.IsFalse(new ViewAutoNumSettings("Fam", "Type", string.Empty, "Y").IsValid());
            Assert.IsFalse(new ViewAutoNumSettings("Fam", "Type", "X", string.Empty).IsValid());
        }

        [Test]
        public void ViewAutoNumSettings_ConstructorAndDefaults_PopulateExpectedDefaultValues()
        {
            var initial = new ViewAutoNumSettings();
            var reset = new ViewAutoNumSettings("CustomFam", "CustomType", "CustomX", "CustomY").Defaults();

            Assert.AreEqual("Titleblock Grid Location Marker", initial.ViewAutoNumFamily);
            Assert.AreEqual("Location Marker INC Titleblock - CD", initial.ViewAutoNumFamilyType);
            Assert.AreEqual("Grid Size X Direction", initial.ViewAutoNumXGridName);
            Assert.AreEqual("Grid Size Y Direction", initial.ViewAutoNumYGridName);

            Assert.AreEqual(initial.ViewAutoNumFamily, reset.ViewAutoNumFamily);
            Assert.AreEqual(initial.ViewAutoNumFamilyType, reset.ViewAutoNumFamilyType);
            Assert.AreEqual(initial.ViewAutoNumXGridName, reset.ViewAutoNumXGridName);
            Assert.AreEqual(initial.ViewAutoNumYGridName, reset.ViewAutoNumYGridName);
        }

        [Test]
        public void WorksetSettings_IsValid_TrueWhenExcelFileExistsAndGroupSet_FalseOtherwise()
        {
            string tempDir = CreateTempDir();
            try
            {
                string excelPath = Path.Combine(tempDir, "SyntheticWorksets.xlsx");
                File.WriteAllText(excelPath, "placeholder");

                var valid = new WorksetSettings("SyntheticWorksets.xlsx", tempDir, "Worksets");
                Assert.IsTrue(valid.IsValid());

                var missingGroup = new WorksetSettings("SyntheticWorksets.xlsx", tempDir, string.Empty);
                Assert.IsFalse(missingGroup.IsValid());

                var missingFile = new WorksetSettings("MissingWorksets.xlsx", tempDir, "Worksets");
                Assert.IsFalse(missingFile.IsValid());
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }
    }
}
