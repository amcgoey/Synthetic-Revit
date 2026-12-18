using System;
using NUnit.Framework;
using Synthetic.Platform.Camera;
using Synthetic.Platform.Geolocation;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Camera
{
    [TestFixture]
    [UnitTest]
    public class CameraFovMathTests
    {
        [Test]
        public void HfovAndVfov_ConvertAccuratelyAcrossLandscapeAndPortraitAspectRatios()
        {
            // Independent literal: 90 deg HFOV at 2:1 aspect -> tan(vfov/2) = 0.5 -> vfov = 53.13010235415598 deg
            double vfovAtTwoToOne = CameraFovMath.HfovToVfovDegrees(90.0, 2.0);
            Assert.AreEqual(53.13010235415598, vfovAtTwoToOne, 1e-9);
            Assert.AreEqual(90.0, CameraFovMath.VfovToHfovDegrees(vfovAtTwoToOne, 2.0), 1e-9);

            // Landscape 16:9
            double landscapeAspect = 16.0 / 9.0;
            double vfovLandscape = CameraFovMath.HfovToVfovDegrees(70.0, landscapeAspect);
            Assert.Less(vfovLandscape, 70.0);
            Assert.AreEqual(70.0, CameraFovMath.VfovToHfovDegrees(vfovLandscape, landscapeAspect), 1e-9);

            // Portrait 9:16
            double portraitAspect = 9.0 / 16.0;
            double vfovPortrait = CameraFovMath.HfovToVfovDegrees(70.0, portraitAspect);
            Assert.Greater(vfovPortrait, 70.0);
            Assert.AreEqual(70.0, CameraFovMath.VfovToHfovDegrees(vfovPortrait, portraitAspect), 1e-9);
        }

        [Test]
        public void ComputeCesiumFovDegrees_SelectsMaxAxisAcrossModesAndAspectRatiosAndClamps()
        {
            double landscape = 16.0 / 9.0;
            double portrait = 9.0 / 16.0;

            // Landscape (aspect >= 1): Cesium fov is horizontal
            Assert.AreEqual(
                70.0,
                CameraFovMath.ComputeCesiumFovDegrees(70.0, 42.0, CameraFovMode.Hfov, landscape),
                1e-9);
            Assert.AreEqual(
                CameraFovMath.VfovToHfovDegrees(42.0, landscape),
                CameraFovMath.ComputeCesiumFovDegrees(70.0, 42.0, CameraFovMode.Vfov, landscape),
                1e-9);

            // Portrait (aspect < 1): Cesium fov is vertical
            Assert.AreEqual(
                CameraFovMath.HfovToVfovDegrees(70.0, portrait),
                CameraFovMath.ComputeCesiumFovDegrees(70.0, 42.0, CameraFovMode.Hfov, portrait),
                1e-9);
            Assert.AreEqual(
                42.0,
                CameraFovMath.ComputeCesiumFovDegrees(70.0, 42.0, CameraFovMode.Vfov, portrait),
                1e-9);

            // Clamped to [5, 170]
            Assert.AreEqual(5.0, CameraFovMath.ComputeCesiumFovDegrees(1.0, 1.0, CameraFovMode.Hfov, landscape), 1e-9);
            Assert.AreEqual(170.0, CameraFovMath.ComputeCesiumFovDegrees(179.0, 179.0, CameraFovMode.Hfov, landscape), 1e-9);
        }

        [Test]
        public void ClampingHelpers_EnforceBoundsAndSafeDefaults()
        {
            Assert.AreEqual(70.0, CameraFovMath.DefaultHfovDegrees, 1e-12);
            Assert.AreEqual(10.0, CameraFovMath.ClampHfovDegrees(2.0), 1e-12);
            Assert.AreEqual(140.0, CameraFovMath.ClampHfovDegrees(165.0), 1e-12);
            Assert.AreEqual(70.0, CameraFovMath.ClampHfovDegrees(double.NaN), 1e-12);

            double fortyFiveRad = Math.PI / 4.0;
            Assert.AreEqual(-fortyFiveRad, CameraFovMath.ClampVerticalShiftRad(-1.2), 1e-12);
            Assert.AreEqual(fortyFiveRad, CameraFovMath.ClampVerticalShiftRad(1.2), 1e-12);
            Assert.AreEqual(0.0, CameraFovMath.ClampVerticalShiftRad(double.PositiveInfinity), 1e-12);

            Assert.AreEqual(1.0, CameraFovMath.ClampOrthoWidthMeters(0.25), 1e-12);
            Assert.AreEqual(50000.0, CameraFovMath.ClampOrthoWidthMeters(999999.0), 1e-12);
            Assert.AreEqual(50.0, CameraFovMath.ClampOrthoWidthMeters(double.NaN), 1e-12);
        }

        [Test]
        public void ComputeHeadingAndPitch_HandlesCardinalDirectionsAndNadirZenithFallbacks()
        {
            // North = 0, East = pi/2, South = pi, West = 3*pi/2
            CameraFovMath.ComputeHeadingAndPitch(new EnuDirection(0.0, 1.0, 0.0), new EnuDirection(0.0, 0.0, 1.0), out double hNorth, out double pNorth);
            Assert.AreEqual(0.0, hNorth, 1e-9);
            Assert.AreEqual(0.0, pNorth, 1e-9);

            CameraFovMath.ComputeHeadingAndPitch(new EnuDirection(1.0, 0.0, 0.0), new EnuDirection(0.0, 0.0, 1.0), out double hEast, out double pEast);
            Assert.AreEqual(Math.PI / 2.0, hEast, 1e-9);
            Assert.AreEqual(0.0, pEast, 1e-9);

            CameraFovMath.ComputeHeadingAndPitch(new EnuDirection(-1.0, 0.0, 0.0), new EnuDirection(0.0, 0.0, 1.0), out double hWest, out double pWest);
            Assert.AreEqual(1.5 * Math.PI, hWest, 1e-9);
            Assert.AreEqual(0.0, pWest, 1e-9);

            // Nadir (0, 0, -1) with Up = (1, 0, 0) -> headingRad = pi/2, pitchRad = -pi/2
            CameraFovMath.ComputeHeadingAndPitch(new EnuDirection(0.0, 0.0, -1.0), new EnuDirection(1.0, 0.0, 0.0), out double hNadir, out double pNadir);
            Assert.AreEqual(Math.PI / 2.0, hNadir, 1e-9);
            Assert.AreEqual(-Math.PI / 2.0, pNadir, 1e-9);

            // Zenith (0, 0, +1) with Up = (-1, 0, 0) -> -up = (+1, 0, 0) -> headingRad = pi/2, pitchRad = +pi/2
            CameraFovMath.ComputeHeadingAndPitch(new EnuDirection(0.0, 0.0, 1.0), new EnuDirection(-1.0, 0.0, 0.0), out double hZenith, out double pZenith);
            Assert.AreEqual(Math.PI / 2.0, hZenith, 1e-9);
            Assert.AreEqual(Math.PI / 2.0, pZenith, 1e-9);
        }

        [Test]
        public void ResolveProbedCameraMetrics_ComputesValidAnglesAndAppliesSafeFallbacks()
        {
            // Valid perspective CameraInfo: HorizontalExtent = 20 ft, VerticalExtent = 10 ft, TargetDistance = 10 ft
            // -> HFOV = 2 * atan(10 / 10) = 90 deg, VFOV = 2 * atan(5 / 10) = 53.13010235415598 deg
            ProbedCameraMetrics validPerspective = CameraFovMath.ResolveProbedCameraMetrics(
                viewIsPerspective: true,
                hasCameraInfo: true,
                cameraInfoIsPerspective: true,
                horizontalExtentFeet: 20.0,
                verticalExtentFeet: 10.0,
                targetDistanceFeet: 10.0,
                hasActiveCropBox: true,
                cropBoxWidthFeet: 16.0,
                cropBoxHeightFeet: 9.0);

            Assert.IsFalse(validPerspective.UsedFovFallback);
            Assert.AreEqual(90.0, validPerspective.HfovDegrees, 1e-9);
            Assert.AreEqual(53.13010235415598, validPerspective.VfovDegrees, 1e-9);

            // Null CameraInfo with active 16:9 crop -> 70 deg HFOV + derived VFOV
            ProbedCameraMetrics nullCameraInfoWithCrop = CameraFovMath.ResolveProbedCameraMetrics(
                viewIsPerspective: true,
                hasCameraInfo: false,
                cameraInfoIsPerspective: false,
                horizontalExtentFeet: 0.0,
                verticalExtentFeet: 0.0,
                targetDistanceFeet: 0.0,
                hasActiveCropBox: true,
                cropBoxWidthFeet: 16.0,
                cropBoxHeightFeet: 9.0);

            Assert.IsTrue(nullCameraInfoWithCrop.UsedFovFallback);
            Assert.AreEqual(70.0, nullCameraInfoWithCrop.HfovDegrees, 1e-9);
            Assert.AreEqual(CameraFovMath.HfovToVfovDegrees(70.0, 16.0 / 9.0), nullCameraInfoWithCrop.VfovDegrees, 1e-9);

            // TargetDistance <= 1e-6 without active crop -> 70 deg HFOV, 45 deg VFOV
            ProbedCameraMetrics tinyTargetDistance = CameraFovMath.ResolveProbedCameraMetrics(
                viewIsPerspective: true,
                hasCameraInfo: true,
                cameraInfoIsPerspective: true,
                horizontalExtentFeet: 20.0,
                verticalExtentFeet: 10.0,
                targetDistanceFeet: 1e-7,
                hasActiveCropBox: false,
                cropBoxWidthFeet: 0.0,
                cropBoxHeightFeet: 0.0);

            Assert.IsTrue(tinyTargetDistance.UsedFovFallback);
            Assert.AreEqual(70.0, tinyTargetDistance.HfovDegrees, 1e-9);
            Assert.AreEqual(45.0, tinyTargetDistance.VfovDegrees, 1e-9);

            // Orthographic with active CropBox X-width = 100 ft -> 30.48 m
            ProbedCameraMetrics croppedOrtho = CameraFovMath.ResolveProbedCameraMetrics(
                viewIsPerspective: false,
                hasCameraInfo: false,
                cameraInfoIsPerspective: false,
                horizontalExtentFeet: 0.0,
                verticalExtentFeet: 0.0,
                targetDistanceFeet: 0.0,
                hasActiveCropBox: true,
                cropBoxWidthFeet: 100.0,
                cropBoxHeightFeet: 50.0);

            Assert.AreEqual(30.48, croppedOrtho.OrthoWidthMeters, 1e-9);

            // Orthographic uncropped -> 50.0 m default
            ProbedCameraMetrics uncroppedOrtho = CameraFovMath.ResolveProbedCameraMetrics(
                viewIsPerspective: false,
                hasCameraInfo: false,
                cameraInfoIsPerspective: false,
                horizontalExtentFeet: 0.0,
                verticalExtentFeet: 0.0,
                targetDistanceFeet: 0.0,
                hasActiveCropBox: false,
                cropBoxWidthFeet: 100.0,
                cropBoxHeightFeet: 50.0);

            Assert.AreEqual(50.0, uncroppedOrtho.OrthoWidthMeters, 1e-9);
        }

        [Test]
        public void SymmetricCropBoundsAndTwoPointShift_RoundTripDeterministically()
        {
            SymmetricCropBoundsFeet bounds = CameraFovMath.ComputeSymmetricPerspectiveCropBounds(90.0, 53.13010235415598);
            Assert.AreEqual(-0.1, bounds.MinXFeet, 1e-9);
            Assert.AreEqual(0.1, bounds.MaxXFeet, 1e-9);
            Assert.AreEqual(-0.05, bounds.MinYFeet, 1e-9);
            Assert.AreEqual(0.05, bounds.MaxYFeet, 1e-9);
            Assert.AreEqual(-5000.0, bounds.MinZFeet, 1e-9);
            Assert.AreEqual(-0.1, bounds.MaxZFeet, 1e-9);

            double pitchRad = 20.0 * Math.PI / 180.0;
            var horizDir = new EnuDirection(0.6, 0.8, 0.0);
            CameraFovMath.ReconstructForwardUpFromTwoPoint(horizDir, pitchRad, out EnuDirection fwd, out EnuDirection up);
            Assert.AreEqual(Math.Sin(pitchRad), fwd.Up, 1e-9);
            Assert.AreEqual(0.0, fwd.Dot(up), 1e-9);
            Assert.AreEqual(1.0, fwd.Length, 1e-9);
            Assert.AreEqual(1.0, up.Length, 1e-9);
        }

        [Test]
        public void IsDefault3DViewName_RecognizesStandardAndWorksharedDefault3DNames()
        {
            Assert.IsTrue(RevitCameraViewInfo.IsDefault3DViewName("{3D}"));
            Assert.IsTrue(RevitCameraViewInfo.IsDefault3DViewName("{3D - amcgoey}"));
            Assert.IsFalse(RevitCameraViewInfo.IsDefault3DViewName("3D View 1"));
            Assert.IsFalse(RevitCameraViewInfo.IsDefault3DViewName("{3D"));
            Assert.IsFalse(RevitCameraViewInfo.IsDefault3DViewName(null));
        }

        [Test]
        public void BuildPoseFromRevitOrientation_NormalizesVectorsAndPreservesPositionAndShift()
        {
            var pos = new EnuPointMeters(12.5, -4.25, 18.0);
            CameraPoseEnu pose = CameraFovMath.BuildPoseFromRevitOrientation(
                pos,
                new EnuDirection(0.0, 2.0, 0.0),
                new EnuDirection(0.0, 0.0, 3.0),
                orthographicWidthMeters: 42.0,
                verticalShiftRad: 0.25);

            Assert.AreEqual(pos, pose.PositionEnu);
            Assert.AreEqual(1.0, pose.ForwardEnu.Length, 1e-9);
            Assert.AreEqual(1.0, pose.UpEnu.Length, 1e-9);
            Assert.AreEqual(0.0, pose.HeadingRad, 1e-9);
            Assert.AreEqual(0.0, pose.PitchRad, 1e-9);
            Assert.AreEqual(0.25, pose.VerticalShiftRad, 1e-9);
            Assert.AreEqual(42.0, pose.OrthographicWidthMeters, 1e-9);
        }

        [Test]
        public void ComputeTwoPointEntry_MapsPitch1To1ToVerticalShiftClamped45Deg_AndLevelsHorizonWithNadirZenithFallback()
        {
            // 1. Pitched down 20 deg looking Northeast (heading = 45 deg)
            double pitch20Rad = -20.0 * Math.PI / 180.0;
            double heading45Rad = 45.0 * Math.PI / 180.0;
            var fwdDown20 = new EnuDirection(
                Math.Cos(pitch20Rad) * Math.Sin(heading45Rad),
                Math.Cos(pitch20Rad) * Math.Cos(heading45Rad),
                Math.Sin(pitch20Rad));
            var upDown20 = new EnuDirection(
                -Math.Sin(pitch20Rad) * Math.Sin(heading45Rad),
                -Math.Sin(pitch20Rad) * Math.Cos(heading45Rad),
                Math.Cos(pitch20Rad));

            TwoPointEntryResult entry20 = CameraFovMath.ComputeTwoPointEntry(fwdDown20, upDown20);
            Assert.AreEqual(pitch20Rad, entry20.VerticalShiftRad, 1e-9);
            Assert.AreEqual(heading45Rad, entry20.HeadingRad, 1e-9);
            Assert.AreEqual(0.0, entry20.HorizontalForwardEnu.Up, 1e-12);
            Assert.AreEqual(Math.Sin(heading45Rad), entry20.HorizontalForwardEnu.East, 1e-9);
            Assert.AreEqual(Math.Cos(heading45Rad), entry20.HorizontalForwardEnu.North, 1e-9);
            Assert.AreEqual(0.0, entry20.UpEnu.East, 1e-12);
            Assert.AreEqual(0.0, entry20.UpEnu.North, 1e-12);
            Assert.AreEqual(1.0, entry20.UpEnu.Up, 1e-12);

            // Round-trip back via ReconstructForwardUpFromTwoPoint recovers exact 3D forward vector
            CameraFovMath.ReconstructForwardUpFromTwoPoint(
                entry20.HorizontalForwardEnu,
                entry20.VerticalShiftRad,
                out EnuDirection roundTrippedFwd,
                out _);
            Assert.AreEqual(fwdDown20.East, roundTrippedFwd.East, 1e-9);
            Assert.AreEqual(fwdDown20.North, roundTrippedFwd.North, 1e-9);
            Assert.AreEqual(fwdDown20.Up, roundTrippedFwd.Up, 1e-9);

            // 2. Steep upward pitch +65 deg clamps verticalShiftRad to +pi/4 while leveling horizon
            double pitch65Rad = 65.0 * Math.PI / 180.0;
            var fwdUp65 = new EnuDirection(0.0, Math.Cos(pitch65Rad), Math.Sin(pitch65Rad));
            TwoPointEntryResult entry65 = CameraFovMath.ComputeTwoPointEntry(fwdUp65, new EnuDirection(0.0, -Math.Sin(pitch65Rad), Math.Cos(pitch65Rad)));
            Assert.AreEqual(Math.PI / 4.0, entry65.VerticalShiftRad, 1e-9);
            Assert.AreEqual(0.0, entry65.HorizontalForwardEnu.Up, 1e-12);
            Assert.AreEqual(1.0, entry65.HorizontalForwardEnu.North, 1e-9);

            // 3. Nadir (0, 0, -1) with Up = (1, 0, 0) -> heading = pi/2 (East), horizontal forward = (1, 0, 0), shift = -pi/4
            TwoPointEntryResult entryNadir = CameraFovMath.ComputeTwoPointEntry(
                new EnuDirection(0.0, 0.0, -1.0),
                new EnuDirection(1.0, 0.0, 0.0));
            Assert.AreEqual(Math.PI / 2.0, entryNadir.HeadingRad, 1e-9);
            Assert.AreEqual(-Math.PI / 4.0, entryNadir.VerticalShiftRad, 1e-9);
            Assert.AreEqual(1.0, entryNadir.HorizontalForwardEnu.East, 1e-9);
            Assert.AreEqual(0.0, entryNadir.HorizontalForwardEnu.North, 1e-9);
            Assert.AreEqual(0.0, entryNadir.HorizontalForwardEnu.Up, 1e-12);

            // 4. Zenith (0, 0, +1) with Up = (-1, 0, 0) -> -Up = (+1, 0, 0) -> heading = pi/2 (East), shift = +pi/4
            TwoPointEntryResult entryZenith = CameraFovMath.ComputeTwoPointEntry(
                new EnuDirection(0.0, 0.0, 1.0),
                new EnuDirection(-1.0, 0.0, 0.0));
            Assert.AreEqual(Math.PI / 2.0, entryZenith.HeadingRad, 1e-9);
            Assert.AreEqual(Math.PI / 4.0, entryZenith.VerticalShiftRad, 1e-9);
            Assert.AreEqual(1.0, entryZenith.HorizontalForwardEnu.East, 1e-9);
            Assert.AreEqual(0.0, entryZenith.HorizontalForwardEnu.North, 1e-9);
            Assert.AreEqual(0.0, entryZenith.HorizontalForwardEnu.Up, 1e-12);
        }

        [Test]
        public void ReconstructForwardUpFromTwoPoint_PreservesUneditedExtremePitchBeyond45Deg_AndHonorsEditedShift()
        {
            var horizNorth = new EnuDirection(0.0, 1.0, 0.0);
            double originalDown60Rad = -60.0 * Math.PI / 180.0;
            double clampedMinus45Rad = -Math.PI / 4.0;

            // Unedited shift still at -45 deg boundary preserves original -60 deg pitch
            CameraFovMath.ReconstructForwardUpFromTwoPoint(
                horizNorth,
                clampedMinus45Rad,
                originalDown60Rad,
                out EnuDirection preservedFwd,
                out EnuDirection preservedUp);
            Assert.AreEqual(Math.Sin(originalDown60Rad), preservedFwd.Up, 1e-9);
            Assert.AreEqual(Math.Cos(originalDown60Rad), preservedFwd.North, 1e-9);
            Assert.AreEqual(0.0, preservedFwd.Dot(preservedUp), 1e-9);
            Assert.AreEqual(1.0, preservedFwd.Length, 1e-9);
            Assert.AreEqual(1.0, preservedUp.Length, 1e-9);

            // Edited shift moved away from boundary (-25 deg) uses the edited shift instead of -60 deg
            double editedDown25Rad = -25.0 * Math.PI / 180.0;
            CameraFovMath.ReconstructForwardUpFromTwoPoint(
                horizNorth,
                editedDown25Rad,
                originalDown60Rad,
                out EnuDirection editedFwd,
                out EnuDirection editedUp);
            Assert.AreEqual(Math.Sin(editedDown25Rad), editedFwd.Up, 1e-9);
            Assert.AreEqual(0.0, editedFwd.Dot(editedUp), 1e-9);

            // Opposite sign boundary (+45 deg when original was -60 deg) uses +45 deg
            CameraFovMath.ReconstructForwardUpFromTwoPoint(
                horizNorth,
                Math.PI / 4.0,
                originalDown60Rad,
                out EnuDirection flippedFwd,
                out _);
            Assert.AreEqual(Math.Sin(Math.PI / 4.0), flippedFwd.Up, 1e-9);
        }

        [Test]
        public void ComputePerspectiveWriteBackCropBounds_AppliesNearPlaneFarPreservationAndAspectRules()
        {
            // SyncRevitVfov = false with existing 4:3 cropped view and farFt = 2500
            SymmetricCropBoundsFeet hfovCropped = CameraFovMath.ComputePerspectiveWriteBackCropBounds(
                activeHfovDegrees: 90.0,
                activeVfovDegrees: 50.0,
                syncRevitVfov: false,
                hasExistingCropBox: true,
                existingCropWidthFeet: 4.0,
                existingCropHeightFeet: 3.0,
                existingCropMinZFeet: -2500.0);

            Assert.AreEqual(-0.1, hfovCropped.MaxZFeet, 1e-9);
            Assert.AreEqual(-2500.0, hfovCropped.MinZFeet, 1e-9);
            // HFOV = 90 deg at nearFt = 0.1 -> halfW = 0.1 * tan(45 deg) = 0.1
            Assert.AreEqual(-0.1, hfovCropped.MinXFeet, 1e-9);
            Assert.AreEqual(0.1, hfovCropped.MaxXFeet, 1e-9);
            // 4:3 aspect preserved -> halfH = 0.1 / (4/3) = 0.075
            Assert.AreEqual(-0.075, hfovCropped.MinYFeet, 1e-9);
            Assert.AreEqual(0.075, hfovCropped.MaxYFeet, 1e-9);

            // SyncRevitVfov = true with existing 4:3 cropped view and VFOV = 90 deg -> halfH = 0.1, halfW = 0.1 * (4/3)
            SymmetricCropBoundsFeet vfovCropped = CameraFovMath.ComputePerspectiveWriteBackCropBounds(
                activeHfovDegrees: 70.0,
                activeVfovDegrees: 90.0,
                syncRevitVfov: true,
                hasExistingCropBox: true,
                existingCropWidthFeet: 4.0,
                existingCropHeightFeet: 3.0,
                existingCropMinZFeet: -1800.0);

            Assert.AreEqual(-0.1, vfovCropped.MaxZFeet, 1e-9);
            Assert.AreEqual(-1800.0, vfovCropped.MinZFeet, 1e-9);
            Assert.AreEqual(-0.1, vfovCropped.MinYFeet, 1e-9);
            Assert.AreEqual(0.1, vfovCropped.MaxYFeet, 1e-9);
            Assert.AreEqual(-(0.1 * 4.0 / 3.0), vfovCropped.MinXFeet, 1e-9);
            Assert.AreEqual(0.1 * 4.0 / 3.0, vfovCropped.MaxXFeet, 1e-9);

            // Uncropped perspective uses active HFOV/VFOV directly and default farFt = 5000.0
            SymmetricCropBoundsFeet uncropped = CameraFovMath.ComputePerspectiveWriteBackCropBounds(
                activeHfovDegrees: 90.0,
                activeVfovDegrees: 53.13010235415598,
                syncRevitVfov: false,
                hasExistingCropBox: false,
                existingCropWidthFeet: 0.0,
                existingCropHeightFeet: 0.0,
                existingCropMinZFeet: 0.0);

            Assert.AreEqual(-0.1, uncropped.MaxZFeet, 1e-9);
            Assert.AreEqual(-5000.0, uncropped.MinZFeet, 1e-9);
            Assert.AreEqual(-0.1, uncropped.MinXFeet, 1e-9);
            Assert.AreEqual(0.1, uncropped.MaxXFeet, 1e-9);
            Assert.AreEqual(-0.05, uncropped.MinYFeet, 1e-9);
            Assert.AreEqual(0.05, uncropped.MaxYFeet, 1e-9);
        }

        [Test]
        public void ComputeScaledOrthographicCropBounds_ScalesWidthAroundCenterAndNeverAppliesNearPlaneZ()
        {
            // Existing crop centered at (10, -5) with 2:1 aspect and Z in [-400, 250]
            // Target width = 30.48 m = 100 ft -> halfW = 50 ft, halfH = 25 ft
            SymmetricCropBoundsFeet scaled = CameraFovMath.ComputeScaledOrthographicCropBounds(
                orthoWidthMeters: 30.48,
                existingMinXFeet: -10.0,
                existingMinYFeet: -15.0,
                existingMinZFeet: -400.0,
                existingMaxXFeet: 30.0,
                existingMaxYFeet: 5.0,
                existingMaxZFeet: 250.0);

            Assert.AreEqual(-40.0, scaled.MinXFeet, 1e-9);
            Assert.AreEqual(60.0, scaled.MaxXFeet, 1e-9);
            Assert.AreEqual(-30.0, scaled.MinYFeet, 1e-9);
            Assert.AreEqual(20.0, scaled.MaxYFeet, 1e-9);
            Assert.AreEqual(-400.0, scaled.MinZFeet, 1e-9);
            Assert.AreEqual(250.0, scaled.MaxZFeet, 1e-9);
        }

        [Test]
        public void OrthonormalizeForwardUp_ProducesUnitOrthogonalBasisEvenForSkewedOrParallelInputs()
        {
            CameraFovMath.OrthonormalizeForwardUp(
                new GeolocationVector3D(0.0, 2.0, 0.0),
                new GeolocationVector3D(0.0, 1.0, 3.0),
                out GeolocationVector3D unitFwd,
                out GeolocationVector3D unitUp);

            Assert.AreEqual(0.0, unitFwd.X, 1e-9);
            Assert.AreEqual(1.0, unitFwd.Y, 1e-9);
            Assert.AreEqual(0.0, unitFwd.Z, 1e-9);
            Assert.AreEqual(0.0, unitUp.X, 1e-9);
            Assert.AreEqual(0.0, unitUp.Y, 1e-9);
            Assert.AreEqual(1.0, unitUp.Z, 1e-9);
            Assert.AreEqual(0.0, unitFwd.Dot(unitUp), 1e-9);

            // Parallel fallback produces valid orthogonal unit vectors
            CameraFovMath.OrthonormalizeForwardUp(
                new GeolocationVector3D(0.0, 0.0, 1.0),
                new GeolocationVector3D(0.0, 0.0, 1.0),
                out GeolocationVector3D fallbackFwd,
                out GeolocationVector3D fallbackUp);
            Assert.AreEqual(1.0, Math.Sqrt(fallbackFwd.Dot(fallbackFwd)), 1e-9);
            Assert.AreEqual(1.0, Math.Sqrt(fallbackUp.Dot(fallbackUp)), 1e-9);
            Assert.AreEqual(0.0, fallbackFwd.Dot(fallbackUp), 1e-9);
        }

        [Test]
        public void IsProjectionCompatibleWithView_EnforcesImmutableRevitPerspectiveFlag()
        {
            Assert.IsTrue(CameraFovMath.IsProjectionCompatibleWithView(true, CameraProjectionMode.ThreePoint));
            Assert.IsTrue(CameraFovMath.IsProjectionCompatibleWithView(true, CameraProjectionMode.TwoPoint));
            Assert.IsFalse(CameraFovMath.IsProjectionCompatibleWithView(true, CameraProjectionMode.Orthographic));

            Assert.IsTrue(CameraFovMath.IsProjectionCompatibleWithView(false, CameraProjectionMode.Orthographic));
            Assert.IsFalse(CameraFovMath.IsProjectionCompatibleWithView(false, CameraProjectionMode.ThreePoint));
            Assert.IsFalse(CameraFovMath.IsProjectionCompatibleWithView(false, CameraProjectionMode.TwoPoint));
        }
    }
}
