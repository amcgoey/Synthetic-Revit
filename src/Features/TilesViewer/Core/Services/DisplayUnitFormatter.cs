using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Features.TilesViewer.Services
{
    /// <summary>
    /// Formats and parses length values in meters across Architectural ft-in, Decimal ft, and Metric units.
    /// </summary>
    public static class DisplayUnitFormatter
    {
        private const int ArchitecturalFractionDenominator = 16;

        private static readonly Regex FeetInchesRegex = new Regex(
            @"^\s*(?<sign>[+-])?\s*(?<feet>\d+)\s*'(?:\s*(?:-\s*|\s+)?(?<inches>(?:\d+(?:\.\d+)?(?:\s+\d+\s*/\s*\d+)?|\d+\s*/\s*\d+))\s*(?:""|in)?)?\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex InchesOnlyRegex = new Regex(
            @"^\s*(?<sign>[+-])?\s*(?<inches>\d+(?:\.\d+)?(?:\s+\d+\s*/\s*\d+)?|\d+\s*/\s*\d+)\s*(?:""|in)\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        public static string GetDisplayName(ViewerDisplayUnit unit) => unit switch
        {
            ViewerDisplayUnit.ArchitecturalFeetInches => "Architectural (ft-in)",
            ViewerDisplayUnit.DecimalFeet => "Decimal (ft)",
            ViewerDisplayUnit.Metric => "Metric (m)",
            _ => "Architectural (ft-in)"
        };

        public static string FormatFromMeters(double meters, ViewerDisplayUnit unit)
        {
            if (double.IsNaN(meters) || double.IsInfinity(meters))
            {
                meters = 0.0;
            }

            return unit switch
            {
                ViewerDisplayUnit.ArchitecturalFeetInches => FormatArchitecturalFeetInches(meters),
                ViewerDisplayUnit.DecimalFeet => FormatDecimalFeet(meters),
                ViewerDisplayUnit.Metric => FormatMetric(meters),
                _ => FormatArchitecturalFeetInches(meters)
            };
        }

        public static bool TryParseToMeters(string? input, ViewerDisplayUnit unit, out double meters)
        {
            meters = 0.0;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string trimmed = input!.Trim();
            return unit switch
            {
                ViewerDisplayUnit.ArchitecturalFeetInches => TryParseArchitecturalFeetInches(trimmed, out meters),
                ViewerDisplayUnit.DecimalFeet => TryParseDecimalFeet(trimmed, out meters),
                ViewerDisplayUnit.Metric => TryParseMetric(trimmed, out meters),
                _ => TryParseArchitecturalFeetInches(trimmed, out meters)
            };
        }

        private static string FormatArchitecturalFeetInches(double meters)
        {
            double totalFeet = meters / GeolocationFrame.InternationalFootMeters;
            bool isNegative = totalFeet < 0.0;
            double absTotalInches = Math.Abs(totalFeet) * 12.0;

            long roundedSixteenths = (long)Math.Round(absTotalInches * ArchitecturalFractionDenominator, MidpointRounding.AwayFromZero);
            if (roundedSixteenths == 0)
            {
                return "0'-0\"";
            }

            long totalWholeInches = roundedSixteenths / ArchitecturalFractionDenominator;
            int numerator = (int)(roundedSixteenths % ArchitecturalFractionDenominator);

            long feet = totalWholeInches / 12;
            int inches = (int)(totalWholeInches % 12);

            string sign = isNegative ? "-" : string.Empty;
            if (numerator == 0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}{1}'-{2}\"", sign, feet, inches);
            }

            int divisor = Gcd(numerator, ArchitecturalFractionDenominator);
            int reducedNum = numerator / divisor;
            int reducedDen = ArchitecturalFractionDenominator / divisor;

            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1}'-{2} {3}/{4}\"",
                sign,
                feet,
                inches,
                reducedNum,
                reducedDen);
        }

        private static string FormatDecimalFeet(double meters)
        {
            double feet = meters / GeolocationFrame.InternationalFootMeters;
            if (Math.Abs(feet) < 0.005)
            {
                feet = 0.0;
            }

            return string.Format(CultureInfo.InvariantCulture, "{0:0.00} ft", feet);
        }

        private static string FormatMetric(double meters)
        {
            if (Math.Abs(meters) < 0.005)
            {
                meters = 0.0;
            }

            return string.Format(CultureInfo.InvariantCulture, "{0:0.00} m", meters);
        }

        private static bool TryParseArchitecturalFeetInches(string text, out double meters)
        {
            meters = 0.0;

            // Bare number or "<number> ft" -> feet
            if (TryParseNumberWithOptionalSuffix(text, new[] { "ft", "feet", "'" }, out double plainFeet))
            {
                // Avoid hijacking "12'-6" or "12' 6" or "12'-6"" via the "'" suffix check when inches follow
                if (!text.Contains("\"") && !text.Contains("-"))
                {
                    meters = plainFeet * GeolocationFrame.InternationalFootMeters;
                    return true;
                }

                // Pure negative bare number like "-3.25" or "-3.25 ft"
                if (TryParseFiniteDouble(StripSuffix(text, new[] { "ft", "feet" }), out double signedPlainFeet))
                {
                    meters = signedPlainFeet * GeolocationFrame.InternationalFootMeters;
                    return true;
                }
            }

            Match feetInchesMatch = FeetInchesRegex.Match(text);
            if (feetInchesMatch.Success)
            {
                string signText = feetInchesMatch.Groups["sign"].Value;
                bool isNegative = string.Equals(signText, "-", StringComparison.Ordinal);

                if (!double.TryParse(feetInchesMatch.Groups["feet"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out double feet))
                {
                    return false;
                }

                double inches = 0.0;
                string inchesGroup = feetInchesMatch.Groups["inches"].Value;
                if (!string.IsNullOrWhiteSpace(inchesGroup))
                {
                    if (!TryParseInchesExpression(inchesGroup, out inches) || inches >= 12.0)
                    {
                        return false;
                    }
                }

                double totalFeet = feet + (inches / 12.0);
                if (isNegative)
                {
                    totalFeet = -totalFeet;
                }

                meters = totalFeet * GeolocationFrame.InternationalFootMeters;
                return true;
            }

            Match inchesOnlyMatch = InchesOnlyRegex.Match(text);
            if (inchesOnlyMatch.Success)
            {
                string signText = inchesOnlyMatch.Groups["sign"].Value;
                bool isNegative = string.Equals(signText, "-", StringComparison.Ordinal);

                if (!TryParseInchesExpression(inchesOnlyMatch.Groups["inches"].Value, out double inches))
                {
                    return false;
                }

                double totalFeet = inches / 12.0;
                if (isNegative)
                {
                    totalFeet = -totalFeet;
                }

                meters = totalFeet * GeolocationFrame.InternationalFootMeters;
                return true;
            }

            return false;
        }

        private static bool TryParseDecimalFeet(string text, out double meters)
        {
            meters = 0.0;
            if (!TryParseNumberWithOptionalSuffix(text, new[] { "ft", "feet", "'" }, out double feet))
            {
                return false;
            }

            meters = feet * GeolocationFrame.InternationalFootMeters;
            return true;
        }

        private static bool TryParseMetric(string text, out double meters)
        {
            meters = 0.0;
            return TryParseNumberWithOptionalSuffix(text, new[] { "meters", "meter", "m" }, out meters);
        }

        private static bool TryParseInchesExpression(string expr, out double inches)
        {
            inches = 0.0;
            string trimmed = expr.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return false;
            }

            int slashIdx = trimmed.IndexOf('/');
            if (slashIdx < 0)
            {
                return TryParseFiniteDouble(trimmed, out inches) && inches >= 0.0;
            }

            // Either "<whole> <num>/<den>" or "<num>/<den>"
            string[] spaceParts = trimmed.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            double whole = 0.0;
            string fractionPart;
            if (spaceParts.Length == 1)
            {
                fractionPart = spaceParts[0];
            }
            else if (spaceParts.Length == 2)
            {
                if (!TryParseFiniteDouble(spaceParts[0], out whole) || whole < 0.0)
                {
                    return false;
                }
                fractionPart = spaceParts[1];
            }
            else
            {
                return false;
            }

            string[] fracParts = fractionPart.Split('/');
            if (fracParts.Length != 2)
            {
                return false;
            }

            if (!TryParseFiniteDouble(fracParts[0].Trim(), out double num) ||
                !TryParseFiniteDouble(fracParts[1].Trim(), out double den) ||
                num < 0.0 ||
                den <= 0.0)
            {
                return false;
            }

            inches = whole + (num / den);
            return !double.IsNaN(inches) && !double.IsInfinity(inches);
        }

        private static bool TryParseNumberWithOptionalSuffix(string text, string[] suffixes, out double value)
        {
            value = 0.0;
            string candidate = StripSuffix(text, suffixes);
            return TryParseFiniteDouble(candidate, out value);
        }

        private static string StripSuffix(string text, string[] suffixes)
        {
            string candidate = text.Trim();
            foreach (string suffix in suffixes)
            {
                if (candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = candidate.Substring(0, candidate.Length - suffix.Length).Trim();
                    break;
                }
            }

            return candidate;
        }

        private static bool TryParseFiniteDouble(string text, out double value)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                !double.IsNaN(value) &&
                !double.IsInfinity(value))
            {
                return true;
            }

            value = 0.0;
            return false;
        }

        private static int Gcd(int a, int b)
        {
            while (b != 0)
            {
                int t = b;
                b = a % b;
                a = t;
            }

            return a == 0 ? 1 : a;
        }
    }
}
