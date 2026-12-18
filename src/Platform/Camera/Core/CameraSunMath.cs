using System;
using System.Globalization;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Pure deterministic solar time conversion and formatting utilities for <c>Platform/Camera</c>.
    /// Exchanges UTC ISO-8601 timestamps (<c>yyyy-MM-ddTHH:mm:ssZ</c>) with downstream viewers without
    /// introducing viewer-specific astronomical types in C#.
    /// </summary>
    public static class CameraSunMath
    {
        /// <summary>
        /// UI indicator shown when the active Revit view uses relative <c>SunAndShadowType.Lighting</c> mode.
        /// </summary>
        public const string LightingModeIndicatorText = "Revit Lighting mode (using local time)";

        public const int MinMinutesOfDay = 0;
        public const int MaxMinutesOfDay = 1439;

        /// <summary>
        /// Computes the effective UTC offset in hours: <c>TimeZoneHours + (UsesDst ? 1.0 : 0.0)</c>.
        /// </summary>
        public static double ComputeEffectiveUtcOffsetHours(double timeZoneHours, bool usesDst)
        {
            return timeZoneHours + (usesDst ? 1.0 : 0.0);
        }

        /// <summary>
        /// Normalizes a <see cref="DateTime"/> to <see cref="DateTimeKind.Utc"/> truncated to whole seconds.
        /// Unspecified timestamps (such as Revit <c>SunAndShadowSettings.StartDateAndTime</c>) are treated as UTC.
        /// </summary>
        public static DateTime NormalizeToUtc(DateTime timestamp)
        {
            DateTime utc = timestamp.Kind == DateTimeKind.Local
                ? timestamp.ToUniversalTime()
                : DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);

            return new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, utc.Second, DateTimeKind.Utc);
        }

        /// <summary>
        /// Formats a UTC timestamp as an ISO-8601 string (<c>yyyy-MM-ddTHH:mm:ssZ</c>).
        /// </summary>
        public static string FormatUtcIso8601(DateTime utcTimestamp)
        {
            DateTime normalized = NormalizeToUtc(utcTimestamp);
            return normalized.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Parses an ISO-8601 date-time string into a whole-second UTC <see cref="DateTime"/>.
        /// </summary>
        public static bool TryParseUtcIso8601(string? isoUtc, out DateTime utcTimestamp)
        {
            utcTimestamp = default;
            if (string.IsNullOrWhiteSpace(isoUtc))
            {
                return false;
            }

            string trimmed = isoUtc!.Trim();
            if (trimmed.IndexOf('T') < 0 && trimmed.IndexOf('t') < 0)
            {
                return false;
            }

            if (!DateTimeOffset.TryParse(
                    trimmed,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset parsed))
            {
                return false;
            }

            utcTimestamp = NormalizeToUtc(parsed.UtcDateTime);
            return true;
        }

        /// <summary>
        /// Converts a UTC timestamp to an unspecified local wall-clock <see cref="DateTime"/> using <paramref name="effectiveUtcOffsetHours"/>.
        /// </summary>
        public static DateTime UtcToLocal(DateTime utcTimestamp, double effectiveUtcOffsetHours)
        {
            DateTime utc = NormalizeToUtc(utcTimestamp);
            return DateTime.SpecifyKind(utc.AddHours(effectiveUtcOffsetHours), DateTimeKind.Unspecified);
        }

        /// <summary>
        /// Converts a local wall-clock <see cref="DateTime"/> to a UTC <see cref="DateTime"/> using <paramref name="effectiveUtcOffsetHours"/>.
        /// </summary>
        public static DateTime LocalToUtc(DateTime localDateTime, double effectiveUtcOffsetHours)
        {
            DateTime wallClock = DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified);
            return NormalizeToUtc(DateTime.SpecifyKind(wallClock.AddHours(-effectiveUtcOffsetHours), DateTimeKind.Utc));
        }

        /// <summary>
        /// Converts a local calendar date and minute-of-day (<c>0..1439</c>) into a UTC ISO-8601 string (<c>yyyy-MM-ddTHH:mm:ssZ</c>).
        /// </summary>
        public static string LocalDateAndMinutesToUtcIso8601(
            DateTime localDate,
            int minutesOfDay,
            double effectiveUtcOffsetHours)
        {
            int clamped = ClampMinutesOfDay(minutesOfDay);
            DateTime localDateTime = DateTime.SpecifyKind(localDate.Date.AddMinutes(clamped), DateTimeKind.Unspecified);
            DateTime utc = LocalToUtc(localDateTime, effectiveUtcOffsetHours);
            return FormatUtcIso8601(utc);
        }

        /// <summary>
        /// Clamps a minute-of-day value into <c>[0, 1439]</c>.
        /// </summary>
        public static int ClampMinutesOfDay(int minutesOfDay)
        {
            if (minutesOfDay < MinMinutesOfDay) return MinMinutesOfDay;
            if (minutesOfDay > MaxMinutesOfDay) return MaxMinutesOfDay;
            return minutesOfDay;
        }

        /// <summary>
        /// Parses a strict 24-hour <c>HH:mm</c> or <c>H:mm</c> string into minutes since midnight (<c>0..1439</c>).
        /// </summary>
        public static bool TryParseTimeOfDayMinutes(string? text, out int minutesOfDay)
        {
            minutesOfDay = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] parts = text!.Trim().Split(':');
            if (parts.Length != 2 ||
                parts[0].Length < 1 || parts[0].Length > 2 ||
                parts[1].Length != 2)
            {
                return false;
            }

            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hours) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
            {
                return false;
            }

            if (hours < 0 || hours > 23 || minutes < 0 || minutes > 59)
            {
                return false;
            }

            minutesOfDay = hours * 60 + minutes;
            return true;
        }

        /// <summary>
        /// Formats minutes since midnight (<c>0..1439</c>) as <c>HH:mm</c>.
        /// </summary>
        public static string FormatMinutesAsHHmm(int minutesOfDay)
        {
            int clamped = ClampMinutesOfDay(minutesOfDay);
            int hours = clamped / 60;
            int minutes = clamped % 60;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", hours, minutes);
        }

        /// <summary>
        /// Formats an effective UTC offset in hours as a concise label (e.g. <c>UTC-4</c>, <c>UTC+0</c>, <c>UTC+5:30</c>).
        /// </summary>
        public static string FormatUtcOffset(double effectiveUtcOffsetHours)
        {
            if (double.IsNaN(effectiveUtcOffsetHours) || double.IsInfinity(effectiveUtcOffsetHours))
            {
                return "UTC+0";
            }

            int totalMinutes = (int)Math.Round(effectiveUtcOffsetHours * 60.0, MidpointRounding.AwayFromZero);
            if (totalMinutes == 0)
            {
                return "UTC+0";
            }

            string sign = totalMinutes > 0 ? "+" : "-";
            int absMinutes = Math.Abs(totalMinutes);
            int hours = absMinutes / 60;
            int minutes = absMinutes % 60;

            return minutes == 0
                ? string.Format(CultureInfo.InvariantCulture, "UTC{0}{1}", sign, hours)
                : string.Format(CultureInfo.InvariantCulture, "UTC{0}{1}:{2:00}", sign, hours, minutes);
        }

        /// <summary>
        /// Formats a Revit solar local date-time for status pills (e.g. <c>Jun 21, 14:00</c>).
        /// </summary>
        public static string FormatRevitSunLabel(DateTime localDateTime)
        {
            return localDateTime.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Formats a manual time-of-day override label (e.g. <c>Manual 15:30</c>, or <c>Manual Dec 21, 15:30</c>
        /// when the override date differs from <paramref name="baseLocalDate"/>).
        /// </summary>
        public static string FormatManualOverrideLabel(DateTime overrideLocalDateTime, DateTime? baseLocalDate = null)
        {
            if (!baseLocalDate.HasValue || overrideLocalDateTime.Date == baseLocalDate.Value.Date)
            {
                return "Manual " + overrideLocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            }

            return "Manual " + overrideLocalDateTime.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Builds a <see cref="RevitSunState"/> from geographic Revit <c>SunAndShadowSettings</c>
        /// (<see cref="RevitSunMode.StillImage"/>, <see cref="RevitSunMode.SingleDay"/>, or <see cref="RevitSunMode.MultiDay"/>).
        /// </summary>
        public static RevitSunState CreateFromRevitSunSettings(
            RevitSunMode mode,
            DateTime startDateAndTimeUtc,
            double timeZoneHours,
            bool usesDst,
            Func<DateTimeOffset>? localClock = null)
        {
            if (mode == RevitSunMode.Lighting)
            {
                return ResolveLightingFallback(localClock);
            }

            DateTime utc = NormalizeToUtc(startDateAndTimeUtc);
            double effectiveOffset = ComputeEffectiveUtcOffsetHours(timeZoneHours, usesDst);
            DateTime local = UtcToLocal(utc, effectiveOffset);

            return new RevitSunState(
                mode: mode,
                utcTimestamp: utc,
                timeZoneHours: timeZoneHours,
                usesDst: usesDst,
                sourceLabel: FormatRevitSunLabel(local),
                isFallbackLightingLocalTime: false);
        }

        /// <summary>
        /// Resolves Revit's relative <see cref="RevitSunMode.Lighting"/> mode to the current local date and time
        /// in the machine's timezone via <paramref name="localClock"/> (defaulting to <see cref="DateTimeOffset.Now"/>).
        /// </summary>
        public static RevitSunState ResolveLightingFallback(Func<DateTimeOffset>? localClock = null)
        {
            DateTimeOffset now = (localClock ?? (() => DateTimeOffset.Now))();
            DateTime utc = NormalizeToUtc(now.UtcDateTime);
            double machineOffsetHours = now.Offset.TotalHours;
            DateTime local = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Unspecified);

            return new RevitSunState(
                mode: RevitSunMode.Lighting,
                utcTimestamp: utc,
                timeZoneHours: machineOffsetHours,
                usesDst: false,
                sourceLabel: FormatRevitSunLabel(local),
                isFallbackLightingLocalTime: true);
        }
    }
}
