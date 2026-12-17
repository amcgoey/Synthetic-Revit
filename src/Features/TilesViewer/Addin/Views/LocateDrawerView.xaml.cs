using System.Windows;

namespace Synthetic.Features.TilesViewer.Views
{
    /// <summary>
    /// Interaction logic for <c>LocateDrawerView.xaml</c>.
    /// </summary>
    public partial class LocateDrawerView : System.Windows.Controls.UserControl
    {
        public LocateDrawerView()
        {
            InitializeComponent();
        }

        private void OnOverflowButtonClick(object sender, RoutedEventArgs e)
        {
            if (OverflowMenuButton.ContextMenu != null)
            {
                OverflowMenuButton.ContextMenu.PlacementTarget = OverflowMenuButton;
                OverflowMenuButton.ContextMenu.IsOpen = true;
            }
        }
    }
}
