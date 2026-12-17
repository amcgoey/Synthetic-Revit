using System;
using Synthetic.Platform.Geolocation;

namespace Synthetic.Platform.Camera
{
    /// <summary>
    /// Pure result of resolving probed camera frustum metrics (perspective FOV or orthographic width).
    /// </summary>
    public readonly struct ProbedCameraMetrics
    {
        public ProbedCameraMetrics(
            double hfovDegrees,
            double vfovDegrees,
            double orthoWidthMeters,
            bool usedFovFallback)
        {
            HfovDegrees = hfovDegrees;
            VfovDegrees = vfovDegrees;
            OrthoWidthMeters = orthoWidthMeters;
            UsedFovFallback = usedFovFallback;
        }

        public double HfovDegrees { get; }
        public double VfovDegrees { get; }
        public double OrthoWidthMeters { get; }
        public bool UsedFovFallback { get; }
    }

    /// <summary>
    /// Symmetric near-plane perspective crop box bounds in Revit internal feet.
    /// </summary>
    public readonly struct SymmetricCropBoundsFeet
    {
        public SymmetricCropBoundsFeet(
            double minXFeet,
            double minYFeet,
            double minZFeet,
            double maxXFeet,
            double maxYFeet,
            double maxZFeet)
        {
            MinXFeet = minXFeet;
            MinYFeet = minYFeet;
            MinZFeet = minZFeet;
            MaxXFeet = maxXFeet;
            MaxYFeet = maxYFeet;
            MaxZFeet = maxZFeet;
        }

        public double MinXFeet { get; }
        public double MinYFeet { get; }
        public double MinZFeet { get; }
        public double MaxXFeet { get; }
        public double MaxYFeet { get; }
        public double MaxZFeet { get; }
    }

    /// <summary>
    /// Pure result of entering Enscape-parity Two-Point Perspective from a 3D ENU camera orientation.
    /// Levels <see cref="HorizontalForwardEnu"/> onto the horizon (<c>pitch = 0</c>) and maps original
    /// camera pitch 1:1 into <see cref="VerticalShiftRad"/> clamped to <c>[-pi/4, +pi/4]</c>.
    /// </summary>
    public readonly struct TwoPointEntryResult
    {
        public TwoPointEntryResult(
            EnuDirection horizontalForwardEnu,
            EnuDirection upEnu,
            double headingRad,
            double verticalShiftRad)
        {
            HorizontalForwardEnu = horizontalForwardEnu;
            UpEnu = upEnu;
            HeadingRad = headingRad;
            VerticalShiftRad = verticalShiftRad;
        }

        public EnuDirection HorizontalForwardEnu { get; }
        public EnuDirection UpEnu { get; }
        public double HeadingRad { get; }
        public double VerticalShiftRad { get; }
    }

    /// <summary>
    /// Deterministic camera FOV, aspect ratio, heading/pitch (including nadir/zenith fallback),
    /// two-point shift-lens, and perspective crop-box math.
    /// </summary>
    public static class CameraFovMath
    {
        public const double DefaultHfovDegrees = 70.0;
        public const double MinHfovDegrees = 10.0;
        public const double MaxHfovDegrees = 140.0;
        public const double FallbackVfovDegrees = 45.0;

        public const double MinCesiumFovDegrees = 5.0;
        public const double MaxCesiumFovDegrees = 170.0;

        public const double MaxVerticalShiftRad = Math.PI / 4.0;

        public const double DefaultOrthoWidthMeters = 50.0;
        public const double MinOrthoWidthMeters = 1.0;
        public const double MaxOrthoWidthMeters = 50000.0;

        public const double DefaultNearFeet = 0.1;
        public const double DefaultFarFeet = 5000.0;

        public const double MinValidTargetDistanceFeet = 1e-6;
        public const double NadirZenithHorizontalEpsilon = 1e-6;

