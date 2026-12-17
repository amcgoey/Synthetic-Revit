using Synthetic.Platform.Geolocation;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Immutable camera pose expressed in local East-North-Up (ENU) meters and radians.
    /// </summary>
    public sealed class CameraPoseEnu
    {
        public CameraPoseEnu(
            EnuPointMeters positionEnu,
            EnuDirection forwardEnu,
            EnuDirection upEnu,
            double headingRad,
            double pitchRad,
            double verticalShiftRad = 0.0,
            double orthographicWidthMeters = CameraFovMath.DefaultOrthoWidthMeters)
        {
            PositionEnu = positionEnu;
            ForwardEnu = forwardEnu;
            UpEnu = upEnu;
            HeadingRad = CameraFovMath.NormalizeHeadingRad(headingRad);
            PitchRad = pitchRad;
            VerticalShiftRad = CameraFovMath.ClampVerticalShiftRad(verticalShiftRad);
            OrthographicWidthMeters = CameraFovMath.ClampOrthoWidthMeters(orthographicWidthMeters);
        }

        public EnuPointMeters PositionEnu { get; }
        public EnuDirection ForwardEnu { get; }
        public EnuDirection UpEnu { get; }
        public double HeadingRad { get; }
        public double PitchRad { get; }
        public double VerticalShiftRad { get; }
        public double OrthographicWidthMeters { get; }
    }
}
