using System;
using Synthetic.Platform.UI;

namespace SyntheticTests.Fixtures
{
    /// <summary>
    /// Deterministic headless test fake for <see cref="ITextInputPromptService"/>.
    /// </summary>
    public sealed class FakeTextInputPromptService : ITextInputPromptService
    {
        public int CallCount { get; private set; }
        public string? LastTitle { get; private set; }
        public string? LastPromptMessage { get; private set; }
        public string? LastInitialValue { get; private set; }
        public Func<string, string?>? LastValidator { get; private set; }
        public string? ResponseToReturn { get; set; }
        public bool ReturnInitialValue { get; set; }
        public Func<string, string, string?, Func<string, string?>?, string?>? PromptHandler { get; set; }

        public string? PromptText(
            string title,
            string promptMessage,
            string? initialValue = null,
            Func<string, string?>? validator = null)
        {
            CallCount++;
            LastTitle = title;
            LastPromptMessage = promptMessage;
            LastInitialValue = initialValue;
            LastValidator = validator;

            if (PromptHandler != null)
            {
                return PromptHandler(title, promptMessage, initialValue, validator);
            }

            if (ReturnInitialValue)
            {
                return initialValue;
            }

            return ResponseToReturn;
        }
    }
}
