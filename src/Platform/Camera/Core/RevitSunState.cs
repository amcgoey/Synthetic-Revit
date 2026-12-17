using System;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Solar study mode harvested from a Revit view's <c>SunAndShadowSettings</c>.
    /// </summary>
    public enum RevitSunMode
    {
        StillImage = 0,
        SingleDay = 1,
        MultiDay = 2,
        Lighting = 3
    }

    /// <summary>
    /// Immutable solar time snapshot harvested from a Revit <c>View3D</c>'s <c>SunAndShadowSettings</c>
    /// and <c>SiteLocation</c>, or resolved via the machine local-time fallback for relative <see cref="RevitSunMode.Lighting"/> mode.
    /// </summary>
    public sealed class RevitSunState
    {
        public RevitSunState(
            RevitSunMode mode,
            DateTime utcTimestamp,
            double timeZoneHours,
            bool usesDst,
            string sourceLabel,
            bool isFallbackLightingLocalTime)
        {
            Mode = mode;
            UtcTimestamp = CameraSunMath.NormalizeToUtc(utcTimestamp);
            TimeZoneHours = timeZoneHours;
            UsesDst = usesDst;
            SourceLabel = string.IsNullOrWhiteSpace(sourceLabel)
                ? CameraSunMath.FormatRevitSunLabel(CameraSunMath.UtcToLocal(UtcTimestamp, CameraSunMath.ComputeEffectiveUtcOffsetHours(timeZoneHours, usesDst)))
                : sourceLabel;
            IsFallbackLightingLocalTime = isFallbackLightingLocalTime;
        }

        public RevitSunMode Mode { get; }

        public DateTime UtcTimestamp { get; }

        public double TimeZoneHours { get; }

        public bool UsesDst { get; }

        public string SourceLabel { get; }

        public bool IsFallbackLightingLocalTime { get; }

        public double EffectiveUtcOffsetHours =>
            CameraSunMath.ComputeEffectiveUtcOffsetHours(TimeZoneHours, UsesDst);

        public string IsoUtc => CameraSunMath.FormatUtcIso8601(UtcTimestamp);

        public DateTime EffectiveLocalDateTime =>
            CameraSunMath.UtcToLocal(UtcTimestamp, EffectiveUtcOffsetHours);
    }
}
