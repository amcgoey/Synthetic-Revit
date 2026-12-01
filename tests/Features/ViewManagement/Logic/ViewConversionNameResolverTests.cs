using System;
using NUnit.Framework;
using Synthetic.Features.ViewManagement;
using SyntheticTests.Fixtures;

namespace SyntheticTests.Features.ViewManagement
{
    [TestFixture]
    [UnitTest]
    public class ViewConversionNameResolverTests
    {
        [Test]
        public void ResolveUniqueName_WhenNoCollision_ReturnsBaseName()
        {
            var resolver = new ViewConversionNameResolver(new[] { "Other Legend" });

            string resolved = resolver.ResolveUniqueName("Detail 01", "Converted from Drafting");

            Assert.AreEqual("Detail 01", resolved);
        }

        [Test]
        public void ResolveUniqueName_WhenCaseInsensitiveCollisionWithExistingOrTemplate_AppendsTagAndSuffixStartingAtOne()
        {
            var resolver = new ViewConversionNameResolver(new[]
            {
                "detail 01",
                "Detail 01 (converted from drafting)_1"
            });

            string resolved = resolver.ResolveUniqueName("Detail 01", "Converted from Drafting");

            Assert.AreEqual("Detail 01 (Converted from Drafting)_2", resolved);
        }

        [Test]
        public void ResolveUniqueName_TracksAllocatedNamesAcrossBatch()
        {
            var resolver = new ViewConversionNameResolver(Array.Empty<string>());

            string first = resolver.ResolveUniqueName("Typical Wall", "Converted from Drafting");
            string second = resolver.ResolveUniqueName("typical wall", "Converted from Drafting");
            string third = resolver.ResolveUniqueName("Typical Wall", "Converted from Drafting");

            Assert.AreEqual("Typical Wall", first);
            Assert.AreEqual("typical wall (Converted from Drafting)_1", second);
            Assert.AreEqual("Typical Wall (Converted from Drafting)_2", third);
        }

        [Test]
        public void ResolveUniqueName_WhenBaseNameOrTagMissing_ThrowsArgumentException()
        {
            var resolver = new ViewConversionNameResolver(null);

            Assert.Throws<ArgumentException>(() => resolver.ResolveUniqueName(" ", "Converted from Drafting"));
            Assert.Throws<ArgumentException>(() => resolver.ResolveUniqueName("Detail 01", ""));
        }
    }
}