        private const double DegToRad = Math.PI / 180.0;
        private const double RadToDeg = 180.0 / Math.PI;
        private const double TwoPi = Math.PI * 2.0;

        /// <summary>
        /// Clamps horizontal FOV in degrees to [<see cref="MinHfovDegrees"/>, <see cref="MaxHfovDegrees"/>],
        /// returning <see cref="DefaultHfovDegrees"/> for non-finite inputs.
        /// </summary>
        public static double ClampHfovDegrees(double hfovDegrees)
        {
            if (double.IsNaN(hfovDegrees) || double.IsInfinity(hfovDegrees))
            {
                return DefaultHfovDegrees;
            }

            return Clamp(hfovDegrees, MinHfovDegrees, MaxHfovDegrees);
        }

        /// <summary>
        /// Clamps a two-point vertical lens shift angle in radians to [-pi/4, +pi/4],
        /// returning <c>0.0</c> for non-finite inputs.
        /// </summary>
        public static double ClampVerticalShiftRad(double verticalShiftRad)
        {
            if (double.IsNaN(verticalShiftRad) || double.IsInfinity(verticalShiftRad))
            {
                return 0.0;
            }

            return Clamp(verticalShiftRad, -MaxVerticalShiftRad, MaxVerticalShiftRad);
        }

        /// <summary>
        /// Clamps an orthographic view width in meters to [<see cref="MinOrthoWidthMeters"/>, <see cref="MaxOrthoWidthMeters"/>],
        /// returning <see cref="DefaultOrthoWidthMeters"/> for non-finite or non-positive inputs.
        /// </summary>
        public static double ClampOrthoWidthMeters(double orthoWidthMeters)
        {
            if (double.IsNaN(orthoWidthMeters) || double.IsInfinity(orthoWidthMeters) || orthoWidthMeters <= 0.0)
            {
                return DefaultOrthoWidthMeters;
            }

            return Clamp(orthoWidthMeters, MinOrthoWidthMeters, MaxOrthoWidthMeters);
        }

        /// <summary>
        /// Normalizes a heading angle in radians to the half-open interval [0, 2*pi).
        /// </summary>
        public static double NormalizeHeadingRad(double headingRad)
        {
            if (double.IsNaN(headingRad) || double.IsInfinity(headingRad))
            {
                return 0.0;
            }

            double wrapped = headingRad % TwoPi;
            if (wrapped < 0.0)
            {
                wrapped += TwoPi;
            }

            // Guard against -0.0 or tiny negative wrapping to 2*pi
            if (wrapped >= TwoPi)
            {
                wrapped -= TwoPi;
            }

            return wrapped;
        }

        /// <summary>
        /// Converts horizontal FOV (degrees) to vertical FOV (degrees) for a given viewport aspect ratio (<c>width / height</c>).
        /// </summary>
        public static double HfovToVfovDegrees(double hfovDegrees, double aspectRatio)
        {
            if (aspectRatio <= 0.0 || double.IsNaN(aspectRatio) || double.IsInfinity(aspectRatio))
            {
                throw new ArgumentOutOfRangeException(nameof(aspectRatio), "Aspect ratio must be a finite positive number.");
            }

            double safeHfov = Clamp(hfovDegrees, 1.0, 179.0);
            double halfHfovRad = safeHfov * DegToRad * 0.5;
            double vfovRad = 2.0 * Math.Atan(Math.Tan(halfHfovRad) / aspectRatio);
            return vfovRad * RadToDeg;
        }

        /// <summary>
        /// Converts vertical FOV (degrees) to horizontal FOV (degrees) for a given viewport aspect ratio (<c>width / height</c>).
        /// </summary>
        public static double VfovToHfovDegrees(double vfovDegrees, double aspectRatio)
        {
            if (aspectRatio <= 0.0 || double.IsNaN(aspectRatio) || double.IsInfinity(aspectRatio))
            {
                throw new ArgumentOutOfRangeException(nameof(aspectRatio), "Aspect ratio must be a finite positive number.");
            }

            double safeVfov = Clamp(vfovDegrees, 1.0, 179.0);
            double halfVfovRad = safeVfov * DegToRad * 0.5;
            double hfovRad = 2.0 * Math.Atan(Math.Tan(halfVfovRad) * aspectRatio);
            return hfovRad * RadToDeg;
        }

