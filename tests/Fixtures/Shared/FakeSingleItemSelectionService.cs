using System;
using System.Collections.Generic;
using System.Linq;
using Synthetic.Platform.UI;

namespace SyntheticTests.Fixtures
{
    /// <summary>
    /// Headless test fake for <see cref="ISingleItemSelectionService"/>.
    /// </summary>
    public sealed class FakeSingleItemSelectionService : ISingleItemSelectionService
    {
        public int CallCount { get; private set; }
        public string? LastTitle { get; private set; }
        public string? LastPrompt { get; private set; }
        public IReadOnlyList<UserPickerOption> LastOptions { get; private set; } = Array.Empty<UserPickerOption>();
        public string? OptionIdToReturn { get; set; }
        public int? OptionIndexToReturn { get; set; }

        public UserPickerOption? PickOption(string title, string prompt, IReadOnlyList<UserPickerOption> options)
        {
            CallCount++;
            LastTitle = title;
            LastPrompt = prompt;
            LastOptions = options?.ToArray() ?? Array.Empty<UserPickerOption>();

            if (LastOptions.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(OptionIdToReturn))
            {
                return LastOptions.FirstOrDefault(o => string.Equals(o.Id, OptionIdToReturn, StringComparison.Ordinal));
            }

            if (OptionIndexToReturn.HasValue &&
                OptionIndexToReturn.Value >= 0 &&
                OptionIndexToReturn.Value < LastOptions.Count)
            {
                return LastOptions[OptionIndexToReturn.Value];
            }

            return null;
        }
    }
}
