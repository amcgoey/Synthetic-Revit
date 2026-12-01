using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Synthetic.Platform.Settings;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Platform.UI;
using Synthetic.Platform.Revit;

using System;
using System.Collections.Generic;
using System.Linq;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace Synthetic.Features.ViewManagement.Commands
{
    /// <summary>
    /// Revit Command to configure the View Autonumber command.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ViewAutoNumberConfig : IExternalCommand
    {
        private const string DialogTitle = "Autonumber View Configuration";

        /// <summary>
        /// Execute a Revit Command
        /// </summary>
        /// <param name="commandData">commandData</param>
        /// <param name="message">message</param>
        /// <param name="elements">Currently selected elements</param>
        /// <returns>A Autodesk.Revit.UI.Result</returns>
        public Result Execute(
          ExternalCommandData commandData,
          ref string message,
          ElementSet elements)
        {
            UIApplication uiapp = commandData.Application;
            UIDocument? uidoc = uiapp.ActiveUIDocument;
            Document? doc = uidoc?.Document;
            if (doc == null)
            {
                return Result.Cancelled;
            }

            return ExecuteConfiguration(
                doc,
                choices => SelectFamily(choices, uiapp.MainWindowHandle),
                (paramNames, isXGrid) => SelectGrid(paramNames, isXGrid, uiapp.MainWindowHandle),
                (title, content) => TaskDialog.Show(title, content));
        }

        /// <summary>
        /// Executes the 3-step View Auto-Number configuration workflow using injectable UI callbacks.
        /// </summary>
        internal static Result ExecuteConfiguration(
            Document doc,
            Func<IReadOnlyList<(string DisplayName, string Key)>, (bool Confirmed, string? SelectedKey)> selectFamily,
            Func<IReadOnlyList<string>, bool, (bool Confirmed, string? Selection)> selectGrid,
            Action<string, string>? showMessage = null)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (selectFamily == null)
            {
                throw new ArgumentNullException(nameof(selectFamily));
            }

            if (selectGrid == null)
            {
                throw new ArgumentNullException(nameof(selectGrid));
            }

            IReadOnlyList<(string DisplayName, string Key)> symbolChoices = BuildAnnotationSymbolChoices(doc);
            if (symbolChoices.Count == 0)
            {
                showMessage?.Invoke(
                    DialogTitle,
                    "No Generic Annotation families are loaded in this document. Load a Generic Annotation origin marker family before configuring View Auto-Number.");
                return Result.Cancelled;
            }

            (bool familyConfirmed, string? selectedKey) = selectFamily(symbolChoices);
            if (!familyConfirmed || string.IsNullOrEmpty(selectedKey))
            {
                return Result.Cancelled;
            }

            FamilySymbol? familySymbol = doc.GetElement(selectedKey) as FamilySymbol;
            if (familySymbol == null || familySymbol.Family == null)
            {
                showMessage?.Invoke(
                    DialogTitle,
                    "The selected Generic Annotation family type could not be resolved in this document.");
                return Result.Cancelled;
            }

            IReadOnlyList<string> gridParameterNames = GetGridSpacingParameterNames(familySymbol);
            if (gridParameterNames.Count == 0)
            {
                showMessage?.Invoke(
                    DialogTitle,
                    $"The selected family type '{familySymbol.Family.Name} | {familySymbol.Name}' does not have any numeric (Double) parameters available for grid spacing.");
                return Result.Cancelled;
            }

            (bool xConfirmed, string? xGridName) = selectGrid(gridParameterNames, true);
            if (!xConfirmed || string.IsNullOrEmpty(xGridName))
            {
                return Result.Cancelled;
            }

            (bool yConfirmed, string? yGridName) = selectGrid(gridParameterNames, false);
            if (!yConfirmed || string.IsNullOrEmpty(yGridName))
            {
                return Result.Cancelled;
            }

            ViewAutoNumSettings settings = SettingsManager.Get<ViewAutoNumSettings>(doc) ?? new ViewAutoNumSettings();
            settings.ViewAutoNumFamily = familySymbol.Family.Name;
            settings.ViewAutoNumFamilyType = familySymbol.Name;
            settings.ViewAutoNumXGridName = xGridName!;
            settings.ViewAutoNumYGridName = yGridName!;

            SettingsManager.Save(doc, settings);
            return Result.Succeeded;
        }

        /// <summary>
        /// Builds Generic Annotation symbol choices as (DisplayName, UniqueId) pairs for keyed dropdown selection.
        /// </summary>
        internal static IReadOnlyList<(string DisplayName, string Key)> BuildAnnotationSymbolChoices(Document doc)
        {
            if (doc == null)
            {
                return Array.Empty<(string DisplayName, string Key)>();
            }

            IList<Element> familyList = FamilySymbolUtil.GetFamiliesOfCategory(doc, BuiltInCategory.OST_GenericAnnotation);
            if (familyList == null || familyList.Count == 0)
            {
                return Array.Empty<(string DisplayName, string Key)>();
            }

            return familyList
                .OfType<FamilySymbol>()
                .Where(fs => fs.Family != null && !string.IsNullOrEmpty(fs.UniqueId))
                .Select(fs => (DisplayName: $"{fs.Family.Name} | {fs.Name}", Key: fs.UniqueId))
                .OrderBy(choice => choice.DisplayName, StringComparer.Ordinal)
                .ThenBy(choice => choice.Key, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Returns distinct, sorted parameter names on <paramref name="familySymbol"/> with <see cref="StorageType.Double"/>.
        /// </summary>
        internal static IReadOnlyList<string> GetGridSpacingParameterNames(FamilySymbol? familySymbol)
        {
            if (familySymbol == null)
            {
                return Array.Empty<string>();
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Parameter parameter in familySymbol.Parameters)
            {
                if (parameter == null || parameter.StorageType != StorageType.Double)
                {
                    continue;
                }

                string? name = parameter.Definition?.Name;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name!);
                }
            }

            return names.OrderBy(name => name, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Opens dialog to select the family to use for the origin and parameters for the view renumbering
        /// </summary>
        internal (bool result, string? selection) SelectFamily(
            IReadOnlyList<(string DisplayName, string Key)> keyedChoices,
            IntPtr mainWindowHandle)
        {
            DropdownSelectionViewModel viewModel = new DropdownSelectionViewModel();
            viewModel.Title = DialogTitle;
            viewModel.Instruction = "Select a Generic Annotation Family";
            viewModel.ItemLabel = "Family & Type";
            viewModel.SetKeyedItems(keyedChoices);

            DropdownSelectionView dialog = new DropdownSelectionView(mainWindowHandle) { DataContext = viewModel };
            bool? dResult = dialog.ShowDialog();
            string? selection = viewModel.SelectedKey;

            return (dResult == true, selection);
        }

        /// <summary>
        /// Opens dialog box to select the Grid Parameters with options for X Grid or Y Grid
        /// </summary>
        internal (bool result, string? selection) SelectGrid(
            IReadOnlyList<string> itemList,
            bool IsXGrid,
            IntPtr mainWindowHandle)
        {
            DropdownSelectionViewModel viewModel = new DropdownSelectionViewModel();
            viewModel.Title = DialogTitle;
            viewModel.Instruction = "Select a parameter that determines the " + ((IsXGrid) ? "X" : "Y") + " Grid Spacing";
            viewModel.ItemLabel = "Parameter";
            viewModel.Items = itemList;
            viewModel.IsSorted = true;

            DropdownSelectionView dialog = new DropdownSelectionView(mainWindowHandle) { DataContext = viewModel };
            bool? dResult = dialog.ShowDialog();
            string? selection = viewModel.SelectedItem;

            return (dResult == true, selection);
        }
    }
}
