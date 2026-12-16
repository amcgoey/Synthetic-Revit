using System;
using NUnit.Framework;
using Synthetic.Platform.Geolocation;
using SyntheticTests.Helpers;

namespace SyntheticTests.Platform.Geolocation
{
    [TestFixture]
    [UnitTest]
    public class Egm96GeoidGridTests
    {
        [TestCase(90.0, 0.0, 13.61, 0.05, TestName = "GetUndulationMeters_NorthPole_MatchesNga")]
        [TestCase(-90.0, 0.0, -29.53, 0.05, TestName = "GetUndulationMeters_SouthPole_MatchesNga")]
        [TestCase(64.1466, -21.9426, 66.41, 0.05, TestName = "GetUndulationMeters_Iceland_MatchesNga")]
        [TestCase(51.5074, -0.1278, 45.97, 0.05, TestName = "GetUndulationMeters_London_MatchesNga")]
        [TestCase(8.0, 77.5, -98.51, 0.05, TestName = "GetUndulationMeters_India_MatchesNga")]
        [TestCase(35.6762, 139.6503, 36.92, 0.05, TestName = "GetUndulationMeters_Tokyo_MatchesNga")]
        [TestCase(38.6286, -76.154, -35.89, 0.05, TestName = "GetUndulationMeters_NgaMaryland_MatchesNga")]
        public void GetUndulationMeters_NgaCheckpoints_WithinTolerance(
            double lat,
            double lon,
            double expectedMeters,
            double toleranceMeters)
        {
            double actual = Egm96GeoidGrid.GetUndulationMeters(lat, lon);
            Assert.AreEqual(expectedMeters, actual, toleranceMeters);
        }

        [Test]
        public void GetUndulationMeters_AntimeridianWrapAround_IsContinuousAcrossPlusMinus180And360()
        {
            double atNeg180 = Egm96GeoidGrid.GetUndulationMeters(0.0, -180.0);
            double atPos180 = Egm96GeoidGrid.GetUndulationMeters(0.0, 180.0);
            double atPos540 = Egm96GeoidGrid.GetUndulationMeters(0.0, 540.0);
            double atZero = Egm96GeoidGrid.GetUndulationMeters(0.0, 0.0);
            double at360 = Egm96GeoidGrid.GetUndulationMeters(0.0, 360.0);

            Assert.AreEqual(atPos180, atNeg180, 1e-9);
            Assert.AreEqual(atPos180, atPos540, 1e-9);
            Assert.AreEqual(atZero, at360, 1e-9);
        }

        [Test]
        public void GetUndulationMeters_PoleClamping_ClampsOutOfRangeLatitudes()
        {
            double northPole = Egm96GeoidGrid.GetUndulationMeters(90.0, 45.0);
            double overNorth = Egm96GeoidGrid.GetUndulationMeters(95.0, 45.0);
            double southPole = Egm96GeoidGrid.GetUndulationMeters(-90.0, 45.0);
            double underSouth = Egm96GeoidGrid.GetUndulationMeters(-95.0, 45.0);

            Assert.AreEqual(northPole, overNorth, 1e-9);
            Assert.AreEqual(southPole, underSouth, 1e-9);
        }

        [Test]
        public void GetUndulationMeters_NaNOrInfinity_ReturnsZeroSafely()
        {
            Assert.AreEqual(0.0, Egm96GeoidGrid.GetUndulationMeters(double.NaN, 0.0));
            Assert.AreEqual(0.0, Egm96GeoidGrid.GetUndulationMeters(0.0, double.NaN));
            Assert.AreEqual(0.0, Egm96GeoidGrid.GetUndulationMeters(double.PositiveInfinity, 0.0));
            Assert.AreEqual(0.0, Egm96GeoidGrid.GetUndulationMeters(0.0, double.NegativeInfinity));
        }
    }
}
