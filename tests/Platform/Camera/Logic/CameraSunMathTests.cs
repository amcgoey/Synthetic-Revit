using System;
using NUnit.Framework;
using Synthetic.Platform.Camera;

namespace SyntheticTests.Platform.Camera
{
    [TestFixture]
    [UnitTest]
    public class CameraSunMathTests
    {
        [TestCase(-5.0, false, -5.0)]
        [TestCase(-5.0, true, -4.0)]
        [TestCase(0.0, false, 0.0)]
        [TestCase(0.0, true, 1.0)]
        [TestCase(5.5, false, 5.5)]
        [TestCase(5.5, true, 6.5)]
        public void ComputeEffectiveUtcOffsetHours_AddsOneHourOnlyWhenDstEnabled(
            double timeZoneHours,
            bool usesDst,
            double expectedOffsetHours)
        {
            double actual = CameraSunMath.ComputeEffectiveUtcOffsetHours(timeZoneHours, usesDst);
            Assert.AreEqual(expectedOffsetHours, actual, 1e-9);
        }

        [TestCase(-5.0, "UTC-5")]
        [TestCase(-4.0, "UTC-4")]
        [TestCase(0.0, "UTC+0")]
        [TestCase(2.0, "UTC+2")]
        [TestCase(5.5, "UTC+5:30")]
        [TestCase(-3.5, "UTC-3:30")]
        public void FormatUtcOffset_FormatsWholeAndFractionalOffsets(double offsetHours, string expected)
        {
            Assert.AreEqual(expected, CameraSunMath.FormatUtcOffset(offsetHours));
        }

        [Test]
        public void CreateFromRevitSunSettings_StillImageWithDst_ComputesUtcIsoAndLocalSourceLabel()
        {
            // Boston summer solstice: 14:00 EDT (UTC-5 + 1 DST = UTC-4) -> 18:00:00Z
            var startUtc = new DateTime(2026, 6, 21, 18, 0, 0, DateTimeKind.Utc);

            RevitSunState state = CameraSunMath.CreateFromRevitSunSettings(
                RevitSunMode.StillImage,
                startUtc,
                timeZoneHours: -5.0,
                usesDst: true);

            Assert.AreEqual(RevitSunMode.StillImage, state.Mode);
            Assert.AreEqual(DateTimeKind.Utc, state.UtcTimestamp.Kind);
            Assert.AreEqual("2026-06-21T18:00:00Z", state.IsoUtc);
            Assert.AreEqual(-5.0, state.TimeZoneHours, 1e-9);
            Assert.IsTrue(state.UsesDst);
            Assert.AreEqual(-4.0, state.EffectiveUtcOffsetHours, 1e-9);
            Assert.AreEqual("Jun 21, 14:00", state.SourceLabel);
            Assert.IsFalse(state.IsFallbackLightingLocalTime);
        }

        [Test]
        public void CreateFromRevitSunSettings_SingleDayAndMultiDay_PreserveModeAndFullDateUtc()
        {
            var winterUtc = new DateTime(2026, 12, 21, 15, 30, 0, DateTimeKind.Unspecified);

            RevitSunState singleDay = CameraSunMath.CreateFromRevitSunSettings(
                RevitSunMode.SingleDay,
                winterUtc,
                timeZoneHours: -5.0,
                usesDst: false);

            Assert.AreEqual(RevitSunMode.SingleDay, singleDay.Mode);
            Assert.AreEqual("2026-12-21T15:30:00Z", singleDay.IsoUtc);
            Assert.AreEqual("Dec 21, 10:30", singleDay.SourceLabel);
            Assert.IsFalse(singleDay.IsFallbackLightingLocalTime);

            RevitSunState multiDay = CameraSunMath.CreateFromRevitSunSettings(
                RevitSunMode.MultiDay,
                winterUtc,
                timeZoneHours: 1.0,
                usesDst: false);

            Assert.AreEqual(RevitSunMode.MultiDay, multiDay.Mode);
            Assert.AreEqual("2026-12-21T15:30:00Z", multiDay.IsoUtc);
            Assert.AreEqual("Dec 21, 16:30", multiDay.SourceLabel);
            Assert.IsFalse(multiDay.IsFallbackLightingLocalTime);
        }

        [Test]
        public void ResolveLightingFallback_UsesInjectedLocalClockAndMachineTimezoneOffset()
        {
            // Machine local time: 2026-07-04 15:45:00 at UTC-7 -> 2026-07-04T22:45:00Z
            var fixedLocal = new DateTimeOffset(2026, 7, 4, 15, 45, 0, TimeSpan.FromHours(-7));

            RevitSunState state = CameraSunMath.ResolveLightingFallback(() => fixedLocal);

            Assert.AreEqual(RevitSunMode.Lighting, state.Mode);
            Assert.IsTrue(state.IsFallbackLightingLocalTime);
            Assert.AreEqual("2026-07-04T22:45:00Z", state.IsoUtc);
            Assert.AreEqual(-7.0, state.EffectiveUtcOffsetHours, 1e-9);
            Assert.AreEqual("Jul 4, 15:45", state.SourceLabel);
            Assert.AreEqual(new DateTime(2026, 7, 4, 15, 45, 0), state.EffectiveLocalDateTime);
        }

        [Test]
        public void LocalDateAndMinutesToUtcIso8601_RoundTripsAcrossDateBoundary()
        {
            // 2026-06-21 22:30 at UTC-4 -> 2026-06-22T02:30:00Z
            string iso = CameraSunMath.LocalDateAndMinutesToUtcIso8601(
                new DateTime(2026, 6, 21),
                minutesOfDay: 22 * 60 + 30,
                effectiveUtcOffsetHours: -4.0);

            Assert.AreEqual("2026-06-22T02:30:00Z", iso);

            Assert.IsTrue(CameraSunMath.TryParseUtcIso8601(iso, out DateTime parsedUtc));
            Assert.AreEqual(DateTimeKind.Utc, parsedUtc.Kind);

            DateTime local = CameraSunMath.UtcToLocal(parsedUtc, -4.0);
            Assert.AreEqual(new DateTime(2026, 6, 21, 22, 30, 0), local);
        }

        [TestCase("00:00", true, 0)]
        [TestCase("9:05", true, 545)]
        [TestCase("15:30", true, 930)]
        [TestCase("23:59", true, 1439)]
        [TestCase("24:00", false, 0)]
        [TestCase("12:60", false, 0)]
        [TestCase("-1:00", false, 0)]
        [TestCase("invalid", false, 0)]
        [TestCase("", false, 0)]
        public void TryParseTimeOfDayMinutes_ValidatesStrictHHmmRange(string input, bool expectedValid, int expectedMinutes)
        {
            bool valid = CameraSunMath.TryParseTimeOfDayMinutes(input, out int minutes);
            Assert.AreEqual(expectedValid, valid);
            if (expectedValid)
            {
                Assert.AreEqual(expectedMinutes, minutes);
            }
        }

        [Test]
        public void FormatManualOverrideLabel_ShowsTimeOnlyWhenDateMatchesBaseDateAndDateWhenDifferent()
        {
            var baseDate = new DateTime(2026, 6, 21);

            string sameDate = CameraSunMath.FormatManualOverrideLabel(new DateTime(2026, 6, 21, 15, 30, 0), baseDate);
            Assert.AreEqual("Manual 15:30", sameDate);

            string differentDate = CameraSunMath.FormatManualOverrideLabel(new DateTime(2026, 12, 21, 15, 30, 0), baseDate);
            Assert.AreEqual("Manual Dec 21, 15:30", differentDate);
        }
    }
}