        /// <summary>
        /// Computes CesiumJS's max-axis <c>PerspectiveFrustum.fov</c> in degrees (horizontal when <c>aspect &gt;= 1</c>,
        /// vertical when <c>aspect &lt; 1</c>), clamped to [<see cref="MinCesiumFovDegrees"/>, <see cref="MaxCesiumFovDegrees"/>].
        /// </summary>
        public static double ComputeCesiumFovDegrees(
            double hfovDegrees,
            double vfovDegrees,
            CameraFovMode fovMode,
            double aspectRatio)
        {
            if (aspectRatio <= 0.0 || double.IsNaN(aspectRatio) || double.IsInfinity(aspectRatio))
            {
                throw new ArgumentOutOfRangeException(nameof(aspectRatio), "Aspect ratio must be a finite positive number.");
            }

            double rawFov;
            if (fovMode == CameraFovMode.Vfov)
            {
                rawFov = aspectRatio >= 1.0
                    ? VfovToHfovDegrees(vfovDegrees, aspectRatio)
                    : vfovDegrees;
            }
            else
            {
                rawFov = aspectRatio >= 1.0
                    ? hfovDegrees
                    : HfovToVfovDegrees(hfovDegrees, aspectRatio);
            }

            if (double.IsNaN(rawFov) || double.IsInfinity(rawFov))
            {
                return DefaultHfovDegrees;
            }

            return Clamp(rawFov, MinCesiumFovDegrees, MaxCesiumFovDegrees);
        }

        /// <summary>
        /// Computes an angular FOV in degrees from a Revit <c>CameraInfo</c> extent and target distance.
        /// </summary>
        public static double ComputeFovFromCameraExtentDegrees(double extentFeet, double targetDistanceFeet)
        {
            if (extentFeet <= 0.0 || targetDistanceFeet <= MinValidTargetDistanceFeet)
            {
                return DefaultHfovDegrees;
            }

            return 2.0 * Math.Atan((extentFeet * 0.5) / targetDistanceFeet) * RadToDeg;
        }

