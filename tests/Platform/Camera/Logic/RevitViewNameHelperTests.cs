using System;
using NUnit.Framework;
using Synthetic.Platform.Camera;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Camera
{
    [TestFixture]
    [UnitTest]
    public class RevitViewNameHelperTests
    {
        [Test]
        public void SuggestCopyName_AppendsCopyAndAutoIncrementsCaseInsensitivelyOnCollision()
        {
            string first = RevitViewNameHelper.SuggestCopyName(
                "Main Entry",
                new[] { "Main Entry", "South Elevation" });
            Assert.AreEqual("Main Entry - Copy", first);

            string second = RevitViewNameHelper.SuggestCopyName(
                "Main Entry",
                new[] { "Main Entry", "main entry - copy" });
            Assert.AreEqual("Main Entry - Copy 2", second);

            string third = RevitViewNameHelper.SuggestCopyName(
                "Main Entry",
                new[] { "Main Entry", "Main Entry - Copy", "MAIN ENTRY - COPY 2" });
            Assert.AreEqual("Main Entry - Copy 3", third);
        }

        [Test]
        public void SuggestCopyName_SanitizesProhibitedRevitCharactersFromDefault3DNames()
        {
            Assert.AreEqual(
                "3D - Copy",
                RevitViewNameHelper.SuggestCopyName("{3D}", new[] { "{3D}" }));

            Assert.AreEqual(
                "3D - amcgoey - Copy",
                RevitViewNameHelper.SuggestCopyName("{3D - amcgoey}", new[] { "{3D - amcgoey}" }));

            Assert.AreEqual(
                "3D - Copy 2",
                RevitViewNameHelper.SuggestCopyName("{3D}", new[] { "{3D}", "3D - Copy" }));

            Assert.AreEqual(
                "3D View - Copy",
                RevitViewNameHelper.SuggestCopyName("{}", Array.Empty<string>()));
        }

        [Test]
        public void ValidateNewViewName_RejectsBlankProhibitedCharsAndCaseInsensitiveCollisions()
        {
            var existing = new[] { "Main Entry", "Exterior View" };

            Assert.IsNotNull(RevitViewNameHelper.ValidateNewViewName("", existing));
            Assert.IsNotNull(RevitViewNameHelper.ValidateNewViewName("   ", existing));
            Assert.IsNotNull(RevitViewNameHelper.ValidateNewViewName("Bad:Name", existing));
            Assert.IsNotNull(RevitViewNameHelper.ValidateNewViewName("{3D} - Copy", existing));
            Assert.IsNotNull(RevitViewNameHelper.ValidateNewViewName("main entry", existing));
            Assert.IsNotNull(RevitViewNameHelper.ValidateNewViewName("  EXTERIOR VIEW  ", existing));

            Assert.IsNull(RevitViewNameHelper.ValidateNewViewName("Main Entry - Copy", existing));
            Assert.IsNull(RevitViewNameHelper.ValidateNewViewName("  Valid View 01  ", existing));
        }
    }
}
