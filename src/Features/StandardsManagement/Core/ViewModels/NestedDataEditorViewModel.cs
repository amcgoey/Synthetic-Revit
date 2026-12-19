using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows.Input;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel for the nested data editor window, which handles editing compound layers, visibility overrides, or object properties.
    /// </summary>
    public class NestedDataEditorViewModel : ViewModelBase
    {
        private readonly object _nestedData;
        private readonly ObservableCollection<ElementTypeWrapperVM> _wrappedElements;
        private readonly StandardsEditorCatalogSnapshot? _editorCatalog;
        private readonly Dictionary<ParameterWrapperVM, PropertyInfo> _pocoPropertiesMapping = new Dictionary<ParameterWrapperVM, PropertyInfo>();

        /// <summary>
        /// Gets a value indicating whether the editor is in compound layers mode.
        /// </summary>
        public bool IsLayersMode { get; }

        /// <summary>
        /// Gets a value indicating whether the editor is in visibility overrides mode.
        /// </summary>
        public bool IsOverridesMode { get; }

        /// <summary>
        /// Gets a value indicating whether the editor is in property grid mode.
        /// </summary>
        public bool IsPropertyGridMode { get; }

        /// <summary>
        /// Gets the collection of compound structure layer rows.
        /// </summary>
        public ObservableCollection<CompoundLayerRowVM> Layers { get; } = new ObservableCollection<CompoundLayerRowVM>();

        /// <summary>
        /// Gets the collection of visibility override rows.
        /// </summary>
        public ObservableCollection<VisibilityOverrideRowVM> Overrides { get; } = new ObservableCollection<VisibilityOverrideRowVM>();

        /// <summary>
        /// Gets the collection of properties shown in the property grid mode.
        /// </summary>
        public ObservableCollection<ParameterWrapperVM> PropertyGridProperties { get; private set; } = new ObservableCollection<ParameterWrapperVM>();

        /// <summary>
        /// Gets the list of available materials.
        /// </summary>
        public List<string> AvailableMaterials { get; } = new List<string> { "<By Category>" };

        /// <summary>
        /// Gets the list of available patterns.
        /// </summary>
        public List<string> AvailablePatterns { get; } = new List<string> { "<None>" };

        /// <summary>
        /// Gets the list of available line styles.
        /// </summary>
        public List<string> AvailableLineStyles { get; } = new List<string> { "<None>" };

        /// <summary>
        /// Gets the Save command.
        /// </summary>
        public ICommand SaveCommand { get; }

        /// <summary>
        /// Gets the Cancel command.
        /// </summary>
        public ICommand CancelCommand { get; }

        /// <summary>
        /// Gets or sets the close action for the window.
        /// </summary>
        public Action? CloseAction { get; set; }

        /// <summary>
        /// Gets a value indicating the dialog result status when the window is closed.
        /// </summary>
        public bool DialogResult { get; private set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="NestedDataEditorViewModel"/> class.
        /// </summary>
        /// <param name="nestedData">The nested data object to edit.</param>
        /// <param name="wrappedElements">A collection of wrapped elements for reference lookup.</param>
        /// <param name="editorCatalog">Optional active-document catalog snapshot for reference and category override lookups.</param>
        public NestedDataEditorViewModel(
            object nestedData,
            ObservableCollection<ElementTypeWrapperVM> wrappedElements,
            StandardsEditorCatalogSnapshot? editorCatalog = null)
        {
            _nestedData = nestedData ?? throw new ArgumentNullException(nameof(nestedData));
            _wrappedElements = wrappedElements ?? new ObservableCollection<ElementTypeWrapperVM>();
            _editorCatalog = editorCatalog;

            SaveCommand = new RelayCommand(_ => ExecuteSave());
            CancelCommand = new RelayCommand(_ => ExecuteCancel());

            // Populate references lookup tables
            PopulateAvailableReferences();

            // Determine active mode
            if (nestedData is CompoundStructureModel csModel)
            {
                IsLayersMode = true;
                if (csModel.Layers != null)
                {
                    foreach (var layer in csModel.Layers)
                    {
                        Layers.Add(new CompoundLayerRowVM(layer, AvailableMaterials));
                    }
                }
            }
            else if (nestedData is List<CategoryGraphicOverridesModel> overridesList)
            {
                IsOverridesMode = true;
                PopulateOverrides(overridesList);

                var cv = System.Windows.Data.CollectionViewSource.GetDefaultView(Overrides);
                if (cv != null)
                {
                    cv.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("GroupName"));
                    cv.SortDescriptions.Add(new SortDescription("GroupName", ListSortDirection.Ascending));
                    cv.SortDescriptions.Add(new SortDescription("IsSubcategory", ListSortDirection.Ascending));
                    cv.SortDescriptions.Add(new SortDescription("CategoryName", ListSortDirection.Ascending));
                }
            }
            else if (nestedData is IEnumerable && !(nestedData is string))
            {
                // Fallback for other lists (e.g. if they are lists of POCOs)
                IsPropertyGridMode = true;
                PopulatePropertyGridFromPoco(nestedData);
            }
            else
            {
                // Single nested complex object
                IsPropertyGridMode = true;
                PopulatePropertyGridFromPoco(nestedData);
            }
        }

        private void PopulateAvailableReferences()
        {
            if (_editorCatalog != null)
            {
                foreach (string matName in _editorCatalog.AvailableMaterials)
                {
                    if (!string.IsNullOrEmpty(matName) && !AvailableMaterials.Contains(matName))
                        AvailableMaterials.Add(matName);
                }

                foreach (string fpName in _editorCatalog.AvailablePatterns)
                {
                    if (!string.IsNullOrEmpty(fpName) && !AvailablePatterns.Contains(fpName))
                        AvailablePatterns.Add(fpName);
                }

                foreach (string lpName in _editorCatalog.AvailableLinePatterns)
                {
                    if (!string.IsNullOrEmpty(lpName) && !AvailableLineStyles.Contains(lpName))
                        AvailableLineStyles.Add(lpName);
                }
            }

            foreach (var el in _wrappedElements)
            {
                if (string.Equals(el.Class, "Autodesk.Revit.DB.Material", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(el.Name) && !AvailableMaterials.Contains(el.Name))
                        AvailableMaterials.Add(el.Name);
                }
                else if (string.Equals(el.Class, "Autodesk.Revit.DB.FillPatternElement", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(el.Name) && !AvailablePatterns.Contains(el.Name))
                        AvailablePatterns.Add(el.Name);
                }
                else if (string.Equals(el.Class, "Autodesk.Revit.DB.LinePatternElement", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrEmpty(el.Name) && !AvailableLineStyles.Contains(el.Name))
                        AvailableLineStyles.Add(el.Name);
                }
            }

            // Distinct and sort (putting "<None>" or "<By Category>" at the top)
            SortReferenceList(AvailableMaterials);
            SortReferenceList(AvailablePatterns);
            SortReferenceList(AvailableLineStyles);
        }

        private void PopulateOverrides(List<CategoryGraphicOverridesModel> existingOverrides)
        {
            Overrides.Clear();

            if (_editorCatalog != null && _editorCatalog.DefaultCategoryOverrides.Count > 0)
            {
                var existingLookup = new Dictionary<(string Parent, string Category), CategoryGraphicOverridesModel>(OverrideKeyComparer.Instance);
                if (existingOverrides != null)
                {
                    foreach (var ov in existingOverrides)
                    {
                        if (ov.Category?.Name != null)
                        {
                            existingLookup[BuildOverrideKey(ov)] = ov;
                        }
                    }
                }

                foreach (CategoryGraphicOverridesModel defaultOverride in _editorCatalog.DefaultCategoryOverrides)
                {
                    CategoryGraphicOverridesModel effectiveOverride;
                    if (defaultOverride.Category?.Name != null &&
                        existingLookup.TryGetValue(BuildOverrideKey(defaultOverride), out CategoryGraphicOverridesModel? found))
                    {
                        effectiveOverride = found;
                    }
                    else
                    {
                        effectiveOverride = CloneOverrideTemplate(defaultOverride);
                    }

                    Overrides.Add(new VisibilityOverrideRowVM(effectiveOverride, AvailablePatterns, AvailableLineStyles));
                }
            }
            else if (existingOverrides != null)
            {
                foreach (var overrideModel in existingOverrides)
                {
                    Overrides.Add(new VisibilityOverrideRowVM(overrideModel, AvailablePatterns, AvailableLineStyles));
                }
            }
        }

        private static (string Parent, string Category) BuildOverrideKey(CategoryGraphicOverridesModel ov)
        {
            return (ov.ParentCategory?.Name ?? string.Empty, ov.Category?.Name ?? string.Empty);
        }

        private sealed class OverrideKeyComparer : IEqualityComparer<(string Parent, string Category)>
        {
            public static readonly OverrideKeyComparer Instance = new OverrideKeyComparer();

            public bool Equals((string Parent, string Category) x, (string Parent, string Category) y)
            {
                return string.Equals(x.Parent, y.Parent, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(x.Category, y.Category, StringComparison.OrdinalIgnoreCase);
            }

            public int GetHashCode((string Parent, string Category) obj)
            {
                unchecked
                {
                    int h1 = StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Parent ?? string.Empty);
                    int h2 = StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Category ?? string.Empty);
                    return (h1 * 397) ^ h2;
                }
            }
        }

        private static CategoryGraphicOverridesModel CloneOverrideTemplate(CategoryGraphicOverridesModel template)
        {
            return new CategoryGraphicOverridesModel
            {
                Category = template.Category == null ? null : new CategoryIdModel
                {
                    Name = template.Category.Name,
                    Id = template.Category.Id,
                    IsTemplate = template.Category.IsTemplate
                },
                ParentCategory = template.ParentCategory == null ? null : new CategoryIdModel
                {
                    Name = template.ParentCategory.Name,
                    Id = template.ParentCategory.Id,
                    IsTemplate = template.ParentCategory.IsTemplate
                },
                IsHidden = template.IsHidden,
                GraphicOverride = new OverrideGraphicSettingsModel
                {
                    IsModified = false,
                    SurfaceBackgroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    SurfaceForegroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    ProjectionLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Category = "" },
                    CutBackgroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    CutForegroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    CutLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Category = "" }
                }
            };
        }

        private void SortReferenceList(List<string> list)
        {
            var sorted = list.Distinct().OrderBy(s => (s == "<None>" || s == "<By Category>") ? "" : s).ToList();
            list.Clear();
            list.AddRange(sorted);
        }

        private void PopulatePropertyGridFromPoco(object poco)
        {
            PropertyGridProperties = new ObservableCollection<ParameterWrapperVM>();
            if (poco == null) return;

            foreach (var prop in poco.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.GetIndexParameters().Length > 0 || !prop.CanRead) continue;

                string name = prop.Name;
                string valueStr = "";
                object? val = prop.GetValue(poco);
                ElementIdModel? valElemId = null;
                string storageType = "String";

                if (val != null)
                {
                    if (val is ElementIdModel eId)
                    {
                        valElemId = eId;
                        valueStr = eId.Name ?? "";
                        storageType = "ElementId";
                    }
                    else
                    {
                        valueStr = val.ToString() ?? "";
                        if (val is int || val is long) storageType = "Integer";
                        else if (val is double || val is float) storageType = "Double";
                        else if (val is bool) storageType = "Boolean";
                    }
                }

                bool isReadOnly = !prop.CanWrite;
                var paramModel = new ParameterModel(
                    new ParameterIdModel { Name = name, StorageType = storageType },
                    valueStr,
                    valElemId,
                    isReadOnly);
                var wrapper = new ParameterWrapperVM(paramModel, null, null, null, null, _editorCatalog, () => _wrappedElements);
                PropertyGridProperties.Add(wrapper);
                _pocoPropertiesMapping[wrapper] = prop;
            }
        }

        private void ExecuteSave()
        {
            // Sync properties back to models
            if (IsLayersMode && _nestedData is CompoundStructureModel csModel)
            {
                csModel.Layers.Clear();
                foreach (var row in Layers)
                {
                    csModel.Layers.Add(row.GetUpdatedLayer());
                }
            }
            else if (IsOverridesMode && _nestedData is List<CategoryGraphicOverridesModel> overridesList)
            {
                overridesList.Clear();
                foreach (var row in Overrides)
                {
                    row.SyncBackToOverride();
                    if (row.IsModelModified())
                    {
                        overridesList.Add(row.GetOverrideModel());
                    }
                }
            }
            else if (IsPropertyGridMode)
            {
                SavePropertyGridChanges(_nestedData);
            }

            DialogResult = true;
            CloseAction?.Invoke();
        }

        private void SavePropertyGridChanges(object poco)
        {
            if (poco == null) return;
            foreach (var wrapper in PropertyGridProperties)
            {
                if (wrapper.IsReadOnly) continue;
                if (_pocoPropertiesMapping.TryGetValue(wrapper, out var prop))
                {
                    try
                    {
                        if (prop.PropertyType == typeof(ElementIdModel))
                        {
                            prop.SetValue(poco, wrapper.ValueElemId);
                        }
                        else if (prop.PropertyType == typeof(string))
                        {
                            prop.SetValue(poco, wrapper.Value);
                        }
                        else if (prop.PropertyType == typeof(bool))
                        {
                            prop.SetValue(poco, wrapper.Value == "True" || wrapper.Value == "true" || wrapper.Value == "1");
                        }
                        else if (prop.PropertyType == typeof(int))
                        {
                            if (int.TryParse(wrapper.Value, out int intVal))
                            {
                                prop.SetValue(poco, intVal);
                            }
                        }
                        else if (prop.PropertyType == typeof(double))
                        {
                            if (double.TryParse(wrapper.Value, out double doubleVal))
                            {
                                prop.SetValue(poco, doubleVal);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[StandardsManagement] Error setting property {prop.Name}: {ex.Message}");
                    }
                }
            }
        }

        private void ExecuteCancel()
        {
            DialogResult = false;
            CloseAction?.Invoke();
        }
    }

    /// <summary>
    /// Wrapper for compound structure layers.
    /// </summary>
    public class CompoundLayerRowVM : ViewModelBase
    {
        private readonly SerialCompoundStructureLayer _layer;

        /// <summary>
        /// Gets or sets the function of the layer.
        /// </summary>
        public string Function { get; set; }

        /// <summary>
        /// Gets or sets the width of the layer.
        /// </summary>
        public double Width { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the layer cap flag is set.
        /// </summary>
        public bool LayerCapFlag { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the structural material flag is set.
        /// </summary>
        public bool StructuralMaterial { get; set; }

        private int _priority;
        /// <summary>
        /// Gets or sets the priority of the layer.
        /// </summary>
        public int Priority
        {
            get => _priority;
            set => SetProperty(ref _priority, value);
        }

        private string _selectedMaterial = string.Empty;
        /// <summary>
        /// Gets or sets the name of the selected material for this layer.
        /// </summary>
        public string SelectedMaterial
        {
            get => _selectedMaterial;
            set => SetProperty(ref _selectedMaterial, value);
        }

        /// <summary>
        /// Gets the list of available materials.
        /// </summary>
        public List<string> MaterialsList { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="CompoundLayerRowVM"/> class.
        /// </summary>
        /// <param name="layer">The serial compound structure layer model.</param>
        /// <param name="materialsList">The list of available materials.</param>
        public CompoundLayerRowVM(SerialCompoundStructureLayer layer, List<string> materialsList)
        {
            _layer = layer ?? throw new ArgumentNullException(nameof(layer));
            MaterialsList = materialsList;

            Function = layer.Function;
            Width = layer.Width;
            LayerCapFlag = layer.LayerCapFlag;
            StructuralMaterial = layer.StructuralMaterial;
            Priority = layer.Priority;

            SelectedMaterial = (layer.MaterialId == null || string.IsNullOrEmpty(layer.MaterialId.Name))
                ? "<By Category>"
                : layer.MaterialId.Name;
        }

        /// <summary>
        /// Gets the updated compound structure layer model with modified properties synced back.
        /// </summary>
        /// <returns>The updated layer model.</returns>
        public SerialCompoundStructureLayer GetUpdatedLayer()
        {
            _layer.Function = Function;
            _layer.Width = Width;
            _layer.LayerCapFlag = LayerCapFlag;
            _layer.StructuralMaterial = StructuralMaterial;
            _layer.Priority = Priority;

            if (_layer.MaterialId == null)
            {
                _layer.MaterialId = new ElementIdModel { Class = "Autodesk.Revit.DB.Material", Category = "Materials" };
            }

            if (SelectedMaterial == "<By Category>" || SelectedMaterial == "<None>" || string.IsNullOrEmpty(SelectedMaterial))
            {
                _layer.MaterialId.Name = "";
                _layer.MaterialId.Id = 0;
                _layer.MaterialId.UniqueId = null;
            }
            else
            {
                _layer.MaterialId.Name = SelectedMaterial;
                _layer.MaterialId.Id = 0;
                _layer.MaterialId.UniqueId = null;
            }

            return _layer;
        }
    }

    /// <summary>
    /// Wrapper for category graphic overrides.
    /// </summary>
    public class VisibilityOverrideRowVM : ViewModelBase
    {
        private readonly CategoryGraphicOverridesModel _override;

        /// <summary>
        /// Gets the name of the category.
        /// </summary>
        public string CategoryName => _override.Category?.Name ?? "Unknown";

        /// <summary>
        /// Gets the name of the parent category.
        /// </summary>
        public string? ParentCategoryName => _override.ParentCategory?.Name;

        /// <summary>
        /// Gets the group name, which is either the parent category name or the category name if it has no parent.
        /// </summary>
        public string GroupName => string.IsNullOrEmpty(ParentCategoryName) ? CategoryName : ParentCategoryName!;

        /// <summary>
        /// Gets a value indicating whether this category is a subcategory.
        /// </summary>
        public bool IsSubcategory => !string.IsNullOrEmpty(ParentCategoryName);

        private bool _isVisible;
        /// <summary>
        /// Gets or sets a value indicating whether the category is visible.
        /// </summary>
        public bool IsVisible
        {
            get => _isVisible;
            set => SetProperty(ref _isVisible, value);
        }

        private bool _halftone;
        /// <summary>
        /// Gets or sets a value indicating whether the category is drawn in halftone.
        /// </summary>
        public bool Halftone
        {
            get => _halftone;
            set => SetProperty(ref _halftone, value);
        }

        private int _transparency;
        /// <summary>
        /// Gets or sets the transparency of the category.
        /// </summary>
        public int Transparency
        {
            get => _transparency;
            set => SetProperty(ref _transparency, value);
        }

        private int _projectionLineWeight;
        /// <summary>
        /// Gets or sets the projection line weight.
        /// </summary>
        public int ProjectionLineWeight
        {
            get => _projectionLineWeight;
            set => SetProperty(ref _projectionLineWeight, value);
        }

        private string _projectionLineColor = string.Empty;
        /// <summary>
        /// Gets or sets the projection line color.
        /// </summary>
        public string ProjectionLineColor
        {
            get => _projectionLineColor;
            set => SetProperty(ref _projectionLineColor, value);
        }

        private string _selectedProjectionLinePattern = string.Empty;
        /// <summary>
        /// Gets or sets the selected projection line pattern.
        /// </summary>
        public string SelectedProjectionLinePattern
        {
            get => _selectedProjectionLinePattern;
            set => SetProperty(ref _selectedProjectionLinePattern, value);
        }

        private int _cutLineWeight;
        /// <summary>
        /// Gets or sets the cut line weight.
        /// </summary>
        public int CutLineWeight
        {
            get => _cutLineWeight;
            set => SetProperty(ref _cutLineWeight, value);
        }

        private string _cutLineColor = string.Empty;
        /// <summary>
        /// Gets or sets the cut line color.
        /// </summary>
        public string CutLineColor
        {
            get => _cutLineColor;
            set => SetProperty(ref _cutLineColor, value);
        }

        private string _selectedCutLinePattern = string.Empty;
        /// <summary>
        /// Gets or sets the selected cut line pattern.
        /// </summary>
        public string SelectedCutLinePattern
        {
            get => _selectedCutLinePattern;
            set => SetProperty(ref _selectedCutLinePattern, value);
        }

        private string _detailLevel = string.Empty;
        /// <summary>
        /// Gets or sets the detail level.
        /// </summary>
        public string DetailLevel
        {
            get => _detailLevel;
            set => SetProperty(ref _detailLevel, value);
        }

        /// <summary>
        /// Gets the list of available patterns.
        /// </summary>
        public List<string> PatternsList { get; }

        /// <summary>
        /// Gets the list of available line styles.
        /// </summary>
        public List<string> LineStylesList { get; }

        /// <summary>
        /// Gets the list of detail levels.
        /// </summary>
        public List<string> DetailLevels { get; } = new List<string> { "Undefined", "Coarse", "Medium", "Fine" };

        /// <summary>
        /// Initializes a new instance of the <see cref="VisibilityOverrideRowVM"/> class.
        /// </summary>
        /// <param name="overrideModel">The override settings model.</param>
        /// <param name="patternsList">The list of available fill patterns.</param>
        /// <param name="lineStylesList">The list of available line styles.</param>
        public VisibilityOverrideRowVM(CategoryGraphicOverridesModel overrideModel, List<string> patternsList, List<string> lineStylesList)
        {
            _override = overrideModel ?? throw new ArgumentNullException(nameof(overrideModel));
            PatternsList = patternsList;
            LineStylesList = lineStylesList;

            IsVisible = !overrideModel.IsHidden;

            // Ensure GraphicOverride is initialized
            if (overrideModel.GraphicOverride == null)
            {
                overrideModel.GraphicOverride = new OverrideGraphicSettingsModel
                {
                    IsModified = true,
                    SurfaceBackgroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    SurfaceForegroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    ProjectionLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Category = "" },
                    CutBackgroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    CutForegroundPatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.FillPatternElement", Category = "" },
                    CutLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement", Category = "" }
                };
            }

            var go = overrideModel.GraphicOverride;
            SelectedProjectionLinePattern = (go.ProjectionLinePatternId == null || string.IsNullOrEmpty(go.ProjectionLinePatternId.Name))
                ? "<None>"
                : go.ProjectionLinePatternId.Name;

            SelectedCutLinePattern = (go.CutLinePatternId == null || string.IsNullOrEmpty(go.CutLinePatternId.Name))
                ? "<None>"
                : go.CutLinePatternId.Name;

            Halftone = go.Halftone;
            Transparency = go.Transparency;
            ProjectionLineWeight = go.ProjectionLineWeight == -1 ? 0 : go.ProjectionLineWeight;
            ProjectionLineColor = go.ProjectionLineColor != null && go.ProjectionLineColor.IsValid
                ? $"#{go.ProjectionLineColor.Red:X2}{go.ProjectionLineColor.Green:X2}{go.ProjectionLineColor.Blue:X2}"
                : "#FFFFFF";

            CutLineWeight = go.CutLineWeight == -1 ? 0 : go.CutLineWeight;
            CutLineColor = go.CutLineColor != null && go.CutLineColor.IsValid
                ? $"#{go.CutLineColor.Red:X2}{go.CutLineColor.Green:X2}{go.CutLineColor.Blue:X2}"
                : "#FFFFFF";

            DetailLevel = go.DetailLevel != null ? go.DetailLevel.Value : "Undefined";
        }

        /// <summary>
        /// Checks if the model has been modified.
        /// </summary>
        /// <returns>True if modified, false otherwise.</returns>
        public bool IsModelModified()
        {
            if (!IsVisible) return true;
            if (Halftone) return true;
            if (Transparency != 0) return true;
            if (ProjectionLineWeight != 0) return true;
            if (!string.IsNullOrEmpty(ProjectionLineColor) && !string.Equals(ProjectionLineColor, "#FFFFFF", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(SelectedProjectionLinePattern) && SelectedProjectionLinePattern != "<None>") return true;
            if (CutLineWeight != 0) return true;
            if (!string.IsNullOrEmpty(CutLineColor) && !string.Equals(CutLineColor, "#FFFFFF", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(SelectedCutLinePattern) && SelectedCutLinePattern != "<None>") return true;
            if (!string.IsNullOrEmpty(DetailLevel) && DetailLevel != "Undefined") return true;
            return false;
        }

        /// <summary>
        /// Gets the override model.
        /// </summary>
        /// <returns>The category graphic overrides model.</returns>
        public CategoryGraphicOverridesModel GetOverrideModel()
        {
            return _override;
        }

        /// <summary>
        /// Synchronizes settings from the VM back to the override model.
        /// </summary>
        public void SyncBackToOverride()
        {
            _override.IsHidden = !IsVisible;

            var go = _override.GraphicOverride;
            if (go != null)
            {
                go.IsModified = IsModelModified();
                go.Halftone = Halftone;
                go.Transparency = Transparency;
                go.ProjectionLineWeight = ProjectionLineWeight == 0 ? -1 : ProjectionLineWeight;
                go.CutLineWeight = CutLineWeight == 0 ? -1 : CutLineWeight;

                // Projection Line Pattern
                if (go.ProjectionLinePatternId == null)
                {
                    go.ProjectionLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement" };
                }
                if (SelectedProjectionLinePattern == "<None>" || string.IsNullOrEmpty(SelectedProjectionLinePattern))
                {
                    go.ProjectionLinePatternId.Name = "";
                    go.ProjectionLinePatternId.Id = 0;
                    go.ProjectionLinePatternId.UniqueId = null;
                }
                else
                {
                    go.ProjectionLinePatternId.Name = SelectedProjectionLinePattern;
                    go.ProjectionLinePatternId.Id = 0;
                    go.ProjectionLinePatternId.UniqueId = null;
                }

                // Cut Line Pattern
                if (go.CutLinePatternId == null)
                {
                    go.CutLinePatternId = new ElementIdModel { Class = "Autodesk.Revit.DB.LinePatternElement" };
                }
                if (SelectedCutLinePattern == "<None>" || string.IsNullOrEmpty(SelectedCutLinePattern))
                {
                    go.CutLinePatternId.Name = "";
                    go.CutLinePatternId.Id = 0;
                    go.CutLinePatternId.UniqueId = null;
                }
                else
                {
                    go.CutLinePatternId.Name = SelectedCutLinePattern;
                    go.CutLinePatternId.Id = 0;
                    go.CutLinePatternId.UniqueId = null;
                }

                // Projection Line Color
                if (!string.IsNullOrEmpty(ProjectionLineColor) && ProjectionLineColor.StartsWith("#"))
                {
                    try
                    {
                        var hex = ProjectionLineColor.Substring(1);
                        byte r = Convert.ToByte(hex.Substring(0, 2), 16);
                        byte g = Convert.ToByte(hex.Substring(2, 2), 16);
                        byte b = Convert.ToByte(hex.Substring(4, 2), 16);
                        go.ProjectionLineColor = new ColorModel { Red = r, Green = g, Blue = b, IsValid = true };
                    }
                    catch { go.ProjectionLineColor = new ColorModel { IsValid = false }; }
                }
                else
                {
                    go.ProjectionLineColor = new ColorModel { IsValid = false };
                }

                // Cut Line Color
                if (!string.IsNullOrEmpty(CutLineColor) && CutLineColor.StartsWith("#"))
                {
                    try
                    {
                        var hex = CutLineColor.Substring(1);
                        byte r = Convert.ToByte(hex.Substring(0, 2), 16);
                        byte g = Convert.ToByte(hex.Substring(2, 2), 16);
                        byte b = Convert.ToByte(hex.Substring(4, 2), 16);
                        go.CutLineColor = new ColorModel { Red = r, Green = g, Blue = b, IsValid = true };
                    }
                    catch { go.CutLineColor = new ColorModel { IsValid = false }; }
                }
                else
                {
                    go.CutLineColor = new ColorModel { IsValid = false };
                }

                // Detail Level
                if (go.DetailLevel == null)
                {
                    go.DetailLevel = new EnumModel();
                }
                go.DetailLevel.Value = DetailLevel;
                go.DetailLevel.Type = "Autodesk.Revit.DB.ViewDetailLevel";
            }
        }
    }
}
