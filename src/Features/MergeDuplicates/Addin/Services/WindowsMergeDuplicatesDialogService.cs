using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Synthetic.Features.MergeDuplicates.Models;
using Synthetic.Features.MergeDuplicates.ViewModels;
using Synthetic.Features.MergeDuplicates.Views;
using Synthetic.Platform.UI;
using Synthetic.RevitDOM.Models;

namespace Synthetic.Features.MergeDuplicates.Services
{
    /// <summary>
    /// WPF implementation of <see cref="IMergeDuplicatesDialogService"/> injecting <c>MainWindowHandle</c>,
    /// deduplicating tracked modeless <see cref="MergeDetailedReviewWindow"/> instances per cluster,
    /// and closing tracked child windows when the parent window closes.
    /// </summary>
    public sealed class WindowsMergeDuplicatesDialogService : IMergeDuplicatesDialogService
    {
        private readonly IntPtr _mainWindowHandle;
        private readonly Dictionary<string, MergeDetailedReviewWindow> _openReviewWindows =
            new Dictionary<string, MergeDetailedReviewWindow>(StringComparer.Ordinal);
        private bool _childWindowsEnabled = true;

        /// <summary>
        /// Initializes a new instance of the <see cref="WindowsMergeDuplicatesDialogService"/> class.
        /// </summary>
        /// <param name="mainWindowHandle">Owner Revit main window handle.</param>
        public WindowsMergeDuplicatesDialogService(IntPtr mainWindowHandle)
        {
            _mainWindowHandle = mainWindowHandle;
        }

        /// <inheritdoc />
        public IReadOnlyList<string>? SelectStragglers(
            string clusterName,
            string categoryName,
            IReadOnlyList<StragglerOption> options)
        {
            var listVM = new ListByCheckboxViewModel
            {
                Title = "Add Stragglers",
                Instruction = $"Select elements of category '{categoryName}' to force into cluster '{clusterName}':",
                IsSorted = true
            };
            listVM.SetItems(options.Select(o => (o.DisplayName, o.Key)));

            var listWindow = new ListByCheckboxView(_mainWindowHandle)
            {
                DataContext = listVM
            };

            return listWindow.ShowDialog() == true ? listVM.CheckedKeys : null;
        }

        /// <inheritdoc />
        public string? SelectItemToMove(
            string sourceClusterName,
            IReadOnlyList<(string DisplayName, string Key)> items)
        {
            var itemSelectVM = new DropdownSelectionViewModel
            {
                Title = "Move Item - Select Item",
                Instruction = $"Select an item to move from '{sourceClusterName}':",
                ItemLabel = "Item to Move:",
                IsSorted = true
            };
            itemSelectVM.SetKeyedItems(items);

            var itemSelectView = new DropdownSelectionView(_mainWindowHandle)
            {
                DataContext = itemSelectVM
            };

            return itemSelectView.ShowDialog() == true ? itemSelectVM.SelectedKey : null;
        }

        /// <inheritdoc />
        public string? SelectTargetCluster(
            string itemName,
            IReadOnlyList<(string DisplayName, string Key)> targetClusters)
        {
            var clusterSelectVM = new DropdownSelectionViewModel
            {
                Title = "Move Item - Select Target Cluster",
                Instruction = $"Select target cluster for item '{itemName}':",
                ItemLabel = "Target Cluster:",
                IsSorted = true
            };
            clusterSelectVM.SetKeyedItems(targetClusters);

            var clusterSelectView = new DropdownSelectionView(_mainWindowHandle)
            {
                DataContext = clusterSelectVM
            };

            return clusterSelectView.ShowDialog() == true ? clusterSelectVM.SelectedKey : null;
        }

        /// <inheritdoc />
        public void ShowDetailedReview(
            DuplicateClusterModel cluster,
            Action<DuplicateClusterModel> onCommit,
            Action<DuplicateClusterModel> onMoveItem)
        {
            if (cluster == null) throw new ArgumentNullException(nameof(cluster));

            string key = MergePlanRequest.GetClusterKey(cluster);
            if (_openReviewWindows.TryGetValue(key, out MergeDetailedReviewWindow? existing) && existing.IsLoaded)
            {
                if (existing.WindowState == WindowState.Minimized)
                {
                    existing.WindowState = WindowState.Normal;
                }

                existing.Activate();
                existing.Focus();
                return;
            }

            var vm = new MergeDetailedReviewViewModel(cluster, onCommit, onMoveItem);
            var view = new MergeDetailedReviewWindow(_mainWindowHandle)
            {
                DataContext = vm,
                IsEnabled = _childWindowsEnabled
            };

            _openReviewWindows[key] = view;
            view.Closed += (s, e) =>
            {
                _openReviewWindows.Remove(key);
                vm.Dispose();
                view.DataContext = null;
            };

            view.Show();
        }

        /// <inheritdoc />
        public void SetChildWindowsEnabled(bool isEnabled)
        {
            _childWindowsEnabled = isEnabled;
            foreach (MergeDetailedReviewWindow window in _openReviewWindows.Values.ToList())
            {
                if (window.IsLoaded)
                {
                    window.IsEnabled = isEnabled;
                }
            }
        }

        /// <inheritdoc />
        public void CloseAllChildWindows()
        {
            foreach (MergeDetailedReviewWindow window in _openReviewWindows.Values.ToList())
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }

            _openReviewWindows.Clear();
        }
    }
}
