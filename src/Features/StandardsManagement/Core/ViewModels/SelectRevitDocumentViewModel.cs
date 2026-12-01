using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Synthetic.Features.StandardsManagement.Models;
using Synthetic.Platform.UI;

namespace Synthetic.Features.StandardsManagement.ViewModels
{
    /// <summary>
    /// ViewModel item representing an open Revit document in the document picker dialog.
    /// </summary>
    public class RevitDocumentItem : ViewModelBase
    {
        private bool _isSelected;

        /// <summary>
        /// Gets or sets the session-scoped document key.
        /// </summary>
        public string DocumentKey { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the document title.
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the document path, if saved.
        /// </summary>
        public string PathName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether the document is a family document.
        /// </summary>
        public bool IsFamilyDocument { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this document is selected for extraction.
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    /// <summary>
    /// ViewModel for selecting open Revit documents and standards filter categories for extraction.
    /// </summary>
    public class SelectRevitDocumentViewModel : ViewModelBase
    {
        private bool _scanFamilies;
        private bool _includeNestedFamilies;

        /// <summary>
        /// Gets the open Revit documents available for selection.
        /// </summary>
        public ObservableCollection<RevitDocumentItem> OpenDocuments { get; } = new ObservableCollection<RevitDocumentItem>();

        /// <summary>
        /// Gets the hierarchical checkable standards filter tree.
        /// </summary>
        public ObservableCollection<StandardGroupModel> FilterHierarchy { get; }

        /// <summary>
        /// Gets or sets a value indicating whether families should be scanned.
        /// </summary>
        public bool ScanFamilies
        {
            get => _scanFamilies;
            set
            {
                if (SetProperty(ref _scanFamilies, value) && !value)
                {
                    IncludeNestedFamilies = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether nested families should be included in family scanning.
        /// </summary>
        public bool IncludeNestedFamilies
        {
            get => _includeNestedFamilies;
            set => SetProperty(ref _includeNestedFamilies, value);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SelectRevitDocumentViewModel"/> class.
        /// </summary>
        public SelectRevitDocumentViewModel(IReadOnlyList<RevitDocumentDescriptor>? openDocuments = null)
        {
            FilterHierarchy = StandardsHierarchyUtility.GenerateTemplateHierarchy();

            foreach (var group in FilterHierarchy)
            {
                group.IsChecked = true;
            }

            if (openDocuments != null)
            {
                foreach (var doc in openDocuments)
                {
                    OpenDocuments.Add(new RevitDocumentItem
                    {
                        DocumentKey = doc.DocumentKey,
                        Title = doc.Title,
                        PathName = doc.PathName,
                        IsFamilyDocument = doc.IsFamilyDocument,
                        IsSelected = false
                    });
                }
            }
        }

        /// <summary>
        /// Gets the session-scoped document keys of all selected documents.
        /// </summary>
        public IReadOnlyList<string> SelectedDocumentKeys => OpenDocuments
            .Where(d => d.IsSelected)
            .Select(d => d.DocumentKey)
            .ToList();

        /// <summary>
        /// Gets the list of names of all checked classes in the filter hierarchy.
        /// </summary>
        public List<string> SelectedFamilyGroupings => FilterHierarchy
            .SelectMany(g => g.Children.OfType<StandardClassModel>())
            .Where(c => c.IsChecked == true)
            .Select(c => c.Name)
            .ToList();
    }
}