        /// <summary>
        /// Resolves perspective FOV or orthographic width metrics from probed Revit <c>CameraInfo</c> and <c>CropBox</c>
        /// dimensions, applying safe fallbacks whenever camera info is missing or degenerate.
        /// </summary>
        public static ProbedCameraMetrics ResolveProbedCameraMetrics(
            bool viewIsPerspective,
            bool hasCameraInfo,
            bool cameraInfoIsPerspective,
            double horizontalExtentFeet,
            double verticalExtentFeet,
            double targetDistanceFeet,
            bool hasActiveCropBox,
            double cropBoxWidthFeet,
            double cropBoxHeightFeet)
        {
            if (viewIsPerspective)
            {
                bool hasValidPerspectiveCamera =
                    hasCameraInfo &&
                    cameraInfoIsPerspective &&
                    targetDistanceFeet > MinValidTargetDistanceFeet &&
                    horizontalExtentFeet > 1e-9 &&
                    verticalExtentFeet > 1e-9;

                if (hasValidPerspectiveCamera)
                {
                    double hfovDeg = ComputeFovFromCameraExtentDegrees(horizontalExtentFeet, targetDistanceFeet);
                    double vfovDeg = ComputeFovFromCameraExtentDegrees(verticalExtentFeet, targetDistanceFeet);
                    return new ProbedCameraMetrics(
                        hfovDegrees: hfovDeg,
                        vfovDegrees: vfovDeg,
                        orthoWidthMeters: DefaultOrthoWidthMeters,
                        usedFovFallback: false);
                }

                double fallbackHfov = DefaultHfovDegrees;
                double fallbackVfov = FallbackVfovDegrees;
                if (hasActiveCropBox && cropBoxWidthFeet > 1e-6 && cropBoxHeightFeet > 1e-6)
                {
                    double cropAspect = cropBoxWidthFeet / cropBoxHeightFeet;
                    fallbackVfov = HfovToVfovDegrees(fallbackHfov, cropAspect);
                }

                return new ProbedCameraMetrics(
                    hfovDegrees: fallbackHfov,
                    vfovDegrees: fallbackVfov,
                    orthoWidthMeters: DefaultOrthoWidthMeters,
                    usedFovFallback: true);
            }

            double orthoWidthMeters;
            bool usedOrthoFallback;
            if (hasActiveCropBox && cropBoxWidthFeet > 1e-6)
            {
                orthoWidthMeters = ClampOrthoWidthMeters(
                    GeolocationFrame.InternationalFeetToMeters(cropBoxWidthFeet));
                usedOrthoFallback = false;
            }
            else if (hasCameraInfo && !cameraInfoIsPerspective && horizontalExtentFeet > 1e-6 && hasActiveCropBox)
            {
                orthoWidthMeters = ClampOrthoWidthMeters(
                    GeolocationFrame.InternationalFeetToMeters(horizontalExtentFeet));
                usedOrthoFallback = false;
            }
            else
            {
                orthoWidthMeters = DefaultOrthoWidthMeters;
                usedOrthoFallback = true;
            }

            return new ProbedCameraMetrics(
                hfovDegrees: DefaultHfovDegrees,
                vfovDegrees: FallbackVfovDegrees,
                orthoWidthMeters: orthoWidthMeters,
                usedFovFallback: usedOrthoFallback);
        }

        /// <summary>
        /// Computes ENU heading (clockwise from True North, [0, 2*pi)) and pitch ([-pi/2, +pi/2])
        /// from unit forward and up vectors, applying nadir/zenith heading fallback via <paramref name="upEnu"/>
        /// when horizontal magnitude is below <see cref="NadirZenithHorizontalEpsilon"/>.
        /// </summary>
        public static void ComputeHeadingAndPitch(
            EnuDirection forwardEnu,
            EnuDirection upEnu,
            out double headingRad,
            out double pitchRad)
        {
            EnuDirection fwd = forwardEnu.Normalized();
            EnuDirection up = upEnu.Normalized();

            double clampedUp = Clamp(fwd.Up, -1.0, 1.0);
            pitchRad = Math.Asin(clampedUp);

            double horizMag = Math.Sqrt((fwd.East * fwd.East) + (fwd.North * fwd.North));
            if (horizMag < NadirZenithHorizontalEpsilon)
            {
                // Nadir (looking straight down, fwd.Up < 0): screen-up points toward heading (+upEnu).
                // Zenith (looking straight up, fwd.Up > 0): screen-up points opposite heading (-upEnu).
                double sign = fwd.Up < 0.0 ? 1.0 : -1.0;
                double refEast = up.East * sign;
                double refNorth = up.North * sign;
                double refHorizMag = Math.Sqrt((refEast * refEast) + (refNorth * refNorth));
                headingRad = refHorizMag < NadirZenithHorizontalEpsilon
                    ? 0.0
                    : NormalizeHeadingRad(Math.Atan2(refEast, refNorth));
            }
            else
            {
                headingRad = NormalizeHeadingRad(Math.Atan2(fwd.East, fwd.North));
            }
        }

