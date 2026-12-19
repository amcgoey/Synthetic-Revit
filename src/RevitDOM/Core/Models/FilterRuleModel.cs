using System.Collections.Generic;
using Newtonsoft.Json;

namespace Synthetic.RevitDOM.Models
{
    /// <summary>
    /// Represents a lightweight data structure to represent a single node in a filter's logical tree.
    /// Supports recursive logical nesting and parameter evaluation.
    /// </summary>
    public class FilterRuleModel : ObjectModel
    {
        /// <summary>
        /// Gets or sets the rule type (e.g., "LogicalAnd", "LogicalOr", "ParameterFilter", "HasValue", "HasNoValue").
        /// </summary>
        public string RuleType { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the parameter being evaluated (if applicable).
        /// </summary>
        public ParameterIdModel? ParameterId { get; set; }

        /// <summary>
        /// Gets or sets the evaluator type encoded with rule type (e.g. "FilterStringRule:FilterStringEquals").
        /// </summary>
        public string? Evaluator { get; set; }

        /// <summary>
        /// Gets or sets the threshold value to check against (for string and numeric rules).
        /// </summary>
        public string? RuleValue { get; set; }

        /// <summary>
        /// Gets or sets the cross-document element target for <c>FilterElementIdRule</c> rules.
        /// Omitted from JSON when null.
        /// </summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ElementIdModel? RuleElementId { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the evaluated rule condition is inverted.
        /// Normalized via XOR across <c>FilterInverseRule</c> and <c>ElementParameterFilter.Inverted</c>.
        /// </summary>
        public bool IsInverted { get; set; }

        /// <summary>
        /// Omits <see cref="IsInverted"/> from JSON when <c>false</c>.
        /// </summary>
        public bool ShouldSerializeIsInverted() => IsInverted;

        /// <summary>
        /// Gets or sets a recursive list of inner rules (for logical filters).
        /// </summary>
        public List<FilterRuleModel> InnerRules { get; set; } = new List<FilterRuleModel>();
    }
}
