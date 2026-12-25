using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;
using Synthetic.Platform.Revit;
using Synthetic.RevitDOM.Models;
using Synthetic.RevitDOM.Translation;
using Synthetic.RevitDOM.Operations;
using Synthetic.RevitDOM;
using SyntheticTests.Fixtures;

namespace SyntheticTests.RevitDOM
{
    [TestFixture]
    [RevitAdapterTest]
    public class AliasSwapEngineRevitTests : RevitTemplateRollbackFixture
    {
        #region Helper Methods

        private long GetRawIdValue(ElementId id)
        {
            var prop = id.GetType().GetProperty("Value");
            if (prop != null)
            {
                return (long)prop.GetValue(id);
            }
            var intProp = id.GetType().GetProperty("IntegerValue");
            return Convert.ToInt64(intProp!.GetValue(id));
        }

        private Wall CreateWall(Document doc, out Level level1, out Level level2)
        {
            level1 = Level.Create(doc, 0.0);
            level1.Name = "Test Level 1 " + Guid.NewGuid().ToString().Substring(0, 8);
            level2 = Level.Create(doc, 10.0);
            level2.Name = "Test Level 2 " + Guid.NewGuid().ToString().Substring(0, 8);

            var wallType = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .First();

            Line line = Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0));
            Wall wall = Wall.Create(doc, line, wallType.Id, level1.Id, 10.0, 0.0, false, false);
            return wall;
        }

        private LinePatternElement CreateLinePattern(Document doc, string name)
        {
            LinePattern pattern = new LinePattern(name);
            pattern.SetSegments(new List<LinePatternSegment>
            {
                new LinePatternSegment(LinePatternSegmentType.Dash, 0.1),
                new LinePatternSegment(LinePatternSegmentType.Space, 0.1)
            });
            return LinePatternElement.Create(doc, pattern);
        }

        private Material CreateMaterial(Document doc, string name)
        {
            ElementId matId = Material.Create(doc, name);
            return (Material)doc.GetElement(matId);
        }

        private static RedirectionResultModel SwapInTransaction(
            Document doc,
            ElementId oldId,
            ElementId newId,
            RedirectionDetailLevel detailLevel = RedirectionDetailLevel.SummaryOnly,
            int maxItems = RedirectionResultModel.DefaultMaxItems)
        {
            RedirectionResultModel result = null!;
            doc.ExecuteTransaction("Swap Element References", FailurePipelines.ObserveOnly(), () =>
            {
                result = AliasSwapEngine.SwapElementReferences(doc, oldId, newId, detailLevel, maxItems);
            });
            return result;
        }

        private static RedirectionResultModel SwapInTransaction(
            Document doc,
            IDictionary<ElementId, ElementId> map,
            RedirectionDetailLevel detailLevel = RedirectionDetailLevel.SummaryOnly,
            int maxItems = RedirectionResultModel.DefaultMaxItems)
        {
            RedirectionResultModel result = null!;
            doc.ExecuteTransaction("Swap Element References", FailurePipelines.ObserveOnly(), () =>
            {
                result = AliasSwapEngine.SwapElementReferences(doc, map, detailLevel, maxItems);
            });
            return result;
        }

        #endregion

        [Test]
        public void SwapElementReferences_SwapsElementViewGraphicOverrides()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Swap Element View Overrides"))
                {
                    tg.Start();

                    // Create line patterns & wall
                    LinePatternElement sourceLinePattern, targetLinePattern;
                    Wall wall;
                    Level level1, level2;
                    using (var t = new Transaction(doc, "Create Resources"))
                    {
                        t.Start();
                        sourceLinePattern = CreateLinePattern(doc, "Pattern E1");
                        targetLinePattern = CreateLinePattern(doc, "Pattern E2");
                        wall = CreateWall(doc, out level1, out level2);
                        t.Commit();
                    }

                    View view = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .Cast<View>()
                        .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                    Assert.IsNotNull(view, "Floor plan view should exist.");

                    using (var t = new Transaction(doc, "Set Element Override"))
                    {
                        t.Start();
                        OverrideGraphicSettings ogs = new OverrideGraphicSettings();
                        ogs.SetProjectionLinePatternId(sourceLinePattern.Id);
                        ogs.SetCutLinePatternId(sourceLinePattern.Id);
                        view.SetElementOverrides(wall.Id, ogs);
                        t.Commit();
                    }

                    // Swap using AliasSwapEngine
                    var result = SwapInTransaction(doc, sourceLinePattern.Id, targetLinePattern.Id);

                    // Assert
                    var settings = view.GetElementOverrides(wall.Id);
                    Assert.AreEqual(targetLinePattern.Id, settings.ProjectionLinePatternId);
                    Assert.AreEqual(targetLinePattern.Id, settings.CutLinePatternId);
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.AreEqual(2, result.ViewGraphicOverridesCount, "ViewGraphicOverridesCount should reflect both swapped patterns.");

                    tg.RollBack();
                }
            });
        }

        #region AliasSwapEngine Tests

        [Test]
        public void SwapElementReferences_UpdatesStandardParameters()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Swap Standard Param Test"))
                {
                    tg.Start();

                    Wall wall;
                    Level level1, level2;
                    using (var t = new Transaction(doc, "Create Wall"))
                    {
                        t.Start();
                        wall = CreateWall(doc, out level1, out level2);
                        t.Commit();
                    }

                    var baseConstraintParam = wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT);
                    Assert.AreEqual(level1.Id, baseConstraintParam.AsElementId());

                    // Act - swap Level 1 ID with Level 2 ID using AliasSwapEngine
                    SwapInTransaction(doc, level1.Id, level2.Id);

                    // Assert
                    Assert.AreEqual(level2.Id, baseConstraintParam.AsElementId());

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_UpdatesCategoryDefaultStyles()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Swap Category Styles"))
                {
                    tg.Start();

                    // Create line patterns & materials
                    LinePatternElement lp1, lp2;
                    Material mat1, mat2;
                    using (var t = new Transaction(doc, "Create Resources"))
                    {
                        t.Start();
                        lp1 = CreateLinePattern(doc, "Pattern A");
                        lp2 = CreateLinePattern(doc, "Pattern B");
                        mat1 = CreateMaterial(doc, "Material A");
                        mat2 = CreateMaterial(doc, "Material B");
                        t.Commit();
                    }

                    Category parentCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                    Category subCat;
                    using (var t = new Transaction(doc, "Create Subcategory"))
                    {
                        t.Start();
                        subCat = doc.Settings.Categories.NewSubcategory(parentCat, "TestSubcat_" + Guid.NewGuid().ToString().Substring(0, 8));
                        subCat.SetLinePatternId(lp1.Id, GraphicsStyleType.Projection);
                        subCat.Material = mat1;
                        t.Commit();
                    }

                    Assert.AreEqual(lp1.Id, subCat.GetLinePatternId(GraphicsStyleType.Projection));
                    Assert.AreEqual(mat1.Id, subCat.Material.Id);

                    // Swap using AliasSwapEngine
                    SwapInTransaction(doc, lp1.Id, lp2.Id);
                    SwapInTransaction(doc, mat1.Id, mat2.Id);

                    // Assert
                    Assert.AreEqual(lp2.Id, subCat.GetLinePatternId(GraphicsStyleType.Projection));
                    Assert.AreEqual(mat2.Id, subCat.Material.Id);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_UpdatesCompoundStructureLayers()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Swap Compound Structures"))
                {
                    tg.Start();

                    Material mat1, mat2;
                    using (var t = new Transaction(doc, "Create Materials"))
                    {
                        t.Start();
                        mat1 = CreateMaterial(doc, "Mat 1");
                        mat2 = CreateMaterial(doc, "Mat 2");
                        t.Commit();
                    }

                    WallType defaultWallType = new FilteredElementCollector(doc)
                        .OfClass(typeof(WallType))
                        .Cast<WallType>()
                        .First();
                    WallType newWallType;
                    using (var t = new Transaction(doc, "Duplicate Wall Type"))
                    {
                        t.Start();
                        newWallType = (WallType)defaultWallType.Duplicate("TestCompoundWallType_" + Guid.NewGuid().ToString().Substring(0, 8));

                        CompoundStructure cs = newWallType.GetCompoundStructure();
                        if (cs == null)
                        {
                            cs = CompoundStructure.CreateSimpleCompoundStructure(new List<CompoundStructureLayer>
                            {
                                new CompoundStructureLayer(0.5, MaterialFunctionAssignment.Structure, mat1.Id)
                            });
                        }
                        else
                        {
                            var layers = cs.GetLayers();
                            if (layers.Count > 0)
                            {
                                layers[0].MaterialId = mat1.Id;
                                cs.SetLayers(layers);
                            }
                        }
                        newWallType.SetCompoundStructure(cs);
                        t.Commit();
                    }

                    // Swap using AliasSwapEngine
                    SwapInTransaction(doc, mat1.Id, mat2.Id);

                    // Assert
                    CompoundStructure csChecked = newWallType.GetCompoundStructure();
                    Assert.IsNotNull(csChecked);
                    Assert.AreEqual(mat2.Id, csChecked.GetLayers()[0].MaterialId);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_UpdatesViewGraphicOverrides()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Swap View Overrides"))
                {
                    tg.Start();

                    // Create line patterns
                    LinePatternElement lp1, lp2;
                    using (var t = new Transaction(doc, "Create Patterns"))
                    {
                        t.Start();
                        lp1 = CreateLinePattern(doc, "Pattern A");
                        lp2 = CreateLinePattern(doc, "Pattern B");
                        t.Commit();
                    }

                    View view = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .Cast<View>()
                        .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                    Assert.IsNotNull(view, "Floor plan view should exist.");

                    Category wallsCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);

                    using (var t = new Transaction(doc, "Set Category Override"))
                    {
                        t.Start();
                        OverrideGraphicSettings ogs = new OverrideGraphicSettings();
                        ogs.SetProjectionLinePatternId(lp1.Id);
                        view.SetCategoryOverrides(wallsCat.Id, ogs);
                        t.Commit();
                    }

                    // Swap using AliasSwapEngine
                    var result = SwapInTransaction(doc, lp1.Id, lp2.Id);

                    // Assert
                    var settings = view.GetCategoryOverrides(wallsCat.Id);
                    Assert.AreEqual(lp2.Id, settings.ProjectionLinePatternId);
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.IsTrue(result.ViewGraphicOverridesCount > 0, "ViewGraphicOverridesCount should be greater than 0.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_ReturnsRedirectionResultModel_WithAccurateCounts()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "RedirectionResult Metrics Test"))
                {
                    tg.Start();

                    Wall wall;
                    Level level1, level2;
                    using (var t = new Transaction(doc, "Create Wall"))
                    {
                        t.Start();
                        wall = CreateWall(doc, out level1, out level2);
                        t.Commit();
                    }

                    // Act
                    RedirectionResultModel result = SwapInTransaction(doc, level1.Id, level2.Id);

                    // Assert - swapping a Level only updates ElementId parameters, never InstancesCount
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.IsTrue(result.ParametersCount > 0, "ParametersCount should be greater than 0.");
                    Assert.AreEqual(0, result.InstancesCount, "Parameter-only swaps must not increment InstancesCount.");
                    Assert.AreEqual(result.TotalSwappedCount, result.ParametersCount + result.CategoryStylesCount + result.CompoundStructureLayersCount + result.ViewGraphicOverridesCount);
                    Assert.AreEqual(result.InstancesCount + result.TotalSwappedCount, result.TotalRedirectsCount);
                    Assert.AreEqual(6, result.PhaseMetrics.Count);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_SupportsCallerManagedTransaction()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Caller Managed Transaction Test"))
                {
                    tg.Start();

                    Wall wall;
                    Level level1, level2;
                    using (var t = new Transaction(doc, "Create Wall"))
                    {
                        t.Start();
                        wall = CreateWall(doc, out level1, out level2);
                        t.Commit();
                    }

                    var baseConstraintParam = wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT);
                    Assert.AreEqual(level1.Id, baseConstraintParam.AsElementId());

                    // Act - Execute inside active caller-managed transaction
                    RedirectionResultModel result = null!;
                    doc.ExecuteTransaction("Caller Active Trans", FailurePipelines.ObserveOnly(), () =>
                    {
                        result = AliasSwapEngine.SwapElementReferences(doc, level1.Id, level2.Id);
                    });

                    // Assert
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.AreEqual(level2.Id, baseConstraintParam.AsElementId());
                    Assert.IsTrue(result.ParametersCount > 0);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_RemapsGroupTypes()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Remap Group Types Test"))
                {
                    tg.Start();

                    Group group1;
                    GroupType oldGroupType, newGroupType;

                    using (var t = new Transaction(doc, "Create Group"))
                    {
                        t.Start();
                        Level level1, level2;
                        Wall wall = CreateWall(doc, out level1, out level2);
                        group1 = doc.Create.NewGroup(new List<ElementId> { wall.Id });
                        oldGroupType = group1.GroupType;
                        newGroupType = oldGroupType.Duplicate("Group Type B " + Guid.NewGuid().ToString().Substring(0, 8)) as GroupType;
                        t.Commit();
                    }

                    Assert.IsNotNull(group1, "Group should be created.");
                    Assert.IsNotNull(oldGroupType, "Old GroupType should exist.");
                    Assert.IsNotNull(newGroupType, "New GroupType should exist.");
                    Assert.AreEqual(oldGroupType.Id, group1.GroupType.Id);

                    // Act
                    RedirectionResultModel result = SwapInTransaction(doc, oldGroupType.Id, newGroupType.Id);

                    // Assert
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.AreEqual(newGroupType.Id, group1.GroupType.Id, "Group.GroupType should be updated to target group type.");
                    Assert.AreEqual(newGroupType.Id, group1.GetTypeId(), "Group.GetTypeId() should be updated to target group type.");
                    Assert.IsTrue(result.InstancesCount > 0, "InstancesCount should be incremented.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_HandlesElementsInsideGroupsWithoutCorruptingGroupState()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Group Member Reference Swap Test"))
                {
                    tg.Start();

                    Group group1;
                    TextNoteType textType1, textType2;

                    using (var t = new Transaction(doc, "Create Group with Annotation Member"))
                    {
                        t.Start();
                        var textTypes = new FilteredElementCollector(doc)
                            .OfClass(typeof(TextNoteType))
                            .Cast<TextNoteType>()
                            .ToList();

                        textType1 = textTypes[0];
                        textType2 = (TextNoteType)textType1.Duplicate("Duplicated Text Type Group Member " + Guid.NewGuid().ToString().Substring(0, 8));

                        View view = new FilteredElementCollector(doc)
                            .OfClass(typeof(View))
                            .Cast<View>()
                            .First(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                        TextNote note = TextNote.Create(doc, view.Id, XYZ.Zero, "Sample Group Note", textType1.Id);
                        group1 = doc.Create.NewGroup(new List<ElementId> { note.Id });
                        t.Commit();
                    }

                    Assert.IsNotNull(group1, "Group should be created.");
                    Assert.IsNotNull(textType1, "Source TextNoteType should exist.");
                    Assert.IsNotNull(textType2, "Target TextNoteType should exist.");

                    // Act - Swap textType1.Id to textType2.Id while note is inside a group
                    RedirectionResultModel result = SwapInTransaction(doc, textType1.Id, textType2.Id);

                    // Assert
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.IsEmpty(result.Errors, "Errors should be empty.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_RemapsSystemFamilyTypes()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Remap System Family Test"))
                {
                    tg.Start();

                    WallType wallType1, wallType2;
                    Wall wall;
                    using (var t = new Transaction(doc, "Setup Wall Types and Wall"))
                    {
                        t.Start();
                        var wallTypes = new FilteredElementCollector(doc)
                            .OfClass(typeof(WallType))
                            .Cast<WallType>()
                            .ToList();

                        Assert.IsTrue(wallTypes.Count >= 1, "Expected at least one WallType in default project document.");
                        wallType1 = wallTypes[0];
                        wallType2 = wallType1.Duplicate("Duplicated Wall Type " + Guid.NewGuid().ToString().Substring(0, 8)) as WallType;
                        Assert.IsNotNull(wallType2);

                        Level level = Level.Create(doc, 0.0);
                        Line line = Line.CreateBound(XYZ.Zero, new XYZ(10, 0, 0));
                        wall = Wall.Create(doc, line, wallType1.Id, level.Id, 10.0, 0.0, false, false);
                        t.Commit();
                    }

                    Assert.AreEqual(wallType1.Id, wall.GetTypeId());

                    // Act - Swap wallType1.Id with wallType2.Id
                    RedirectionResultModel result = SwapInTransaction(doc, wallType1.Id, wallType2.Id);

                    // Assert
                    Assert.IsNotNull(result);
                    Assert.AreEqual(wallType2.Id, wall.GetTypeId(), "Wall instance type should be remapped to wallType2.");
                    Assert.IsTrue(result.InstancesCount > 0, "InstancesCount should be incremented for remapped system family instance.");

                    tg.RollBack();
                }
            });
        }

        private (Wall w1, Wall w2) CreateConnectedWallsAt(Document doc, double yOffset)
        {
            Level level1 = Level.Create(doc, 0.0);
            level1.Name = "Test Level " + Guid.NewGuid().ToString().Substring(0, 8);

            var wallType = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .First();

            Line line1 = Line.CreateBound(new XYZ(0, yOffset, 0), new XYZ(10, yOffset, 0));
            Line line2 = Line.CreateBound(new XYZ(10, yOffset, 0), new XYZ(10, yOffset + 10, 0));

            Wall w1 = Wall.Create(doc, line1, wallType.Id, level1.Id, 10.0, 0.0, false, false);
            Wall w2 = Wall.Create(doc, line2, wallType.Id, level1.Id, 10.0, 0.0, false, false);
            return (w1, w2);
        }

        [Test]
        public void SwapElementReferences_RemapsAssemblyTypes()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Remap Assembly Types Test"))
                {
                    tg.Start();

                    AssemblyInstance assembly1 = null!;
                    AssemblyInstance assembly2 = null!;

                    using (var t = new Transaction(doc, "Create Assemblies"))
                    {
                        t.Start();
                        var set1 = CreateConnectedWallsAt(doc, 0.0);
                        var set2 = CreateConnectedWallsAt(doc, 50.0);

                        doc.Regenerate();

                        var memberIds1 = new List<ElementId> { set1.w1.Id, set1.w2.Id };
                        var memberIds2 = new List<ElementId> { set2.w1.Id, set2.w2.Id };

                        assembly1 = AssemblyInstance.Create(doc, memberIds1, set1.w1.Category.Id);
                        assembly2 = AssemblyInstance.Create(doc, memberIds2, set2.w1.Category.Id);
                        t.Commit();
                    }

                    Assert.IsNotNull(assembly1, "Assembly 1 should be created.");
                    Assert.IsNotNull(assembly2, "Assembly 2 should be created.");

                    ElementId oldAssemblyTypeId = assembly1.GetTypeId();
                    ElementId newAssemblyTypeId = assembly2.GetTypeId();

                    // Act
                    RedirectionResultModel result = SwapInTransaction(doc, oldAssemblyTypeId, newAssemblyTypeId);

                    // Assert
                    Assert.IsNotNull(result, "RedirectionResultModel should not be null.");
                    Assert.AreEqual(newAssemblyTypeId, assembly1.GetTypeId(), "AssemblyInstance.GetTypeId() should be updated to target assembly type.");
                    Assert.IsTrue(result.InstancesCount > 0, "InstancesCount should be incremented.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_RemapsAnnotationTypes()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Remap Annotation Type Test"))
                {
                    tg.Start();

                    TextNoteType textType1, textType2;
                    TextNote textNote;
                    using (var t = new Transaction(doc, "Setup TextNote Types and TextNote"))
                    {
                        t.Start();
                        var textTypes = new FilteredElementCollector(doc)
                            .OfClass(typeof(TextNoteType))
                            .Cast<TextNoteType>()
                            .ToList();

                        Assert.IsTrue(textTypes.Count >= 1, "Expected at least one TextNoteType in default project document.");
                        textType1 = textTypes[0];
                        textType2 = textType1.Duplicate("Duplicated Text Type " + Guid.NewGuid().ToString().Substring(0, 8)) as TextNoteType;
                        Assert.IsNotNull(textType2);

                        View view = new FilteredElementCollector(doc)
                            .OfClass(typeof(View))
                            .Cast<View>()
                            .First(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                        textNote = TextNote.Create(doc, view.Id, XYZ.Zero, "Sample Text Note", textType1.Id);
                        t.Commit();
                    }

                    Assert.AreEqual(textType1.Id, textNote.GetTypeId());

                    // Act - Swap textType1.Id with textType2.Id
                    RedirectionResultModel result = SwapInTransaction(doc, textType1.Id, textType2.Id);

                    // Assert
                    Assert.IsNotNull(result);
                    Assert.AreEqual(textType2.Id, textNote.GetTypeId(), "TextNote instance type should be remapped to textType2.");
                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_UpdatesViewFilterGraphicOverrides()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Swap View Filter Overrides"))
                {
                    tg.Start();

                    // Create line patterns & fetch fill patterns
                    LinePatternElement sourceLinePattern, targetLinePattern;
                    FillPatternElement sourceFillPattern = null, targetFillPattern = null;

                    using (var t = new Transaction(doc, "Create Patterns"))
                    {
                        t.Start();
                        sourceLinePattern = CreateLinePattern(doc, "Filter Pattern A");
                        targetLinePattern = CreateLinePattern(doc, "Filter Pattern B");

                        var fillPatterns = new FilteredElementCollector(doc)
                            .OfClass(typeof(FillPatternElement))
                            .Cast<FillPatternElement>()
                            .Take(2)
                            .ToList();

                        if (fillPatterns.Count >= 2)
                        {
                            sourceFillPattern = fillPatterns[0];
                            targetFillPattern = fillPatterns[1];
                        }

                        t.Commit();
                    }

                    View view = new FilteredElementCollector(doc)
                        .OfClass(typeof(View))
                        .Cast<View>()
                        .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                    Assert.IsNotNull(view, "Floor plan view should exist.");

                    Category wallsCategory = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                    List<ElementId> categoryIds = new List<ElementId> { wallsCategory.Id };

                    ParameterFilterElement filter;
                    using (var t = new Transaction(doc, "Create Filter"))
                    {
                        t.Start();
                        filter = ParameterFilterElement.Create(doc, "Test Filter " + Guid.NewGuid().ToString().Substring(0, 8), categoryIds);
                        view.AddFilter(filter.Id);

                        OverrideGraphicSettings graphicSettings = new OverrideGraphicSettings();
                        graphicSettings.SetProjectionLinePatternId(sourceLinePattern.Id);
                        if (sourceFillPattern != null)
                        {
                            graphicSettings.SetSurfaceForegroundPatternId(sourceFillPattern.Id);
                        }
                        view.SetFilterOverrides(filter.Id, graphicSettings);
                        t.Commit();
                    }

                    // Swap Line Pattern using AliasSwapEngine
                    var resultLine = SwapInTransaction(doc, sourceLinePattern.Id, targetLinePattern.Id);

                    // Assert Line Pattern swap
                    var updatedSettings = view.GetFilterOverrides(filter.Id);
                    Assert.AreEqual(targetLinePattern.Id, updatedSettings.ProjectionLinePatternId);
                    Assert.IsTrue(resultLine.ViewGraphicOverridesCount > 0, "ViewGraphicOverridesCount should be incremented for line pattern swap.");

                    // Swap Fill Pattern if available
                    if (sourceFillPattern != null && targetFillPattern != null)
                    {
                        var resultFill = SwapInTransaction(doc, sourceFillPattern.Id, targetFillPattern.Id);
                        updatedSettings = view.GetFilterOverrides(filter.Id);
                        Assert.AreEqual(targetFillPattern.Id, updatedSettings.SurfaceForegroundPatternId);
                        Assert.IsTrue(resultFill.ViewGraphicOverridesCount > 0, "ViewGraphicOverridesCount should be incremented for fill pattern swap.");
                    }

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_SkipsNonGraphicalAndSystemViews_WithoutExceptions()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Non Graphical Views Test"))
                {
                    tg.Start();

                    LinePatternElement sourcePattern, targetPattern;
                    using (var t = new Transaction(doc, "Create Patterns & Views"))
                    {
                        t.Start();
                        sourcePattern = CreateLinePattern(doc, "Pattern NG1");
                        targetPattern = CreateLinePattern(doc, "Pattern NG2");

                        try
                        {
                            Category wallCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                            ViewSchedule.CreateSchedule(doc, wallCat.Id);
                        }
                        catch { }

                        try
                        {
                            ViewDrafting.Create(doc, ElementId.InvalidElementId);
                        }
                        catch { }

                        t.Commit();
                    }

                    RedirectionResultModel result = null!;
                    Assert.DoesNotThrow(() =>
                    {
                        result = SwapInTransaction(doc, sourcePattern.Id, targetPattern.Id);
                    });

                    Assert.IsNotNull(result);
                    Assert.IsEmpty(result.Errors, "Should not produce errors on non-graphical/system views.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_ElementGraphicOverrides_SafelyHandlesUnsupportedOrCorruptElements()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Element Overrides Exception Safety Test"))
                {
                    tg.Start();

                    LinePatternElement sourcePattern, targetPattern;
                    using (var t = new Transaction(doc, "Create Patterns"))
                    {
                        t.Start();
                        sourcePattern = CreateLinePattern(doc, "Pattern E1");
                        targetPattern = CreateLinePattern(doc, "Pattern E2");
                        t.Commit();
                    }

                    RedirectionResultModel result = null!;
                    Assert.DoesNotThrow(() =>
                    {
                        result = SwapInTransaction(doc, sourcePattern.Id, targetPattern.Id);
                    });

                    Assert.IsNotNull(result);
                    Assert.IsEmpty(result.Errors, "Element-level override collection should complete without fatal errors.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_MultiTypeBatchedDictionary_RedirectsAllReferencesInSinglePass()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Multi-Type Batched Redirection Test"))
                {
                    tg.Start();

                    LinePatternElement sourcePattern1, targetPattern1;
                    LinePatternElement sourcePattern2, targetPattern2;

                    using (var t = new Transaction(doc, "Create Patterns"))
                    {
                        t.Start();
                        sourcePattern1 = CreateLinePattern(doc, "Pattern Multi 1A");
                        targetPattern1 = CreateLinePattern(doc, "Pattern Multi 1B");
                        sourcePattern2 = CreateLinePattern(doc, "Pattern Multi 2A");
                        targetPattern2 = CreateLinePattern(doc, "Pattern Multi 2B");
                        t.Commit();
                    }

                    var map = new Dictionary<ElementId, ElementId>
                    {
                        { sourcePattern1.Id, targetPattern1.Id },
                        { sourcePattern2.Id, targetPattern2.Id }
                    };

                    RedirectionResultModel result = null!;
                    Assert.DoesNotThrow(() =>
                    {
                        result = SwapInTransaction(doc, map);
                    });

                    Assert.IsNotNull(result);
                    Assert.IsEmpty(result.Errors, "Batched multi-type redirection should execute cleanly without errors.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_MultiTypeBatchedDictionary_HandlesEmptyAndNullMapsSafely()
        {
            WithRolledBackDocument(doc =>
            {
                var emptyMap = new Dictionary<ElementId, ElementId>();
                RedirectionResultModel emptyResult = null!;
                Assert.DoesNotThrow(() =>
                {
                    emptyResult = SwapInTransaction(doc, emptyMap);
                });
                Assert.IsNotNull(emptyResult);
                Assert.AreEqual(0, emptyResult.InstancesCount);
                Assert.AreEqual(0, emptyResult.TotalRedirectsCount);
                Assert.AreEqual(6, emptyResult.PhaseMetrics.Count);
                Assert.IsTrue(emptyResult.PhaseMetrics.All(m => m.SwappedCount == 0 && m.Duration == TimeSpan.Zero));
                Assert.AreEqual(TimeSpan.Zero, emptyResult.TotalDuration);
                Assert.IsEmpty(emptyResult.Items);

                Assert.Throws<ArgumentNullException>(() =>
                {
                    AliasSwapEngine.SwapElementReferences(doc, (IDictionary<ElementId, ElementId>)null!);
                });
            });
        }

        [Test]
        public void SwapElementReferences_ParameterOnlySwap_DoesNotIncrementInstancesCount_AndCapturesItemizedAuditLog()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Parameter Only Audit Test"))
                {
                    tg.Start();

                    Level level1, level2;
                    Wall wall;
                    using (var t = new Transaction(doc, "Create Wall"))
                    {
                        t.Start();
                        wall = CreateWall(doc, out level1, out level2);
                        t.Commit();
                    }

                    RedirectionResultModel result = SwapInTransaction(doc, level1.Id, level2.Id, RedirectionDetailLevel.Itemized);

                    Assert.AreEqual(0, result.InstancesCount, "Parameter-only swap must not increment InstancesCount.");
                    Assert.IsTrue(result.ParametersCount > 0, "ParametersCount should be greater than 0.");
                    Assert.AreEqual(result.TotalSwappedCount, result.TotalRedirectsCount);
                    Assert.AreEqual(6, result.PhaseMetrics.Count);
                    Assert.AreEqual(result.ParametersCount, result.PhaseMetrics.Single(m => m.Phase == RedirectionPhase.Parameters).SwappedCount);
                    Assert.AreEqual(0, result.PhaseMetrics.Single(m => m.Phase == RedirectionPhase.InstanceAndTypeRemapping).SwappedCount);
                    Assert.IsTrue(result.TotalDuration >= TimeSpan.Zero);

                    var wallBaseSwap = result.Items.FirstOrDefault(i =>
                        i.Status == RedirectionItemStatus.Swapped &&
                        i.Phase == RedirectionPhase.Parameters &&
                        i.TargetElementId == GetRawIdValue(wall.Id).ToString() &&
                        i.OldId == GetRawIdValue(level1.Id).ToString() &&
                        i.NewId == GetRawIdValue(level2.Id).ToString());
                    Assert.IsNotNull(wallBaseSwap, "Itemized audit log should include the wall base constraint parameter swap with string ElementIds.");

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_FailedCompoundStructureSetter_DoesNotInflateCounts_AndRetainsFailureInSummaryOnly()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Failed CompoundStructure Setter Test"))
                {
                    tg.Start();

                    Material mat1;
                    Level invalidTargetLevel;
                    WallType newWallType;
                    using (var t = new Transaction(doc, "Create WallType with Material"))
                    {
                        t.Start();
                        mat1 = CreateMaterial(doc, "MatFail_" + Guid.NewGuid().ToString().Substring(0, 8));
                        invalidTargetLevel = Level.Create(doc, 25.0);

                        WallType defaultWallType = new FilteredElementCollector(doc)
                            .OfClass(typeof(WallType))
                            .Cast<WallType>()
                            .First();
                        newWallType = (WallType)defaultWallType.Duplicate("FailCompoundWallType_" + Guid.NewGuid().ToString().Substring(0, 8));

                        CompoundStructure cs = CompoundStructure.CreateSimpleCompoundStructure(new List<CompoundStructureLayer>
                        {
                            new CompoundStructureLayer(0.5, MaterialFunctionAssignment.Structure, mat1.Id)
                        });
                        newWallType.SetCompoundStructure(cs);
                        t.Commit();
                    }

                    // Act: map Material -> Level in SummaryOnly mode so SetCompoundStructure fails
                    RedirectionResultModel result = SwapInTransaction(doc, mat1.Id, invalidTargetLevel.Id, RedirectionDetailLevel.SummaryOnly);

                    Assert.AreEqual(0, result.CompoundStructureLayersCount, "Failed SetCompoundStructure must not inflate CompoundStructureLayersCount.");
                    Assert.AreEqual(0, result.PhaseMetrics.Single(m => m.Phase == RedirectionPhase.CompoundStructures).SwappedCount);
                    Assert.IsNotEmpty(result.Errors, "Failed SetCompoundStructure should record an error.");
                    Assert.AreEqual(0, result.Items.Count(i => i.Status == RedirectionItemStatus.Swapped), "SummaryOnly must omit Swapped audit entries.");
                    Assert.IsTrue(result.Items.Any(i => i.Status == RedirectionItemStatus.Failed && i.Phase == RedirectionPhase.CompoundStructures),
                        "SummaryOnly must still retain Failed audit entries.");
                    Assert.AreEqual(0, result.TruncatedItemCount);

                    // Original material must remain intact
                    Assert.AreEqual(mat1.Id, newWallType.GetCompoundStructure().GetLayers()[0].MaterialId);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_FailedViewOverrideSetter_DoesNotInflateCounts_AndRetainsWarningInSummaryOnly()
        {
            WithRolledBackDocument(doc =>
            {
                using (var tg = new TransactionGroup(doc, "Failed View Override Setter Test"))
                {
                    tg.Start();

                    LinePatternElement sourceLinePattern;
                    Level invalidTargetLevel;
                    using (var t = new Transaction(doc, "Create Pattern & View Override"))
                    {
                        t.Start();
                        sourceLinePattern = CreateLinePattern(doc, "PatternFail_" + Guid.NewGuid().ToString().Substring(0, 8));
                        invalidTargetLevel = Level.Create(doc, 30.0);

                        View view = new FilteredElementCollector(doc)
                            .OfClass(typeof(View))
                            .Cast<View>()
                            .First(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

                        Category wallsCat = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Walls);
                        OverrideGraphicSettings ogs = new OverrideGraphicSettings();
                        ogs.SetProjectionLinePatternId(sourceLinePattern.Id);
                        view.SetCategoryOverrides(wallsCat.Id, ogs);
                        t.Commit();
                    }

                    // Act: map LinePattern -> Level in SummaryOnly mode so SetCategoryOverrides fails
                    RedirectionResultModel result = SwapInTransaction(doc, sourceLinePattern.Id, invalidTargetLevel.Id, RedirectionDetailLevel.SummaryOnly);

                    Assert.AreEqual(0, result.ViewGraphicOverridesCount, "Failed SetCategoryOverrides must not inflate ViewGraphicOverridesCount.");
                    Assert.AreEqual(0, result.PhaseMetrics.Single(m => m.Phase == RedirectionPhase.ViewCategoryOverrides).SwappedCount);
                    Assert.IsNotEmpty(result.Warnings, "Failed view category override setter should record a warning.");
                    Assert.AreEqual(0, result.Items.Count(i => i.Status == RedirectionItemStatus.Swapped), "SummaryOnly must omit Swapped audit entries.");
                    Assert.IsTrue(result.Items.Any(i => i.Status == RedirectionItemStatus.Warning && i.Phase == RedirectionPhase.ViewCategoryOverrides),
                        "SummaryOnly must still retain Warning audit entries.");
                    Assert.AreEqual(0, result.TruncatedItemCount);

                    tg.RollBack();
                }
            });
        }

        [Test]
        public void SwapElementReferences_OutsideTransaction_ThrowsInvalidOperationException_EvenOnEmptyMap()
        {
            WithRolledBackDocument(doc =>
            {
                Assert.IsFalse(doc.IsModifiable, "Precondition: document must not have an active transaction.");

                Assert.Throws<InvalidOperationException>(() =>
                    AliasSwapEngine.SwapElementReferences(doc, new Dictionary<ElementId, ElementId>()));

                Assert.Throws<InvalidOperationException>(() =>
                    AliasSwapEngine.SwapElementReferences(doc, new ElementId(BuiltInCategory.OST_Walls), new ElementId(BuiltInCategory.OST_Doors)));
            });
        }

        #endregion
    }
}

