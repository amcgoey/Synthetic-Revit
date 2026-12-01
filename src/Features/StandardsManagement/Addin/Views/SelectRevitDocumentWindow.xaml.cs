using System;
using System.Windows;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Platform.UI;

namespace Synthetic.Features.StandardsManagement.Views
{
    public partial class SelectRevitDocumentWindow : Window
    {
        public SelectRevitDocumentWindow(SelectRevitDocumentViewModel viewModel, IntPtr ownerHandle = default)
        {
            InitializeComponent();
            if (ownerHandle != IntPtr.Zero)
            {
                RevitWindowHelper.SetOwner(this, ownerHandle);
            }
            DataContext = viewModel;
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
