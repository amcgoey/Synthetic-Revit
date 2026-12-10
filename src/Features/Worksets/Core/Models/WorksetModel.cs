namespace Synthetic.Features.Worksets.Models
{
    /// <summary>
    /// Represents a pure domain model of a Revit Workset, mapping its name, visibility, alias, and description.
    /// </summary>
    public class WorksetModel
    {
        /// <summary>
        /// Gets or sets the name of the workset.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether the workset is visible.
        /// </summary>
        public bool Visibility { get; set; }

        /// <summary>
        /// Gets or sets the alias name of the workset.
        /// </summary>
        public string? Alias { get; set; }

        /// <summary>
        /// Gets or sets the description of the workset.
        /// </summary>
        public string? Description { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="WorksetModel"/> class.
        /// </summary>
        /// <param name="name">The name of the workset.</param>
        /// <param name="visibility">Visibility state, default is true.</param>
        /// <param name="alias">The alias name.</param>
        /// <param name="description">The description.</param>
        public WorksetModel(string name, bool visibility = true, string? alias = null, string? description = null)
        {
            Name = name;
            Visibility = visibility;
            Alias = alias;
            Description = description;
        }
    }
}