        /// <summary>
        /// Builds a normalized <see cref="CameraPoseEnu"/> from ENU eye position, forward direction, and up direction.
        /// </summary>
        public static CameraPoseEnu BuildPoseFromRevitOrientation(
            EnuPointMeters positionEnu,
            EnuDirection forwardEnu,
            EnuDirection upEnu,
            double orthographicWidthMeters = DefaultOrthoWidthMeters,
            double verticalShiftRad = 0.0)
        {
            EnuDirection fwd = forwardEnu.Normalized();
            EnuDirection up = upEnu.Normalized();
            ComputeHeadingAndPitch(fwd, up, out double headingRad, out double pitchRad);

            return new CameraPoseEnu(
                positionEnu: positionEnu,
                forwardEnu: fwd,
                upEnu: up,
                headingRad: headingRad,
                pitchRad: pitchRad,
                verticalShiftRad: verticalShiftRad,
                orthographicWidthMeters: orthographicWidthMeters);
        }

        /// <summary>
        /// Computes symmetric perspective near-plane crop bounds in Revit feet for the given HFOV and VFOV.
        /// </summary>
        public static SymmetricCropBoundsFeet ComputeSymmetricPerspectiveCropBounds(
            double hfovDegrees,
            double vfovDegrees,
            double nearFeet = DefaultNearFeet,
            double farFeet = DefaultFarFeet)
        {
            double safeNear = nearFeet > 1e-6 ? nearFeet : DefaultNearFeet;
            double safeFar = farFeet > safeNear ? farFeet : DefaultFarFeet;
            double safeHfov = Clamp(hfovDegrees, 1.0, 179.0);
            double safeVfov = Clamp(vfovDegrees, 1.0, 179.0);

            double halfW = safeNear * Math.Tan(safeHfov * DegToRad * 0.5);
            double halfH = safeNear * Math.Tan(safeVfov * DegToRad * 0.5);

            return new SymmetricCropBoundsFeet(
                minXFeet: -halfW,
                minYFeet: -halfH,
                minZFeet: -safeFar,
                maxXFeet: halfW,
                maxYFeet: halfH,
                maxZFeet: -safeNear);
        }

        /// <summary>
        /// Reconstructs orthonormal ENU forward and up vectors from a leveled horizontal forward direction
        /// and a two-point vertical shift angle (clamped to [-pi/4, +pi/4]).
        /// </summary>
        public static void ReconstructForwardUpFromTwoPoint(
            EnuDirection horizontalForwardEnu,
            double verticalShiftRad,
            out EnuDirection forwardEnu,
            out EnuDirection upEnu)
        {
            ReconstructForwardUpFromTwoPoint(
                horizontalForwardEnu,
                verticalShiftRad,
                originalUneditedPitchRad: null,
                out forwardEnu,
                out upEnu);
        }

        /// <summary>
        /// Reconstructs orthonormal ENU forward and up vectors from a leveled horizontal forward direction
        /// and a two-point vertical shift angle, preserving an unedited original Revit pitch beyond
        /// <c>±45°</c> when <paramref name="verticalShiftRad"/> remains at the clamped boundary.
        /// </summary>
        public static void ReconstructForwardUpFromTwoPoint(
            EnuDirection horizontalForwardEnu,
            double verticalShiftRad,
            double? originalUneditedPitchRad,
            out EnuDirection forwardEnu,
            out EnuDirection upEnu)
        {
            double effectivePitchRad = ClampVerticalShiftRad(verticalShiftRad);
            if (originalUneditedPitchRad.HasValue &&
                !double.IsNaN(originalUneditedPitchRad.Value) &&
                !double.IsInfinity(originalUneditedPitchRad.Value) &&
                Math.Abs(originalUneditedPitchRad.Value) > MaxVerticalShiftRad)
            {
                double clampedOriginal = ClampVerticalShiftRad(originalUneditedPitchRad.Value);
                if (Math.Abs(effectivePitchRad - clampedOriginal) <= 1e-5)
                {
                    const double maxPreservedPitchRad = 89.5 * DegToRad;
                    effectivePitchRad = Clamp(originalUneditedPitchRad.Value, -maxPreservedPitchRad, maxPreservedPitchRad);
                }
            }

            double horizLen = Math.Sqrt(
                (horizontalForwardEnu.East * horizontalForwardEnu.East) +
                (horizontalForwardEnu.North * horizontalForwardEnu.North));

            EnuDirection horiz = horizLen > NadirZenithHorizontalEpsilon
                ? new EnuDirection(horizontalForwardEnu.East / horizLen, horizontalForwardEnu.North / horizLen, 0.0)
                : new EnuDirection(0.0, 1.0, 0.0);

            double cosPitch = Math.Cos(effectivePitchRad);
            double sinPitch = Math.Sin(effectivePitchRad);

            forwardEnu = new EnuDirection(
                horiz.East * cosPitch,
                horiz.North * cosPitch,
                sinPitch).Normalized();

            var worldUp = new EnuDirection(0.0, 0.0, 1.0);
            EnuDirection right = forwardEnu.Cross(worldUp).Normalized();
            upEnu = right.Cross(forwardEnu).Normalized();
        }

