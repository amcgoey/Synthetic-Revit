using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Synthetic.Features.MaterialManagement.Utilities;
using Synthetic.Platform.IO;

namespace SyntheticTests.Features.MaterialManagement
{
    [TestFixture]
    [UnitTest]
    public class MaterialBitmapPathResolverTests
    {
        private string _tempRoot = string.Empty;
        private string _primaryDir = string.Empty;
        private string _secondaryDir = string.Empty;
        private string _brickWallPath = string.Empty;
        private string _woodGrainPath = string.Empty;
        private string _priorityPrimaryPath = string.Empty;
        private SearchPaths _searchPaths = null!;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _tempRoot = Path.Combine(
                Path.GetTempPath(),
                "Synthetic_MaterialBitmapPathResolverTests_" + Guid.NewGuid().ToString("N"));
            _primaryDir = Path.Combine(_tempRoot, "Primary Maps");
            _secondaryDir = Path.Combine(_tempRoot, "Secondary Maps");
            Directory.CreateDirectory(_primaryDir);
            Directory.CreateDirectory(_secondaryDir);

            _brickWallPath = Path.Combine(_primaryDir, "brick wall.png");
            _woodGrainPath = Path.Combine(_secondaryDir, "wood grain.png");
            _priorityPrimaryPath = Path.Combine(_primaryDir, "priority.png");
            string prioritySecondaryPath = Path.Combine(_secondaryDir, "priority.png");

            File.WriteAllBytes(_brickWallPath, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(_woodGrainPath, new byte[] { 4, 5, 6 });
            File.WriteAllBytes(_priorityPrimaryPath, new byte[] { 7, 8, 9 });
            File.WriteAllBytes(prioritySecondaryPath, new byte[] { 10, 11, 12 });

            _searchPaths = new SearchPaths(new List<string> { _primaryDir, _secondaryDir });
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (!string.IsNullOrWhiteSpace(_tempRoot) && Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }

        [Test]
        public void Resolve_NullSearchPaths_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() =>
                MaterialBitmapPathResolver.Resolve(@"C:\Maps\brick wall.png", null!, replaceRelativePaths: false));
        }

        [TestCase(null, "")]
        [TestCase("", "")]
        [TestCase("   ", "   ")]
        public void Resolve_NullEmptyOrWhitespaceRawPath_ReturnsSkippedEmpty(string? rawPath, string expectedOriginal)
        {
            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: true);

