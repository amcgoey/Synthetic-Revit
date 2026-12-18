using System;
using System.Windows;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Production implementation of IUserPromptService using WPF's MessageBox.
    /// </summary>
    public class WindowsUserPromptService : IUserPromptService
    {
        /// <summary>
        /// Displays an informational message box.
        /// </summary>
        public void ShowMessage(string message, string title)
        {
            System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }

        /// <summary>
        /// Displays a confirmation message box with Yes/No options.
        /// </summary>
        public bool ConfirmAction(string message, string title)
        {
            var result = System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
            return result == System.Windows.MessageBoxResult.Yes;
        }

        /// <summary>
        /// Displays a Yes/No/Cancel prompt for unsaved changes (Yes = Save, No = Discard, Cancel = Cancel).
        /// </summary>
        public UnsavedChangesChoice PromptSaveDiscardCancel(string message, string title)
        {
            var result = System.Windows.MessageBox.Show(
                message,
                title,
                System.Windows.MessageBoxButton.YesNoCancel,
                System.Windows.MessageBoxImage.Warning);

            return result switch
            {
                System.Windows.MessageBoxResult.Yes => UnsavedChangesChoice.Save,
                System.Windows.MessageBoxResult.No => UnsavedChangesChoice.Discard,
                _ => UnsavedChangesChoice.Cancel
            };
        }
    }
}