        /// <summary>
        /// Computes symmetric near-plane perspective <c>CropBox</c> bounds for writing viewer framing back
        /// to a Revit perspective <c>View3D</c>, preserving existing <c>farFt</c> (or <see cref="DefaultFarFeet"/>)
        /// and existing crop aspect ratio when cropped.
        /// </summary>
        public static SymmetricCropBoundsFeet ComputePerspectiveWriteBackCropBounds(
            double activeHfovDegrees,
            double activeVfovDegrees,
            bool syncRevitVfov,
            bool hasExistingCropBox,
            double existingCropWidthFeet,
            double existingCropHeightFeet,
            double existingCropMinZFeet)
        {
            double farFeet = hasExistingCropBox &&
                             !double.IsNaN(existingCropMinZFeet) &&
                             !double.IsInfinity(existingCropMinZFeet) &&
                             existingCropMinZFeet < -DefaultNearFeet
                ? -existingCropMinZFeet
                : DefaultFarFeet;

            bool hasValidCropAspect = hasExistingCropBox &&
                                      !double.IsNaN(existingCropWidthFeet) &&
                                      !double.IsInfinity(existingCropWidthFeet) &&
                                      !double.IsNaN(existingCropHeightFeet) &&
                                      !double.IsInfinity(existingCropHeightFeet) &&
                                      existingCropWidthFeet > 1e-6 &&
                                      existingCropHeightFeet > 1e-6;

            double safeHfov = !double.IsNaN(activeHfovDegrees) && !double.IsInfinity(activeHfovDegrees)
                ? Clamp(activeHfovDegrees, 1.0, 179.0)
                : DefaultHfovDegrees;
            double safeVfov = !double.IsNaN(activeVfovDegrees) && !double.IsInfinity(activeVfovDegrees)
                ? Clamp(activeVfovDegrees, 1.0, 179.0)
                : FallbackVfovDegrees;

            double targetHfov;
            double targetVfov;

            if (hasValidCropAspect)
            {
                double cropAspect = existingCropWidthFeet / existingCropHeightFeet;
                if (syncRevitVfov)
                {
                    targetVfov = safeVfov;
                    targetHfov = VfovToHfovDegrees(targetVfov, cropAspect);
                }
                else
                {
                    targetHfov = safeHfov;
                    targetVfov = HfovToVfovDegrees(targetHfov, cropAspect);
                }
            }
            else
            {
                targetHfov = safeHfov;
                targetVfov = safeVfov;
            }

            return ComputeSymmetricPerspectiveCropBounds(
                hfovDegrees: targetHfov,
                vfovDegrees: targetVfov,
                nearFeet: DefaultNearFeet,
                farFeet: farFeet);
        }