            Assert.AreEqual(BitmapPathResolutionStatus.SkippedEmpty, result.Status);
            Assert.AreEqual(expectedOriginal, result.OriginalPath);
            Assert.IsNull(result.ResolvedPath);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Resolve_AbsolutePathWithSpaces_ResolvesRegardlessOfReplaceRelativePaths(bool replaceRelativePaths)
        {
            const string rawPath = @"C:\INC Material Maps\brick wall.png";

            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths);

            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, result.Status);
            Assert.AreEqual(rawPath, result.OriginalPath);
            Assert.AreEqual(_brickWallPath, result.ResolvedPath);
        }

        [Test]
        public void Resolve_UncPathWithSpaces_ResolvesWhenReplaceRelativePathsFalse()
        {
            const string rawPath = @"\\server\INC Material Maps\wood grain.png";

            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: false);

            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, result.Status);
            Assert.AreEqual(rawPath, result.OriginalPath);
            Assert.AreEqual(_woodGrainPath, result.ResolvedPath);
        }

        [Test]
        public void Resolve_ForwardSlashDrivePath_ResolvesWhenReplaceRelativePathsFalse()
        {
            const string rawPath = "C:/INC Material Maps/brick wall.png";

            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: false);

            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, result.Status);
            Assert.AreEqual(rawPath, result.OriginalPath);
            Assert.AreEqual(_brickWallPath, result.ResolvedPath);
        }

        [Test]
        public void Resolve_PipeDelimitedPath_WhenReplaceRelativePathsFalse_ReturnsNotEligible()
        {
            const string rawPath = "1/Mats/brick wall.png|2/Mats/brick wall.png";

            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: false);

            Assert.AreEqual(BitmapPathResolutionStatus.NotEligible, result.Status);
            Assert.AreEqual(rawPath, result.OriginalPath);
            Assert.IsNull(result.ResolvedPath);
        }

        [Test]
        public void Resolve_PipeDelimitedPath_WhenReplaceRelativePathsTrue_ResolvesLastSegmentAndPreservesRawOriginalOnMiss()
        {
            const string matchingRawPath = "1/Mats/wood grain.png|2/Mats/brick wall.png";
            BitmapPathResolution hit = MaterialBitmapPathResolver.Resolve(
                matchingRawPath,
                _searchPaths,
                replaceRelativePaths: true);

            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, hit.Status);
            Assert.AreEqual(matchingRawPath, hit.OriginalPath);
            Assert.AreEqual(_brickWallPath, hit.ResolvedPath);

            const string missingRawPath = "1/Mats/missing.png|2/Mats/missing.png";
            BitmapPathResolution miss = MaterialBitmapPathResolver.Resolve(
                missingRawPath,
                _searchPaths,
                replaceRelativePaths: true);

            Assert.AreEqual(BitmapPathResolutionStatus.NotFoundInSearchPaths, miss.Status);
            Assert.AreEqual(missingRawPath, miss.OriginalPath);
            Assert.IsNull(miss.ResolvedPath);
        }

        [Test]
        public void Resolve_PipeDelimitedWithTrailingWhitespace_SelectsLastNonWhitespaceSegmentWhenEnabled()
        {
            const string rawPath = "1/Mats/brick wall.png|   ";

            BitmapPathResolution disabled = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: false);
            Assert.AreEqual(BitmapPathResolutionStatus.NotEligible, disabled.Status);
            Assert.AreEqual(rawPath, disabled.OriginalPath);

            BitmapPathResolution enabled = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: true);
            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, enabled.Status);
            Assert.AreEqual(rawPath, enabled.OriginalPath);
            Assert.AreEqual(_brickWallPath, enabled.ResolvedPath);
        }

        [TestCase("|", false)]
        [TestCase("|", true)]
        [TestCase("|||", false)]
        [TestCase("|||", true)]
        [TestCase(@"C:\Maps\", false)]
        [TestCase(@"C:\Maps\", true)]
        [TestCase("C:/Maps/", false)]
        [TestCase("C:/Maps/", true)]
        [TestCase("C:", false)]
        [TestCase("C:", true)]
        [TestCase("C:brick wall.png", false)]
        [TestCase("C:brick wall.png", true)]
        [TestCase(@"C:\Maps\bad<file>.png", false)]
        [TestCase(@"C:\Maps\bad<file>.png", true)]
        [TestCase(@"C:\Maps\bad>file.png", false)]
        [TestCase(@"C:\Maps\bad>file.png", true)]
        [TestCase("C:\\Maps\\bad\"file.png", false)]
        [TestCase("C:\\Maps\\bad\"file.png", true)]
        [TestCase(@"C:\Bad<Dir>\brick wall.png", false)]
        [TestCase(@"C:\Bad<Dir>\brick wall.png", true)]
        [TestCase(@"1/Mats/bad<file>.png|2/Mats/bad<file>.png", true)]
        [TestCase(@"\Maps\brick wall.png", false)]
        [TestCase(".", true)]
        [TestCase("..", true)]
        [TestCase(@"C:\Maps\.", false)]
        public void Resolve_DegenerateDirectoryDriveRelativeAndInvalidCharInputs_ReturnsNotEligible(
            string rawPath,
            bool replaceRelativePaths)
        {
            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths);

            Assert.AreEqual(BitmapPathResolutionStatus.NotEligible, result.Status);
            Assert.AreEqual(rawPath, result.OriginalPath);
            Assert.IsNull(result.ResolvedPath);
        }

        [Test]
        public void Resolve_RelativeNonPipePath_EligibleOnlyWhenReplaceRelativePathsTrue()
        {
            const string rawPath = @"Maps\brick wall.png";

            BitmapPathResolution disabled = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: false);
            Assert.AreEqual(BitmapPathResolutionStatus.NotEligible, disabled.Status);
            Assert.AreEqual(rawPath, disabled.OriginalPath);

            BitmapPathResolution enabled = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: true);
            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, enabled.Status);
            Assert.AreEqual(rawPath, enabled.OriginalPath);
            Assert.AreEqual(_brickWallPath, enabled.ResolvedPath);
        }

        [Test]
        public void Resolve_CaseInsensitiveExactMatch_ReturnsAlreadyMatches()
        {
            string lowerRawPath = _brickWallPath.ToLowerInvariant();

            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                lowerRawPath,
                _searchPaths,
                replaceRelativePaths: false);

            Assert.AreEqual(BitmapPathResolutionStatus.AlreadyMatches, result.Status);
            Assert.AreEqual(lowerRawPath, result.OriginalPath);
            Assert.AreEqual(_brickWallPath, result.ResolvedPath);
        }

        [Test]
        public void Resolve_SearchPathsPriority_RespectsFirstMatchingDirectory()
        {
            const string rawPath = @"C:\Old\priority.png";

            BitmapPathResolution result = MaterialBitmapPathResolver.Resolve(
                rawPath,
                _searchPaths,
                replaceRelativePaths: false);

            Assert.AreEqual(BitmapPathResolutionStatus.CandidateFound, result.Status);
            Assert.AreEqual(_priorityPrimaryPath, result.ResolvedPath);
        }

        [TestCase(@"C:\Maps\brick.png", true)]
        [TestCase("C:/Maps/brick.png", true)]
        [TestCase(@"\\server\share\brick.png", true)]
        [TestCase("//server/share/brick.png", true)]
        [TestCase("C:", false)]
        [TestCase("C:brick.png", false)]
        [TestCase(@"\Maps\brick.png", false)]
        [TestCase("brick.png", false)]
        [TestCase("///", false)]
        [TestCase(@"\\\", false)]
        public void IsPathFullyQualified_DistinguishesRootedFromRelativePaths(string path, bool expected)
        {
            Assert.AreEqual(expected, MaterialBitmapPathResolver.IsPathFullyQualified(path));
        }
    }
}
