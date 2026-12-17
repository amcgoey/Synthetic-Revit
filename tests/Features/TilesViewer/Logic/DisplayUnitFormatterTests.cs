using System;
using NUnit.Framework;
using Synthetic.Features.TilesViewer.Models;
using Synthetic.Features.TilesViewer.Services;

namespace SyntheticTests.Features.TilesViewer
{
    [TestFixture]
    [UnitTest]
    public class DisplayUnitFormatterTests
    {
        private const double FootMeters = 0.3048;

        [Test]
        public void FormatFromMeters_ArchitecturalFeetInches_FormatsPositiveZeroAndNegativeValues()
        {
            // 12 ft 6.5 in = 12.5416666667 ft = 3.8227 m
            double twelveSixAndHalfMeters = (12.0 + 6.5 / 12.0) * FootMeters;
            Assert.AreEqual("12'-6 1/2\"", DisplayUnitFormatter.FormatFromMeters(twelveSixAndHalfMeters, ViewerDisplayUnit.ArchitecturalFeetInches));

            // 0 m -> 0'-0"
            Assert.AreEqual("0'-0\"", DisplayUnitFormatter.FormatFromMeters(0.0, ViewerDisplayUnit.ArchitecturalFeetInches));

            // -4 in = -1/3 ft
            double minusFourInchesMeters = -(4.0 / 12.0) * FootMeters;
            Assert.AreEqual("-0'-4\"", DisplayUnitFormatter.FormatFromMeters(minusFourInchesMeters, ViewerDisplayUnit.ArchitecturalFeetInches));

            // Carry-over when inches round up to 12 in (e.g. 1 ft 11.99 in -> 2'-0")
            double almostTwoFeetMeters = (1.0 + 11.99 / 12.0) * FootMeters;
            Assert.AreEqual("2'-0\"", DisplayUnitFormatter.FormatFromMeters(almostTwoFeetMeters, ViewerDisplayUnit.ArchitecturalFeetInches));

            // Negative near zero should not format as "-0'-0\""
            Assert.AreEqual("0'-0\"", DisplayUnitFormatter.FormatFromMeters(-0.0001, ViewerDisplayUnit.ArchitecturalFeetInches));
        }

        [TestCase("12'-6 1/2\"", 12.541666666666666 * FootMeters)]
        [TestCase("-0'-4\"", -(4.0 / 12.0) * FootMeters)]
        [TestCase("-12'-6 1/2\"", -(12.0 + 6.5 / 12.0) * FootMeters)]
        [TestCase("12'-6\"", 12.5 * FootMeters)]
        [TestCase("12' 6\"", 12.5 * FootMeters)]
        [TestCase("12'-6", 12.5 * FootMeters)]
        [TestCase("12'", 12.0 * FootMeters)]
        [TestCase("6\"", 0.5 * FootMeters)]
        [TestCase("-4\"", -(4.0 / 12.0) * FootMeters)]
        [TestCase("6 1/2\"", (6.5 / 12.0) * FootMeters)]
        [TestCase("12.5", 12.5 * FootMeters)]
        [TestCase("-3.25", -3.25 * FootMeters)]
        [TestCase("12.5 ft", 12.5 * FootMeters)]
        public void TryParseToMeters_ArchitecturalFeetInches_ParsesSupportedFormats(string input, double expectedMeters)
        {
            bool ok = DisplayUnitFormatter.TryParseToMeters(input, ViewerDisplayUnit.ArchitecturalFeetInches, out double actualMeters);

            Assert.IsTrue(ok, $"Expected '{input}' to parse in ArchitecturalFeetInches mode.");
            Assert.AreEqual(expectedMeters, actualMeters, 1e-6);
        }

        [Test]
        public void FormatAndParse_DecimalFeet_RoundTripsAndTreatsBareNumbersAsFeet()
        {
            Assert.AreEqual("0.00 ft", DisplayUnitFormatter.FormatFromMeters(0.0, ViewerDisplayUnit.DecimalFeet));
            Assert.AreEqual("12.50 ft", DisplayUnitFormatter.FormatFromMeters(12.5 * FootMeters, ViewerDisplayUnit.DecimalFeet));
            Assert.AreEqual("-3.25 ft", DisplayUnitFormatter.FormatFromMeters(-3.25 * FootMeters, ViewerDisplayUnit.DecimalFeet));

            Assert.IsTrue(DisplayUnitFormatter.TryParseToMeters("12.50 ft", ViewerDisplayUnit.DecimalFeet, out double parsedWithUnit));
            Assert.AreEqual(12.5 * FootMeters, parsedWithUnit, 1e-6);

            Assert.IsTrue(DisplayUnitFormatter.TryParseToMeters("12.5", ViewerDisplayUnit.DecimalFeet, out double parsedBare));
            Assert.AreEqual(12.5 * FootMeters, parsedBare, 1e-6);

            Assert.IsTrue(DisplayUnitFormatter.TryParseToMeters("-3.25", ViewerDisplayUnit.DecimalFeet, out double parsedNegative));
            Assert.AreEqual(-3.25 * FootMeters, parsedNegative, 1e-6);
        }

        [Test]
        public void FormatAndParse_Metric_RoundTripsAndTreatsBareNumbersAsMeters()
        {
            Assert.AreEqual("0.00 m", DisplayUnitFormatter.FormatFromMeters(0.0, ViewerDisplayUnit.Metric));
            Assert.AreEqual("15.25 m", DisplayUnitFormatter.FormatFromMeters(15.25, ViewerDisplayUnit.Metric));
            Assert.AreEqual("-1.50 m", DisplayUnitFormatter.FormatFromMeters(-1.5, ViewerDisplayUnit.Metric));

            Assert.IsTrue(DisplayUnitFormatter.TryParseToMeters("15.25 m", ViewerDisplayUnit.Metric, out double parsedWithUnit));
            Assert.AreEqual(15.25, parsedWithUnit, 1e-6);

            Assert.IsTrue(DisplayUnitFormatter.TryParseToMeters("15.25", ViewerDisplayUnit.Metric, out double parsedBare));
            Assert.AreEqual(15.25, parsedBare, 1e-6);

            Assert.IsTrue(DisplayUnitFormatter.TryParseToMeters("-1.5", ViewerDisplayUnit.Metric, out double parsedNegative));
            Assert.AreEqual(-1.5, parsedNegative, 1e-6);
        }

        [TestCase("", ViewerDisplayUnit.ArchitecturalFeetInches)]
        [TestCase("   ", ViewerDisplayUnit.Metric)]
        [TestCase("abc", ViewerDisplayUnit.DecimalFeet)]
        [TestCase("12'-", ViewerDisplayUnit.ArchitecturalFeetInches)]
        [TestCase("12'-13\"", ViewerDisplayUnit.ArchitecturalFeetInches)]
        [TestCase("12'-1/0\"", ViewerDisplayUnit.ArchitecturalFeetInches)]
        [TestCase("NaN", ViewerDisplayUnit.Metric)]
        [TestCase("Infinity", ViewerDisplayUnit.DecimalFeet)]
        public void TryParseToMeters_InvalidInputs_ReturnsFalse(string input, ViewerDisplayUnit unit)
        {
            bool ok = DisplayUnitFormatter.TryParseToMeters(input, unit, out double parsed);

            Assert.IsFalse(ok, $"Expected '{input}' to fail parsing in {unit} mode.");
            Assert.AreEqual(0.0, parsed);
        }
    }
}
