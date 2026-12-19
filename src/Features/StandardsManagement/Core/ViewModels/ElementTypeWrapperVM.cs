using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Features.StandardsManagement.Services;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel wrapper for the ElementModel POCO.
    /// Provides change notification, data binding, and editable/read-only field policies.
    /// </summary>
    public class ElementTypeWrapperVM : ViewModelBase, INotifyDataErrorInfo
    {
        private readonly ElementModel _model;
        private readonly ElementModel? _baselineModel;
        private readonly IUserPromptService? _userPromptService;
        private readonly IStandardsDialogService? _dialogService;
        private readonly StandardsEditorCatalogSnapshot? _editorCatalog;
        private readonly Func<IEnumerable<ElementTypeWrapperVM>>? _wrappedElementsProvider;
        private readonly Dictionary<string, List<string>> _errors = new Dictionary<string, List<string>>();
        private string _originalName = string.Empty;
        private List<ParameterWrapperVM>? _harvestedProperties;
        private readonly HashSet<ParameterWrapperVM> _syntheticParameters = new HashSet<ParameterWrapperVM>();

        /// <summary>
        /// Event raised when validation errors change for a property.
        /// </summary>
        public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

        /// <summary>
        /// Gets or sets the group name for categorization in the UI.
        /// </summary>
        public string Group { get; set; } = string.Empty;

        private bool _isSelected;

        /// <summary>
        /// Gets or sets whether this element is selected in the TreeView.
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// Gets a value indicating whether this element or any of its parameters has unsaved changes.
        /// </summary>
        public bool IsDirty
        {
            get
            {
                string original = _baselineModel?.Name ?? _originalName;
                bool harvestedDirty = _harvestedProperties != null && _harvestedProperties.Any(p => p.IsDirty);
                return Name != original || Parameters.Any(p => p.IsDirty) || harvestedDirty;
            }
        }

        /// <summary>
        /// Gets the collection of parameter ViewModels.
        /// </summary>
        public ObservableCollection<ParameterWrapperVM> Parameters { get; }

        /// <summary>
        /// Callback function to check if this name is a duplicate.
        /// </summary>
        public Func<ElementTypeWrapperVM, string, bool>? IsNameDuplicateCallback { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="ElementTypeWrapperVM"/> class.
        /// </summary>
        /// <param name="model">The underlying ElementModel POCO.</param>
        /// <param name="baselineModel">The matching baseline ElementModel for on-the-fly dirty tracking.</param>
        /// <param name="userPromptService">Optional user prompt service for nested editor notifications.</param>
        /// <param name="dialogService">Optional standards dialog service for opening nested data editors.</param>
        /// <param name="editorCatalog">Optional active-document catalog snapshot for reference lookups.</param>
        /// <param name="wrappedElementsProvider">Optional provider for staged/source element wrappers.</param>
        public ElementTypeWrapperVM(
            ElementModel model,
            ElementModel? baselineModel = null,
            IUserPromptService? userPromptService = null,
            IStandardsDialogService? dialogService = null,
            StandardsEditorCatalogSnapshot? editorCatalog = null,
            Func<IEnumerable<ElementTypeWrapperVM>>? wrappedElementsProvider = null)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _baselineModel = baselineModel;
            _userPromptService = userPromptService;
            _dialogService = dialogService;
            _editorCatalog = editorCatalog;
            _wrappedElementsProvider = wrappedElementsProvider;

            // Populate the Parameters collection by iterating over the POCO's parameters
            Parameters = new ObservableCollection<ParameterWrapperVM>();
            if (_model.Parameters != null)
            {
                foreach (var param in _model.Parameters)
                {
                    ParameterModel? baselineParam = null;
                    if (_baselineModel?.Parameters != null)
                    {
                        baselineParam = _baselineModel.Parameters.FirstOrDefault(p => p.ParameterId?.Name == param.ParameterId?.Name);
                    }
                    Parameters.Add(CreateParameterWrapper(param, _model, baselineParam));
                }
            }

            // Add pseudo-parameters for complex structures
            if (_model is HostObjTypeModel)
            {
                AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                    new ParameterIdModel { Name = "CompoundStructure", StorageType = "ComplexNested" },
                    "Complex structure data",
                    null,
                    false
                ), _model, null));
            }
            else if (_model is ViewModel)
            {
                AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                    new ParameterIdModel { Name = "VisibilityGraphics", StorageType = "ComplexNested" },
                    "Complex graphics override data",
                    null,
                    false
                ), _model, null));
            }

            // Expose native readable properties for special classes:
            if (string.Equals(_model.Class, "Autodesk.Revit.DB.FillPatternElement", StringComparison.OrdinalIgnoreCase))
            {
                if (_model is FillPatternElementModel fpModel)
                {
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "Target", StorageType = "String" },
                        fpModel.Pattern?.Target.ToString() ?? "",
                        null, true
                    ), _model, null));
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "HostOrientation", StorageType = "String" },
                        fpModel.Pattern?.HostOrientation.ToString() ?? "",
                        null, true
                    ), _model, null));
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "GridCount", StorageType = "Integer" },
                        fpModel.Pattern?.FillGrids?.Count.ToString() ?? "0",
                        null, true
                    ), _model, null));
                }
            }
            else if (string.Equals(_model.Class, "Autodesk.Revit.DB.LinePatternElement", StringComparison.OrdinalIgnoreCase))
            {
                if (_model is LinePatternElementModel lpModel)
                {
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "SegmentCount", StorageType = "Integer" },
                        lpModel.Segments?.Count.ToString() ?? "0",
                        null, true
                    ), _model, null));
                    if (lpModel.Segments != null)
                    {
                        string desc = string.Join(", ", lpModel.Segments.Select(s => $"{s.Type}: {s.Length}"));
                        AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                            new ParameterIdModel { Name = "Segments", StorageType = "String" },
                            desc,
                            null, true
                        ), _model, null));
                    }
                }
            }
            else if (string.Equals(_model.Class, "Autodesk.Revit.DB.ParameterFilterElement", StringComparison.OrdinalIgnoreCase))
            {
                if (_model is ParameterFilterElementModel pfm && pfm.Categories != null)
                {
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "FilterCategories", StorageType = "String" },
                        string.Join(", ", pfm.Categories.Select(c => c.Name)),
                        null, true
                    ), _model, null));
                }
                else
                {
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "FilterCategories", StorageType = "String" },
                        "Offline / Not loaded",
                        null, true
                    ), _model, null));
                }
            }
            else if (string.Equals(_model.Class, "Autodesk.Revit.DB.SharedParameterElement", StringComparison.OrdinalIgnoreCase))
            {
                if (_model is ParameterElementModel pem && !string.IsNullOrEmpty(pem.SharedParameterGuid))
                {
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "GUID", StorageType = "String" },
                        pem.SharedParameterGuid!,
                        null, true
                    ), _model, null));
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "ParameterName", StorageType = "String" },
                        pem.Name,
                        null, true
                    ), _model, null));
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "ParameterGroup", StorageType = "String" },
                        pem.ParameterGroup ?? string.Empty,
                        null, true
                    ), _model, null));
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "ParameterType", StorageType = "String" },
                        pem.ParameterType ?? string.Empty,
                        null, true
                    ), _model, null));
                }
                else
                {
                    AddSyntheticParameter(CreateParameterWrapper(new ParameterModel(
                        new ParameterIdModel { Name = "GUID", StorageType = "String" },
                        "Offline / Not loaded",
                        null, true
                    ), _model, null));
                }
            }

            // Harvest and prepend POCO properties to the top of the Parameters collection
            var harvested = HarvestPocoProperties();
            for (int i = harvested.Count - 1; i >= 0; i--)
            {
                var item = harvested[i];
                if (!Parameters.Any(p => string.Equals(p.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    _syntheticParameters.Add(item);
                    Parameters.Insert(0, item);
                }
            }

            _originalName = _baselineModel?.Name ?? model.Name ?? string.Empty;
            foreach (var param in Parameters)
            {
                param.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(ParameterWrapperVM.IsDirty))
                    {
                        OnPropertyChanged(nameof(IsDirty));
                    }
                };
            }
        }

        private void AddSyntheticParameter(ParameterWrapperVM wrapper)
        {
            _syntheticParameters.Add(wrapper);
            Parameters.Add(wrapper);
        }

        private ParameterWrapperVM CreateParameterWrapper(ParameterModel model, ElementModel? parentModel, ParameterModel? baselineParamModel)
        {
            return new ParameterWrapperVM(
                model,
                parentModel,
                baselineParamModel,
                _userPromptService,
                _dialogService,
                _editorCatalog,
                _wrappedElementsProvider);
        }

        /// <summary>
        /// Gets whether the element's name is editable.
        /// Root/built-in categories and subcategories cannot be renamed.
        /// </summary>
        public bool IsNameEditable
        {
            get
            {
                if (_model is CategoryModel cat)
                {
                    return cat.Id >= 0;
                }
                return true;
            }
        }

        /// <summary>
        /// Gets or sets the name of the Element Type.
        /// Updates the underlying POCO and raises PropertyChanged.
        /// </summary>
        public string Name
        {
            get => _model.Name;
            set
            {
                if (_model.Name != value)
                {
                    _model.Name = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsDirty));
                    ValidateName();
                }
            }
        }

        /// <summary>
        /// Gets or sets the element aliases as a comma-separated string.
        /// </summary>
        public string AliasesString
        {
            get
            {
                if (_model.Aliases == null || _model.Aliases.Count == 0)
                {
                    return string.Empty;
                }
                return string.Join(", ", _model.Aliases);
            }
            set
            {
                var list = string.IsNullOrWhiteSpace(value)
                    ? new List<string>()
                    : value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                           .Select(s => s.Trim())
                           .Where(s => !string.IsNullOrEmpty(s))
                           .ToList();

                bool isEqual = _model.Aliases != null && _model.Aliases.SequenceEqual(list);
                if (!isEqual)
                {
                    _model.Aliases = list;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Gets the class of the Element Type.
        /// This field is read-only.
        /// </summary>
        public string Class => _model.Class;

        /// <summary>
        /// Gets the category of the Element Type.
        /// This field is read-only.
        /// </summary>
        public string Category => _model.Category;

        /// <summary>
        /// Gets the Level 1 category/type grouping.
        /// </summary>
        public string CategoryGroupLevel1
        {
            get
            {
                if (_model is CategoryModel cat)
                {
                    return cat.CategoryGroupLevel1;
                }
                return this.Group;
            }
        }

        /// <summary>
        /// Gets the Level 2 parent category/type grouping.
        /// </summary>
        public string CategoryGroupLevel2
        {
            get
            {
                if (_model is CategoryModel cat)
                {
                    return cat.CategoryGroupLevel2;
                }
                return this.Class;
            }
        }

        /// <summary>
        /// Synchronizes and returns the updated ElementModel POCO for future serialization.
        /// </summary>
        /// <returns>The updated ElementModel POCO.</returns>
        public ElementModel GetUpdatedModel()
        {
            // Sync real parameters back to the model list while excluding synthetic UI wrappers
            _model.Parameters = Parameters
                .Where(p => !_syntheticParameters.Contains(p))
                .Select(p => p.GetModel())
                .ToList();
            return _model;
        }

        #region INotifyDataErrorInfo Implementation

        /// <summary>
        /// Gets whether there are any validation errors.
        /// </summary>
        public bool HasErrors => _errors.Any(kvp => kvp.Value != null && kvp.Value.Count > 0);

        /// <summary>
        /// Gets the validation errors for a specific property.
        /// </summary>
        /// <param name="propertyName">The name of the property to get errors for.</param>
        /// <returns>A collection of error messages.</returns>
        public IEnumerable GetErrors(string? propertyName)
        {
            if (string.IsNullOrEmpty(propertyName))
            {
                return _errors.Values.SelectMany(x => x);
            }

            if (_errors.TryGetValue(propertyName!, out var errors))
            {
                return errors;
            }

            return Enumerable.Empty<string>();
        }

        /// <summary>
        /// Raises the ErrorsChanged event and notifies that HasErrors has changed.
        /// </summary>
        /// <param name="propertyName">The name of the property whose validation errors changed.</param>
        protected virtual void OnErrorsChanged(string propertyName)
        {
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(propertyName));
            OnPropertyChanged(nameof(HasErrors));
        }

        /// <summary>
        /// Validates the Name property to check for duplicate names within the same category.
        /// </summary>
        public void ValidateName()
        {
            // Clear existing errors for Name first
            if (_errors.ContainsKey(nameof(Name)))
            {
                _errors.Remove(nameof(Name));
                OnErrorsChanged(nameof(Name));
            }

            if (string.IsNullOrWhiteSpace(Name))
            {
                AddError(nameof(Name), "Name cannot be empty.");
            }
            else if (IsNameDuplicateCallback != null && IsNameDuplicateCallback(this, Name))
            {
                AddError(nameof(Name), $"An item with the name '{Name}' already exists in this category.");
            }
        }

        /// <summary>
        /// Adds a validation error to the dictionary and triggers ErrorsChanged.
        /// </summary>
        private void AddError(string propertyName, string error)
        {
            if (!_errors.TryGetValue(propertyName, out var errors))
            {
                errors = new List<string>();
                _errors[propertyName] = errors;
            }

            if (!errors.Contains(error))
            {
                errors.Add(error);
                OnErrorsChanged(propertyName);
            }
        }

        #endregion

        /// <summary>
        /// Reflection sweep to harvest all public properties on the underlying POCO, excluding Name, Class, Aliases, and [JsonIgnore] properties.
        /// </summary>
        public List<ParameterWrapperVM> HarvestPocoProperties()
        {
            if (_harvestedProperties != null)
            {
                return _harvestedProperties;
            }

            var list = new List<ParameterWrapperVM>();
            var type = _model.GetType();
            var properties = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

            foreach (var prop in properties)
            {
                // Exclude base properties of ElementModel and basic metadata
                if (prop.DeclaringType == typeof(ElementModel) ||
                    prop.Name == "Name" ||
                    prop.Name == "Class" ||
                    prop.Name == "Aliases" ||
                    prop.Name == "Id" ||
                    prop.Name == "UniqueId" ||
                    prop.Name == "Parameters" ||
                    prop.Name == "Category" ||
                    prop.Name == "ElementId" ||
                    prop.Name == "Element" ||
                    prop.Name == "Document" ||
                    prop.Name == "IsTemplate" ||
                    prop.Name == nameof(ViewModel.IsViewTemplate) ||
                    prop.Name == nameof(ViewModel.ViewType))
                {
                    continue;
                }

                // Check for [JsonIgnore] attribute
                if (prop.GetCustomAttributes(typeof(Newtonsoft.Json.JsonIgnoreAttribute), true).Any())
                {
                    continue;
                }

                // Get getter and setter
                var getMethod = prop.GetMethod;
                var setMethod = prop.SetMethod;

                if (getMethod == null) continue; // Property must be readable

                bool isReadOnly = setMethod == null || !setMethod.IsPublic;

                // Let's determine if it's primitive or complex
                var propType = prop.PropertyType;
                var underlyingType = Nullable.GetUnderlyingType(propType);
                var targetType = underlyingType ?? propType;

                bool isPrimitive = targetType.IsPrimitive ||
                                   targetType.IsEnum ||
                                   targetType == typeof(string) ||
                                   targetType == typeof(decimal) ||
                                   targetType == typeof(DateTime) ||
                                   targetType == typeof(Guid);

                if (isPrimitive)
                {
                    // Construct a dummy ParameterModel for UI compatibility
                    var val = prop.GetValue(_model);
                    var valStr = val?.ToString() ?? string.Empty;

                    var dummyParam = new ParameterModel(
                        new ParameterIdModel { Name = prop.Name, StorageType = targetType.Name },
                        valStr,
                        null,
                        isReadOnly
                    );

                    // Find corresponding baseline value for dirty tracking if available
                    ParameterModel? baselineParam = null;
                    if (_baselineModel != null)
                    {
                        var baselineProp = _baselineModel.GetType().GetProperty(prop.Name);
                        if (baselineProp != null)
                        {
                            var baseVal = baselineProp.GetValue(_baselineModel);
                            baselineParam = new ParameterModel(
                                new ParameterIdModel { Name = prop.Name, StorageType = targetType.Name },
                                baseVal?.ToString() ?? string.Empty,
                                null,
                                isReadOnly
                            );
                        }
                    }

                    var wrapper = CreateParameterWrapper(dummyParam, _model, baselineParam);

                    // Event-driven primitive syncing: listen to wrapper's PropertyChanged event
                    wrapper.PropertyChanged += (sender, e) =>
                    {
                        if (e.PropertyName == nameof(ParameterWrapperVM.Value))
                        {
                            try
                            {
                                object? parsedVal = null;
                                string strVal = wrapper.Value;

                                if (string.IsNullOrEmpty(strVal))
                                {
                                    if (propType.IsValueType && underlyingType == null)
                                    {
                                        parsedVal = Activator.CreateInstance(targetType);
                                    }
                                    else
                                    {
                                        parsedVal = null;
                                    }
                                }
                                else if (targetType == typeof(string))
                                {
                                    parsedVal = strVal;
                                }
                                else if (targetType.IsEnum)
                                {
                                    parsedVal = Enum.Parse(targetType, strVal, true);
                                }
                                else if (targetType == typeof(Guid))
                                {
                                    parsedVal = Guid.Parse(strVal);
                                }
                                else
                                {
                                    parsedVal = Convert.ChangeType(strVal, targetType);
                                }

                                prop.SetValue(_model, parsedVal);
                                OnPropertyChanged(nameof(IsDirty));
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"Failed to parse value for reflection property {prop.Name}: {ex.Message}");
                            }
                        }
                    };

                    list.Add(wrapper);
                }
                else
                {
                    // Complex object/collection wrapping
                    var val = prop.GetValue(_model);
                    if (val != null)
                    {
                        var wrapper = new ParameterWrapperVM(
                            prop.Name,
                            val,
                            _userPromptService,
                            _dialogService,
                            _editorCatalog,
                            _wrappedElementsProvider);
                        list.Add(wrapper);
                    }
                }
            }

            _harvestedProperties = list;
            return list;
        }
    }
}
