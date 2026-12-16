using System;
using System.Text.RegularExpressions;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Pure secret-scrubbing utility that redacts Google Maps <c>key=...</c> query parameters
    /// and any active API key literals from error messages, WPF banners, <c>WebView2</c> logs,
    /// and <c>[DISPATCH_FAULT]</c> Revit Journal entries.
    /// </summary>
    public static class SecretRedactor
    {
        private const string RedactedToken = "REDACTED";

        private static readonly Regex QueryKeyPattern = new Regex(
            @"(?<prefix>[?&]|^)(?:key)=[^&#\s""']*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// Scrubs <c>key=...</c> query parameters and any non-empty <paramref name="secrets"/> literals from <paramref name="text"/>.
        /// </summary>
        public static string Redact(string? text, params string?[] secrets)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string result = QueryKeyPattern.Replace(
                text!,
                m => m.Groups["prefix"].Value + "key=" + RedactedToken);

            if (secrets != null)
            {
                foreach (string? secret in secrets)
                {
                    if (!string.IsNullOrWhiteSpace(secret))
                    {
                        string trimmed = secret!.Trim();
                        if (trimmed.Length > 0)
                        {
                            result = ReplaceOrdinal(result, trimmed, RedactedToken);
                        }
                    }
                }
            }

            return result;
        }

        private static string ReplaceOrdinal(string input, string oldValue, string newValue)
        {
            int index = input.IndexOf(oldValue, StringComparison.Ordinal);
            if (index < 0)
            {
                return input;
            }

            var sb = new System.Text.StringBuilder(input.Length);
            int previous = 0;
            while (index >= 0)
            {
                sb.Append(input, previous, index - previous);
                sb.Append(newValue);
                previous = index + oldValue.Length;
                index = input.IndexOf(oldValue, previous, StringComparison.Ordinal);
            }

            sb.Append(input, previous, input.Length - previous);
            return sb.ToString();
        }
    }
}