        /// <summary>
        /// Scales an orthographic Revit <c>View3D</c>'s <c>CropBox</c> X/Y extents around its existing center
        /// to match <paramref name="orthoWidthMeters"/> while preserving aspect ratio and existing Z clip bounds
        /// (never applying perspective <c>nearFt = 0.1</c> bounds).
        /// </summary>
        public static SymmetricCropBoundsFeet ComputeScaledOrthographicCropBounds(
            double orthoWidthMeters,
            double existingMinXFeet,
            double existingMinYFeet,
            double existingMinZFeet,
            double existingMaxXFeet,
            double existingMaxYFeet,
            double existingMaxZFeet,
            double fallbackAspectRatio = 16.0 / 9.0)
        {
            double clampedWidthMeters = ClampOrthoWidthMeters(orthoWidthMeters);
            double targetWidthFeet = GeolocationFrame.MetersToInternationalFeet(clampedWidthMeters);

            double existingWidthFeet = existingMaxXFeet - existingMinXFeet;
            double existingHeightFeet = existingMaxYFeet - existingMinYFeet;
            double centerX = (existingMinXFeet + existingMaxXFeet) * 0.5;
            double centerY = (existingMinYFeet + existingMaxYFeet) * 0.5;

            if (double.IsNaN(centerX) || double.IsInfinity(centerX)) centerX = 0.0;
            if (double.IsNaN(centerY) || double.IsInfinity(centerY)) centerY = 0.0;

            double safeFallbackAspect = fallbackAspectRatio > 1e-6 && !double.IsNaN(fallbackAspectRatio) && !double.IsInfinity(fallbackAspectRatio)
                ? fallbackAspectRatio
                : (16.0 / 9.0);
            double aspect = existingWidthFeet > 1e-6 && existingHeightFeet > 1e-6 &&
                            !double.IsNaN(existingWidthFeet) && !double.IsInfinity(existingWidthFeet) &&
                            !double.IsNaN(existingHeightFeet) && !double.IsInfinity(existingHeightFeet)
                ? existingWidthFeet / existingHeightFeet
                : safeFallbackAspect;

            double targetHeightFeet = targetWidthFeet / aspect;
            double halfW = targetWidthFeet * 0.5;
            double halfH = targetHeightFeet * 0.5;

            double minZ = (!double.IsNaN(existingMinZFeet) && !double.IsInfinity(existingMinZFeet)) ? existingMinZFeet : -1000.0;
            double maxZ = (!double.IsNaN(existingMaxZFeet) && !double.IsInfinity(existingMaxZFeet)) ? existingMaxZFeet : 1000.0;
            if (maxZ <= minZ + 1e-6)
            {
                minZ = -1000.0;
                maxZ = 1000.0;
            }

            return new SymmetricCropBoundsFeet(
                minXFeet: centerX - halfW,
                minYFeet: centerY - halfH,
                minZFeet: minZ,
                maxXFeet: centerX + halfW,
                maxYFeet: centerY + halfH,
                maxZFeet: maxZ);
        }

        /// <summary>
        /// Orthonormalizes a Revit Internal forward/up direction pair into right-handed unit vectors
        /// (<c>right = fwd x up</c>, <c>up = right x fwd</c>).
        /// </summary>
        public static void OrthonormalizeForwardUp(
            GeolocationVector3D forward,
            GeolocationVector3D up,
            out GeolocationVector3D unitForward,
            out GeolocationVector3D unitUp)
        {
            unitForward = NormalizeVector(forward, GeolocationVector3D.UnitY);

            GeolocationVector3D right = unitForward.Cross(up);
            double rightLen = Math.Sqrt(right.Dot(right));
            if (rightLen < 1e-9 || double.IsNaN(rightLen) || double.IsInfinity(rightLen))
            {
                GeolocationVector3D fallbackAxis = Math.Abs(unitForward.Z) < 0.9
                    ? GeolocationVector3D.UnitZ
                    : GeolocationVector3D.UnitY;
                right = unitForward.Cross(fallbackAxis);
            }

            GeolocationVector3D unitRight = NormalizeVector(right, GeolocationVector3D.UnitX);
            unitUp = NormalizeVector(unitRight.Cross(unitForward), GeolocationVector3D.UnitZ);
        }

