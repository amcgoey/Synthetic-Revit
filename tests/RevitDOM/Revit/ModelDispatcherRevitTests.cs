using System.Linq;
using Autodesk.Revit.DB;
using NUnit.Framework;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM.Translation;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    public class TestDispatcherObjectModel : ObjectModel
    {
        public string? TestProperty { get; set; }
    }

    public class TestDispatcherMaterialTranslator : IModelTranslator<Material, TestDispatcherObjectModel>
    {
        public bool Extracted { get; private set; }
        public bool Injected { get; private set; }

        public void ExtractSpecifics(Material revitElement, TestDispatcherObjectModel model, Document doc)
        {
            Extracted = true;
        }

        public Material? InjectSpecifics(TestDispatcherObjectModel model, Material? revitElement, Document doc)
        {
            Injected = true;
            return revitElement;
        }

        void IModelTranslator.ExtractSpecifics(object revitElement, ObjectModel model, Document doc)
        {
            ExtractSpecifics((Material)revitElement, (TestDispatcherObjectModel)model, doc);
        }

        object? IModelTranslator.InjectSpecifics(ObjectModel model, object? revitElement, Document doc)
        {
            return InjectSpecifics((TestDispatcherObjectModel)model, (Material?)revitElement, doc);
        }
    }

    public class TestDispatcherHostObjTypeModel : ObjectModel
    {
    }

    public class TestDispatcherHostObjTypeTranslator : IModelTranslator<Element, TestDispatcherHostObjTypeModel>
    {
        public void ExtractSpecifics(Element revitElement, TestDispatcherHostObjTypeModel model, Document doc) { }

        public Element? InjectSpecifics(TestDispatcherHostObjTypeModel model, Element? revitElement, Document doc)
        {
            return revitElement;
        }

        void IModelTranslator.ExtractSpecifics(object revitElement, ObjectModel model, Document doc)
        {
            ExtractSpecifics((Element)revitElement, (TestDispatcherHostObjTypeModel)model, doc);
        }

        object? IModelTranslator.InjectSpecifics(ObjectModel model, object? revitElement, Document doc)
        {
            return InjectSpecifics((TestDispatcherHostObjTypeModel)model, (Element?)revitElement, doc);
        }
    }

    [TestFixture]
    [RevitAdapterTest]
    public class ModelDispatcherRevitTests : RevitTemplateRollbackFixture
    {
        [Test]
        public void RegisterAndResolve_SingleTypeMapping_CorrectlyRoutesByModelAndRevitTypes()
        {
            var dispatcher = new ModelDispatcher(new RevitIdentityService());
            var translator = new TestDispatcherMaterialTranslator();

            dispatcher.Register<TestDispatcherObjectModel, TestDispatcherMaterialTranslator>(translator, typeof(Material));

            var resolvedByModel = dispatcher.GetTranslatorByModelType(typeof(TestDispatcherObjectModel));
            var resolvedByRevit = dispatcher.GetTranslatorByRevitType(typeof(Material));

            Assert.IsNotNull(resolvedByModel, "Translator should be resolved by Model type.");
            Assert.IsNotNull(resolvedByRevit, "Translator should be resolved by Revit type.");
            Assert.AreSame(translator, resolvedByModel, "Resolved model translator instance should be the same.");
            Assert.AreSame(translator, resolvedByRevit, "Resolved Revit translator instance should be the same.");
        }

        [Test]
        public void RegisterAndResolve_OneToManyMapping_CorrectlyRoutesMultipleRevitTypesToSingleTranslator()
        {
            var dispatcher = new ModelDispatcher(new RevitIdentityService());
            var translator = new TestDispatcherHostObjTypeTranslator();

            dispatcher.Register<TestDispatcherHostObjTypeModel, TestDispatcherHostObjTypeTranslator>(
                translator,
                typeof(WallType),
                typeof(ViewPlan));

            var resolvedByWallType = dispatcher.GetTranslatorByRevitType(typeof(WallType));
            var resolvedByViewPlan = dispatcher.GetTranslatorByRevitType(typeof(ViewPlan));
            var resolvedByModel = dispatcher.GetTranslatorByModelType(typeof(TestDispatcherHostObjTypeModel));

            Assert.IsNotNull(resolvedByWallType, "Translator should resolve for WallType.");
            Assert.IsNotNull(resolvedByViewPlan, "Translator should resolve for ViewPlan.");
            Assert.IsNotNull(resolvedByModel, "Translator should resolve for TestDispatcherHostObjTypeModel.");

            Assert.AreSame(translator, resolvedByWallType);
            Assert.AreSame(translator, resolvedByViewPlan);
            Assert.AreSame(translator, resolvedByModel);
        }

        [Test]
        public void Register_ParameterlessConstructor_InstantiatesAndRegistersSuccessfully()
        {
            var dispatcher = new ModelDispatcher(new RevitIdentityService());

            dispatcher.Register<TestDispatcherObjectModel, TestDispatcherMaterialTranslator>(typeof(Material));

            var resolved = dispatcher.GetTranslatorByModelType(typeof(TestDispatcherObjectModel));
            Assert.IsNotNull(resolved, "ModelDispatcher should instantiate and register the translator type successfully.");
            Assert.IsInstanceOf<TestDispatcherMaterialTranslator>(resolved);
        }

        [Test]
        public void Extract_WhenTypeIsIgnored_ReturnsNullSilently()
        {
            WithRolledBackDocument(doc =>
            {
                var material = new FilteredElementCollector(doc)
                    .OfClass(typeof(Material))
                    .Cast<Material>()
                    .FirstOrDefault();
                Assert.IsNotNull(material, "Baseline document must contain at least one Material.");

                var dispatcher = new ModelDispatcher(new RevitIdentityService());
                dispatcher.RegisterIgnored(typeof(Material));
                SerializationResultModel.ClearWarnings();

                var result = dispatcher.Extract(material!, false);

                Assert.IsNull(result, "Extract should return null for ignored element.");
                Assert.IsEmpty(SerializationResultModel.CurrentThreadWarnings, "Warnings list should be empty.");
            });
        }

        [Test]
        public void Extract_WhenTypeIsPending_ReturnsNullAndLogsWarning()
        {
            WithRolledBackDocument(doc =>
            {
                var material = new FilteredElementCollector(doc)
                    .OfClass(typeof(Material))
                    .Cast<Material>()
                    .FirstOrDefault();
                Assert.IsNotNull(material, "Baseline document must contain at least one Material.");

                var dispatcher = new ModelDispatcher(new RevitIdentityService());
                dispatcher.RegisterPending(typeof(Material));
                SerializationResultModel.ClearWarnings();

                var result = dispatcher.Extract(material!, false);

                Assert.IsNull(result, "Extract should return null for pending element.");
                Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count, "Exactly one warning should be logged.");
                Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings[0].Contains("pending future support"));
            });
        }

        [Test]
        public void Extract_WhenTypeIsUnregisteredElementType_FallsBackToElementTypeModelAndLogsWarning()
        {
            WithRolledBackDocument(doc =>
            {
                var elemType = new FilteredElementCollector(doc)
                    .WhereElementIsElementType()
                    .Cast<ElementType>()
                    .FirstOrDefault();
                Assert.IsNotNull(elemType, "Baseline document must contain at least one ElementType.");

                var dispatcher = new ModelDispatcher(new RevitIdentityService());
                SerializationResultModel.ClearWarnings();

                var result = dispatcher.Extract(elemType!, false);

                Assert.IsNotNull(result);
                Assert.IsInstanceOf<ElementTypeModel>(result);
                Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count);
                Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings[0].Contains("unsupported, falling back to generic ElementTypeModel"));
            });
        }

        [Test]
        public void Extract_WhenTypeIsUnregisteredElement_FallsBackToElementModelAndLogsWarning()
        {
            WithRolledBackDocument(doc =>
            {
                var level = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .FirstOrDefault();
                Assert.IsNotNull(level, "Baseline document must contain at least one Level.");

                var dispatcher = new ModelDispatcher(new RevitIdentityService());
                SerializationResultModel.ClearWarnings();

                var result = dispatcher.Extract(level!, false);

                Assert.IsNotNull(result);
                Assert.IsInstanceOf<ElementModel>(result);
                Assert.IsNotInstanceOf<ElementTypeModel>(result);
                Assert.AreEqual(1, SerializationResultModel.CurrentThreadWarnings.Count);
                Assert.IsTrue(SerializationResultModel.CurrentThreadWarnings[0].Contains("unsupported, falling back to generic ElementModel"));
            });
        }

        [Test]
        public void CompositeRouting_DisambiguatesSharedElementTypeModelWithoutOverwrite()
        {
            var dispatcher = new ModelDispatcher(new RevitIdentityService());
            var textTranslator = new TextElementTypeTranslator();
            var spotTranslator = new SpotDimensionTypeTranslator();
            var gridTranslator = new GridTypeTranslator();
            var levelTranslator = new LevelTypeTranslator();

            dispatcher.Register<ElementTypeModel, TextElementTypeTranslator>(textTranslator, typeof(TextNoteType), typeof(TextElementType), typeof(ModelTextType));
            dispatcher.Register<ElementTypeModel, SpotDimensionTypeTranslator>(spotTranslator, typeof(SpotDimensionType));
            dispatcher.Register<ElementTypeModel, GridTypeTranslator>(gridTranslator, typeof(GridType));
            dispatcher.Register<ElementTypeModel, LevelTypeTranslator>(levelTranslator, typeof(LevelType));

            var resolvedText = dispatcher.GetTranslator(new ElementTypeModel { Class = "Autodesk.Revit.DB.TextNoteType" });
            var resolvedSpot = dispatcher.GetTranslator(new ElementTypeModel { Class = "Autodesk.Revit.DB.SpotDimensionType" });
            var resolvedGrid = dispatcher.GetTranslator(new ElementTypeModel { Class = "Autodesk.Revit.DB.GridType" });
            var resolvedLevel = dispatcher.GetTranslator(new ElementTypeModel { Class = "Autodesk.Revit.DB.LevelType" });

            Assert.AreSame(textTranslator, resolvedText);
            Assert.AreSame(spotTranslator, resolvedSpot);
            Assert.AreSame(gridTranslator, resolvedGrid);
            Assert.AreSame(levelTranslator, resolvedLevel);

            Assert.IsNull(dispatcher.GetTranslatorByModelType(typeof(ElementTypeModel)), "Ambiguous ElementTypeModel should not resolve without Class.");
        }

        [Test]
        public void CompositeRouting_ResolvesConsolidatedModelsWithExplicitClass()
        {
            var engine = new StandardSerializationEngine();
            var dispatcher = engine.Dispatcher;

            var gridTranslator = dispatcher.GetTranslator(new ElementTypeModel { Class = "Autodesk.Revit.DB.GridType" });
            var levelTranslator = dispatcher.GetTranslator(new ElementTypeModel { Class = "Autodesk.Revit.DB.LevelType" });
            var curtainTranslator = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.CurtainSystemType" });
            var mullionTranslator = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.MullionType" });
            var fasciaTranslator = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.Architecture.FasciaType" });
            var gutterTranslator = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.Architecture.GutterType" });

            Assert.IsInstanceOf<GridTypeTranslator>(gridTranslator);
            Assert.IsInstanceOf<LevelTypeTranslator>(levelTranslator);
            Assert.IsInstanceOf<HostObjTypeTranslator>(curtainTranslator);
            Assert.IsInstanceOf<HostObjTypeTranslator>(mullionTranslator);
            Assert.IsInstanceOf<HostObjTypeTranslator>(fasciaTranslator);
            Assert.IsInstanceOf<HostObjTypeTranslator>(gutterTranslator);
        }

        [Test]
        public void CompositeRouting_HandlesNamespaceAliasesForFasciaAndGutter()
        {
            var engine = new StandardSerializationEngine();
            var dispatcher = engine.Dispatcher;

            var fasciaArch = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.Architecture.FasciaType" });
            var fasciaDb = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.FasciaType" });
            var gutterArch = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.Architecture.GutterType" });
            var gutterDb = dispatcher.GetTranslator(new HostObjTypeModel { Class = "Autodesk.Revit.DB.GutterType" });

            Assert.IsNotNull(fasciaArch);
            Assert.IsNotNull(fasciaDb);
            Assert.AreSame(fasciaArch, fasciaDb);

            Assert.IsNotNull(gutterArch);
            Assert.IsNotNull(gutterDb);
            Assert.AreSame(gutterArch, gutterDb);
        }
    }
}
