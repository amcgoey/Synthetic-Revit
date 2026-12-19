using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Represents a model representation of a Revit Parameter, separating portable identity (<see cref="ParameterId"/>)
    /// from the parameter's value and mutability state.
    /// </summary>
    public class ParameterModel : ObjectModel
    {
        private ParameterIdModel _parameterId = new ParameterIdModel();
        private bool _isTemplate;

        #region Public Properties

        /// <summary>
        /// Gets or sets the portable parameter identity (built-in enum name, shared GUID, name, storage type, and ID).
        /// </summary>
        public ParameterIdModel ParameterId
        {
            get => _parameterId;
            set
            {
                _parameterId = value ?? new ParameterIdModel();
                _parameterId.IsTemplate = _isTemplate;
            }
        }

        /// <summary>
        /// Gets or sets the parameter value as a string.
        /// </summary>
        public string? Value { get; set; }

        /// <summary>
        /// Gets or sets the parameter value as an ElementId model, if the parameter storage type is ElementId.
        /// </summary>
        public ElementIdModel? ValueElemId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this parameter is read-only.
        /// </summary>
        public bool IsReadOnly { get; set; }

        /// <summary>
        /// If true, ParameterModel is intended to be deserialized as a template for use as standards or transfer to another project.
        /// If false, ParameterModel is intended to modify an element inside the project and will include non-negative parameter IDs.
        /// </summary>
        [JsonIgnoreAttribute]
        public bool IsTemplate
        {
            get => _isTemplate;
            set
            {
                _isTemplate = value;
                if (_parameterId != null)
                {
                    _parameterId.IsTemplate = value;
                }
            }
        }

        #endregion

        #region Public Constructors

        /// <summary>
        /// Initializes a new instance of the ParameterModel class.
        /// </summary>
        public ParameterModel() { }

        /// <summary>
        /// Initializes a new instance of the ParameterModel class with specified identity and value state.
        /// </summary>
        /// <param name="parameterId">The portable parameter identity model.</param>
        /// <param name="value">The parameter value string.</param>
        /// <param name="valueElemId">The parameter value ElementId model.</param>
        /// <param name="isReadOnly">True if read-only.</param>
        [JsonConstructor]
        public ParameterModel(ParameterIdModel? parameterId, string? value, ElementIdModel? valueElemId, bool isReadOnly)
        {
            _isTemplate = parameterId?.IsTemplate ?? false;
            _parameterId = parameterId ?? new ParameterIdModel();
            _parameterId.IsTemplate = _isTemplate;
            this.Value = value;
            this.ValueElemId = valueElemId;
            this.IsReadOnly = isReadOnly;
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Serializes a ParameterModel to a JSON string.
        /// </summary>
        /// <param name="parameter">The ParameterModel to serialize.</param>
        /// <returns>A JSON string representation.</returns>
        public static string ToJSON(ParameterModel parameter)
        {
            return Newtonsoft.Json.JsonConvert.SerializeObject(parameter, Formatting.Indented);
        }

        #endregion
    }
}

