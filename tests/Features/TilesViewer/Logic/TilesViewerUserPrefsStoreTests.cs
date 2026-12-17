using System;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class TilesViewerUserPrefsStoreTests
    {
        private static void WithTempDir(Action<string> testBody)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"TilesViewerPrefsTests_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                testBody(tempDir);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Test]
        public void Load_WhenFileMissing_ReturnsDefaults()
        {
            WithTempDir(tempDir =>
            {
                var store = new TilesViewerUserPrefsStore(Path.Combine(tempDir, "missing.json"));

                TilesViewerUserPrefs prefs = store.Load();

                Assert.AreEqual(string.Empty, prefs.LastOutputFolder);
                Assert.AreEqual(ExportResolutionPreset.FullHd, prefs.DefaultPreset);
                Assert.AreEqual(1920, prefs.CustomWidthPx);
                Assert.AreEqual(1080, prefs.CustomHeightPx);
                Assert.IsTrue(prefs.LockAspectRatio);
                Assert.IsFalse(prefs.ShowSafeFrame);
            });
        }

        [Test]
        public void SaveThenLoad_RoundTripsAllPreferences()
        {
            WithTempDir(tempDir =>
            {
                string path = Path.Combine(tempDir, "nested", "prefs.json");
                var store = new TilesViewerUserPrefsStore(path);

                store.Save(new TilesViewerUserPrefs
                {
                    LastOutputFolder = @"C:\Exports\Site",
                    DefaultPreset = ExportResolutionPreset.Custom,
                    CustomWidthPx = 2560,
                    CustomHeightPx = 1440,
                    LockAspectRatio = false,
                    ShowSafeFrame = true
                });

                TilesViewerUserPrefs loaded = store.Load();

                Assert.AreEqual(@"C:\Exports\Site", loaded.LastOutputFolder);
                Assert.AreEqual(ExportResolutionPreset.Custom, loaded.DefaultPreset);
                Assert.AreEqual(2560, loaded.CustomWidthPx);
                Assert.AreEqual(1440, loaded.CustomHeightPx);
                Assert.IsFalse(loaded.LockAspectRatio);
                Assert.IsTrue(loaded.ShowSafeFrame);
            });
        }

        [Test]
        public void Load_WhenCorruptOrOutOfBounds_FallsBackAndClampsSafely()
        {
            WithTempDir(tempDir =>
            {
                string corruptPath = Path.Combine(tempDir, "corrupt.json");
                File.WriteAllText(corruptPath, "{ not valid json");
                TilesViewerUserPrefs corruptLoaded = new TilesViewerUserPrefsStore(corruptPath).Load();
                Assert.AreEqual(ExportResolutionPreset.FullHd, corruptLoaded.DefaultPreset);
                Assert.AreEqual(1920, corruptLoaded.CustomWidthPx);

                string outOfBoundsPath = Path.Combine(tempDir, "bounds.json");
                File.WriteAllText(
                    outOfBoundsPath,
                    "{\"LastOutputFolder\":null,\"DefaultPreset\":999,\"CustomWidthPx\":10,\"CustomHeightPx\":99999,\"LockAspectRatio\":true,\"ShowSafeFrame\":true}");
                TilesViewerUserPrefs clamped = new TilesViewerUserPrefsStore(outOfBoundsPath).Load();
                Assert.AreEqual(string.Empty, clamped.LastOutputFolder);
                Assert.AreEqual(ExportResolutionPreset.FullHd, clamped.DefaultPreset);
                Assert.AreEqual(320, clamped.CustomWidthPx);
                Assert.AreEqual(4096, clamped.CustomHeightPx);
            });
        }
    }
}