        /// <summary>
        /// Returns <c>true</c> when <paramref name="effectiveProjection"/> can be written back to a Revit
        /// <c>View3D</c> with immutable <paramref name="viewIsPerspective"/>.
        /// </summary>
        public static bool IsProjectionCompatibleWithView(
            bool viewIsPerspective,
            CameraProjectionMode effectiveProjection)
        {
            return viewIsPerspective
                ? effectiveProjection == CameraProjectionMode.ThreePoint ||
                  effectiveProjection == CameraProjectionMode.TwoPoint
                : effectiveProjection == CameraProjectionMode.Orthographic;
        }

        private static GeolocationVector3D NormalizeVector(GeolocationVector3D vector, GeolocationVector3D fallback)
        {
            double len = Math.Sqrt(vector.Dot(vector));
            if (len <= 1e-12 || double.IsNaN(len) || double.IsInfinity(len))
            {
                return fallback;
            }

            return new GeolocationVector3D(vector.X / len, vector.Y / len, vector.Z / len);
        }

        /// <summary>
        /// Maps a 3D ENU camera orientation into Enscape-parity Two-Point Perspective:
        /// computes pitch (<c>asin(clamp(fwdEnu.Up, -1, 1))</c>) mapped 1:1 into
        /// <c>verticalShiftRad</c> clamped to <c>[-pi/4, +pi/4]</c>, while leveling
        /// <c>pitch = 0</c> along the horizontal forward direction (applying nadir/zenith
        /// <paramref name="upEnu"/> heading fallback when horizontal magnitude is degenerate).
        /// </summary>
        public static TwoPointEntryResult ComputeTwoPointEntry(
            EnuDirection forwardEnu,
            EnuDirection upEnu)
        {
            ComputeHeadingAndPitch(forwardEnu, upEnu, out double headingRad, out double pitchRad);
            double verticalShiftRad = ClampVerticalShiftRad(pitchRad);

            var horizontalForward = new EnuDirection(
                Math.Sin(headingRad),
                Math.Cos(headingRad),
                0.0).Normalized();

            return new TwoPointEntryResult(
                horizontalForwardEnu: horizontalForward,
                upEnu: new EnuDirection(0.0, 0.0, 1.0),
                headingRad: headingRad,
                verticalShiftRad: verticalShiftRad);
        }

        /// <summary>
        /// Levels an ENU camera pose into Enscape-parity Two-Point Perspective (<c>PitchRad = 0</c>),
        /// preserving eye position and orthographic width while setting <c>VerticalShiftRad</c> to
        /// <paramref name="explicitVerticalShiftRad"/> when supplied or the clamped entry pitch otherwise.
        /// </summary>
        public static CameraPoseEnu ToTwoPointPose(
            CameraPoseEnu sourcePose,
            double? explicitVerticalShiftRad = null)
        {
            if (sourcePose == null)
            {
                throw new ArgumentNullException(nameof(sourcePose));
            }

            TwoPointEntryResult entry = ComputeTwoPointEntry(sourcePose.ForwardEnu, sourcePose.UpEnu);
            double shiftRad = explicitVerticalShiftRad.HasValue
                ? ClampVerticalShiftRad(explicitVerticalShiftRad.Value)
                : entry.VerticalShiftRad;

            return new CameraPoseEnu(
                positionEnu: sourcePose.PositionEnu,
                forwardEnu: entry.HorizontalForwardEnu,
                upEnu: entry.UpEnu,
                headingRad: entry.HeadingRad,
                pitchRad: 0.0,
                verticalShiftRad: shiftRad,
                orthographicWidthMeters: sourcePose.OrthographicWidthMeters);
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min)
            {
                return min;
            }

            if (value > max)
            {
                return max;
            }

            return value;
        }
    }
}
