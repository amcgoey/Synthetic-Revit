using System.Collections.Generic;

namespace Synthetic.Platform.UI
{
    /// <summary>
    /// Narrow port for prompting the user to select one option from a list,
    /// decoupling <c>Core/</c> ViewModels from modal WPF selection windows.
    /// </summary>
    public interface ISingleItemSelectionService
    {
        /// <summary>
        /// Prompts the user to pick a single option from <paramref name="options"/>.
        /// </summary>
        /// <returns>The selected <see cref="UserPickerOption"/>, or <c>null</c> if cancelled.</returns>
        UserPickerOption? PickOption(string title, string prompt, IReadOnlyList<UserPickerOption> options);
    }
}
