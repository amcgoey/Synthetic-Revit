using System;
using Newtonsoft.Json;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [UnitTest]
    public class CategoryIdModelTests
    {
        [Test]
        public void EqualsAndHashCode_MatchesBuiltInCategoryNameAndParentRecursively_CaseInsensitiveAndTrimmed()
        {
            var left = new CategoryIdModel
            {
                Name = " Hidden Lines ",
                BuiltInCategoryName = "OST_WallsHiddenLines",
                Id = -2000012,
                ParentCategory = new CategoryIdModel
                {
                    Name = " Walls ",
                    BuiltInCategoryName = "OST_Walls",
                    Id = -2000011
                }
            };

            var right = new CategoryIdModel
            {
                Name = "hidden lines",
                BuiltInCategoryName = "ost_wallshiddenlines",
                Id = -2000012,
                ParentCategory = new CategoryIdModel
                {
                    Name = "WALLS",
                    BuiltInCategoryName = "ost_walls",
                    Id = -2000011
                }
            };

            Assert.IsTrue(left.Equals(right));
            Assert.IsTrue(left == right);
            Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
        }

        [Test]
        public void EqualsAndHashCode_DistinguishesSubcategoriesWithDifferentParents()
        {
            var wallHidden = new CategoryIdModel
            {
                Name = "Hidden Lines",
                ParentCategory = new CategoryIdModel { Name = "Walls", BuiltInCategoryName = "OST_Walls", Id = -2000011 }
            };

            var doorHidden = new CategoryIdModel
            {
                Name = "Hidden Lines",
                ParentCategory = new CategoryIdModel { Name = "Doors", BuiltInCategoryName = "OST_Doors", Id = -2000023 }
            };

            Assert.IsFalse(wallHidden.Equals(doorHidden));
            Assert.IsTrue(wallHidden != doorHidden);
        }

        [Test]
        public void EqualsAndHashCode_IgnoresPositiveIdsAndInvalidMinusOne()
        {
            var docA = new CategoryIdModel { Name = "CustomSub", Id = 1001, ParentCategory = new CategoryIdModel { Name = "Walls", Id = -2000011 } };
            var docB = new CategoryIdModel { Name = "CustomSub", Id = 2002, ParentCategory = new CategoryIdModel { Name = "Walls", Id = -2000011 } };
            var invalid = new CategoryIdModel { Name = "CustomSub", Id = -1, ParentCategory = new CategoryIdModel { Name = "Walls", Id = -2000011 } };

            Assert.IsTrue(docA.Equals(docB));
            Assert.IsTrue(docB.Equals(invalid));
            Assert.AreEqual(docA.GetHashCode(), docB.GetHashCode());
            Assert.AreEqual(docB.GetHashCode(), invalid.GetHashCode());
        }

        [Test]
        public void EqualsAndHashCode_HandlesCyclicParentCategoryWithoutStackOverflow()
        {
            var a1 = new CategoryIdModel { Name = "A" };
            var a2 = new CategoryIdModel { Name = "B", ParentCategory = a1 };
            a1.ParentCategory = a2;

            var b1 = new CategoryIdModel { Name = "A" };
            var b2 = new CategoryIdModel { Name = "B", ParentCategory = b1 };
            b1.ParentCategory = b2;

            Assert.DoesNotThrow(() =>
            {
                Assert.IsTrue(a1.Equals(b1));
                int h1 = a1.GetHashCode();
                int h2 = b1.GetHashCode();
                Assert.AreEqual(h1, h2);
            });
        }

        [Test]
        public void EqualsAndHashCode_HandlesDeepParentChainWithDepthGuard()
        {
            CategoryIdModel BuildChain(int length, string leafSuffix)
            {
                var node = new CategoryIdModel { Name = "Leaf_" + leafSuffix };
                for (int i = 0; i < length; i++)
                {
                    node = new CategoryIdModel { Name = "Node_" + i, ParentCategory = node };
                }
                return node;
            }

            CategoryIdModel deep1 = BuildChain(25, "X");
            CategoryIdModel deep2 = BuildChain(25, "Y");

            Assert.DoesNotThrow(() =>
            {
                Assert.IsTrue(deep1.Equals(deep2));
                Assert.AreEqual(deep1.GetHashCode(), deep2.GetHashCode());
            });
        }

        [Test]
        public void ShouldSerializeId_PreservesNegativeBuiltInOnlyInTemplateMode()
        {
            var builtInTemplate = new CategoryIdModel { Name = "Walls", BuiltInCategoryName = "OST_Walls", Id = -2000011, IsTemplate = true };
            var invalidTemplate = new CategoryIdModel { Name = "None", Id = -1, IsTemplate = true };
            var positiveTemplate = new CategoryIdModel { Name = "Custom", Id = 12345, IsTemplate = true };
            var positiveLive = new CategoryIdModel { Name = "Custom", Id = 12345, IsTemplate = false };

            Assert.IsTrue(builtInTemplate.ShouldSerializeId());
            Assert.IsFalse(invalidTemplate.ShouldSerializeId());
            Assert.IsFalse(positiveTemplate.ShouldSerializeId());
            Assert.IsTrue(positiveLive.ShouldSerializeId());

            string json = JsonConvert.SerializeObject(builtInTemplate);
            StringAssert.Contains("\"BuiltInCategoryName\":\"OST_Walls\"", json);
            StringAssert.Contains("\"Id\":-2000011", json);
            StringAssert.DoesNotContain("\"Category\":", json);
            StringAssert.DoesNotContain("\"Document\":", json);
        }

        [Test]
        public void CategoryIdModel_HasNoLiveCategoryOrDocumentProperties()
        {
            Assert.IsNull(typeof(CategoryIdModel).GetProperty("Category"));
            Assert.IsNull(typeof(CategoryIdModel).GetProperty("Document"));
            Assert.IsNull(typeof(CategoryModel).GetProperty("RevitCategory"));
            Assert.IsNull(typeof(CategoryModel).GetProperty("ParentCategoryName"));
            Assert.IsNull(typeof(CategoryGraphicOverridesModel).GetProperty("ParentCategory"));
        }
    }
}
