using System;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Represents the user's choice when closing a dialog with unsaved changes.
    /// </summary>
    public enum UnsavedChangesChoice
    {
        Save = 0,
        Discard = 1,
        Cancel = 2
    }

    /// <summary>
    /// Defines a service for showing message prompts and asking for confirmation,
    /// decoupling ViewModels from native UI dialog dependencies (like MessageBox.Show).
    /// </summary>
    public interface IUserPromptService
    {
        /// <summary>
        /// Displays an informational message to the user.
        /// </summary>
        /// <param name="message">The message text.</param>
        /// <param name="title">The window title.</param>
        void ShowMessage(string message, string title);

        /// <summary>
        /// Prompts the user with a Yes/No question and returns true if they choose Yes.
        /// </summary>
        /// <param name="message">The question text.</param>
        /// <param name="title">The window title.</param>
        /// <returns>True if the user confirmed/clicked Yes, otherwise false.</returns>
        bool ConfirmAction(string message, string title);

        /// <summary>
        /// Prompts the user to save, discard, or cancel when unsaved changes exist.
        /// </summary>
        /// <param name="message">The prompt text.</param>
        /// <param name="title">The window title.</param>
        /// <returns>The user's <see cref="UnsavedChangesChoice"/>.</returns>
        UnsavedChangesChoice PromptSaveDiscardCancel(string message, string title);
    }
}
