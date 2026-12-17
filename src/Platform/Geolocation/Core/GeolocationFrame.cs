using System;
using System.Collections.Generic;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Immutable 3D Cartesian point value type (used for Revit Internal feet, Revit Shared feet, or ECEF meters).
    /// </summary>
    public readonly struct GeoPoint3D : IEquatable<GeoPoint3D>
    {
        public GeoPoint3D(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public bool Equals(GeoPoint3D other)
        {
            return X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        }

        public override bool Equals(object? obj) => obj is GeoPoint3D other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = (hash * 23) + X.GetHashCode();
                hash = (hash * 23) + Y.GetHashCode();
                hash = (hash * 23) + Z.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Immutable 3D local East-North-Up (ENU) coordinate in meters.
    /// </summary>
    public readonly struct EnuPointMeters : IEquatable<EnuPointMeters>
    {
        public EnuPointMeters(double eastMeters, double northMeters, double upMeters)
        {
            EastMeters = eastMeters;
            NorthMeters = northMeters;
            UpMeters = upMeters;
        }

        public double EastMeters { get; }
        public double NorthMeters { get; }
        public double UpMeters { get; }

        public bool Equals(EnuPointMeters other)
        {
            return EastMeters.Equals(other.EastMeters)
                && NorthMeters.Equals(other.NorthMeters)
                && UpMeters.Equals(other.UpMeters);
        }

        public override bool Equals(object? obj) => obj is EnuPointMeters other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = (hash * 23) + EastMeters.GetHashCode();
                hash = (hash * 23) + NorthMeters.GetHashCode();
                hash = (hash * 23) + UpMeters.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Immutable 3D unitless direction vector in local East-North-Up (ENU) coordinates.
    /// </summary>
    public readonly struct EnuDirection : IEquatable<EnuDirection>
    {
        public EnuDirection(double east, double north, double up)
        {
            East = east;
            North = north;
            Up = up;
        }

        public double East { get; }
        public double North { get; }
        public double Up { get; }

        public double Length => Math.Sqrt((East * East) + (North * North) + (Up * Up));

        public double Dot(EnuDirection other) =>
            (East * other.East) + (North * other.North) + (Up * other.Up);

        public EnuDirection Cross(EnuDirection other) =>
            new EnuDirection(
                (North * other.Up) - (Up * other.North),
                (Up * other.East) - (East * other.Up),
                (East * other.North) - (North * other.East));

        public EnuDirection Normalized()
        {
            double len = Length;
            if (len <= 1e-12 || double.IsNaN(len) || double.IsInfinity(len))
            {
                return new EnuDirection(0.0, 1.0, 0.0);
            }

            return new EnuDirection(East / len, North / len, Up / len);
        }

        public bool Equals(EnuDirection other)
        {
            return East.Equals(other.East)
                && North.Equals(other.North)
                && Up.Equals(other.Up);
        }

        public override bool Equals(object? obj) => obj is EnuDirection other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = (hash * 23) + East.GetHashCode();
                hash = (hash * 23) + North.GetHashCode();
                hash = (hash * 23) + Up.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Immutable WGS84 geodetic coordinate with ellipsoidal height, orthometric ASL elevation, and EGM96 undulation.
    /// </summary>
    public readonly struct Wgs84Coordinate : IEquatable<Wgs84Coordinate>
    {
        public Wgs84Coordinate(
            double latitudeDegrees,
            double longitudeDegrees,
            double ellipsoidHeightMeters,
            double orthometricAslMeters,
            double geoidUndulationMeters)
        {
            LatitudeDegrees = latitudeDegrees;
            LongitudeDegrees = longitudeDegrees;
            EllipsoidHeightMeters = ellipsoidHeightMeters;
            OrthometricAslMeters = orthometricAslMeters;
            GeoidUndulationMeters = geoidUndulationMeters;
        }

        public double LatitudeDegrees { get; }
        public double LongitudeDegrees { get; }
        public double EllipsoidHeightMeters { get; }
        public double OrthometricAslMeters { get; }
        public double GeoidUndulationMeters { get; }

        public bool Equals(Wgs84Coordinate other)
        {
            return LatitudeDegrees.Equals(other.LatitudeDegrees)
                && LongitudeDegrees.Equals(other.LongitudeDegrees)
                && EllipsoidHeightMeters.Equals(other.EllipsoidHeightMeters)
                && OrthometricAslMeters.Equals(other.OrthometricAslMeters)
                && GeoidUndulationMeters.Equals(other.GeoidUndulationMeters);
        }

        public override bool Equals(object? obj) => obj is Wgs84Coordinate other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = (hash * 23) + LatitudeDegrees.GetHashCode();
                hash = (hash * 23) + LongitudeDegrees.GetHashCode();
                hash = (hash * 23) + EllipsoidHeightMeters.GetHashCode();
                hash = (hash * 23) + OrthometricAslMeters.GetHashCode();
                hash = (hash * 23) + GeoidUndulationMeters.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Represents a closed lot boundary polygon projected into local ENU meters.
    /// </summary>
    public sealed class ProjectedLotBoundary
    {
        public ProjectedLotBoundary(string id, string name, IReadOnlyList<EnuPointMeters> vertices, bool isEnabled = true)
        {
            Id = id;
            Name = name;
            Vertices = vertices;
            IsEnabled = isEnabled;
        }

        public string Id { get; }
        public string Name { get; }
        public bool IsEnabled { get; }
        public IReadOnlyList<EnuPointMeters> Vertices { get; }
    }

    /// <summary>
    /// Deterministic, zero-network coordinate and vertical-datum math engine converting across
    /// Revit Internal coordinates, Revit Shared Coordinates, local ENU meters, orthometric ASL, and WGS84.
    /// </summary>
    public sealed class GeolocationFrame
    {
        /// <summary>
        /// Exact International Foot in meters (used by Revit internal and shared coordinates).
        /// </summary>
        public const double InternationalFootMeters = 0.3048;

        /// <summary>
        /// Exact US Survey Foot in meters (used by projected CRS / state-plane coordinates).
        /// </summary>
        public const double UsSurveyFootMeters = 1200.0 / 3937.0;

        private const double DegreesToRadians = Math.PI / 180.0;
        private const double RadiansToDegrees = 180.0 / Math.PI;

        // WGS84 ellipsoid constants
        private const double Wgs84SemiMajorAxisMeters = 6378137.0;
        private const double Wgs84Flattening = 1.0 / 298.257223563;
        private const double Wgs84EccentricitySq = Wgs84Flattening * (2.0 - Wgs84Flattening);
        private const double Wgs84SemiMinorAxisMeters = Wgs84SemiMajorAxisMeters * (1.0 - Wgs84Flattening);
        private const double Wgs84SecondEccentricitySq =
            ((Wgs84SemiMajorAxisMeters * Wgs84SemiMajorAxisMeters) - (Wgs84SemiMinorAxisMeters * Wgs84SemiMinorAxisMeters)) /
            (Wgs84SemiMinorAxisMeters * Wgs84SemiMinorAxisMeters);

        private readonly double _cosNativeTrueNorth;
        private readonly double _sinNativeTrueNorth;
        private readonly double _cosNetHeading;
        private readonly double _sinNetHeading;

        private readonly double _originEcefX;
        private readonly double _originEcefY;
        private readonly double _originEcefZ;

        private readonly double _eastX;
        private readonly double _eastY;
        private readonly double _eastZ;
        private readonly double _northX;
        private readonly double _northY;
        private readonly double _northZ;
        private readonly double _upX;
        private readonly double _upY;
        private readonly double _upZ;

        /// <summary>
        /// Initializes a new <see cref="GeolocationFrame"/> from a <see cref="GeolocationAnchor"/> and optional Revit site/CRS parameters.
        /// </summary>
        public GeolocationFrame(
            GeolocationAnchor anchor,
            double internalOriginSharedEastFeet = 0.0,
            double internalOriginSharedNorthFeet = 0.0,
            double internalOriginSharedElevationFeet = 0.0,
            double? nativeTrueNorthDegrees = null,
            double? gridConvergenceDegrees = null,
            double? headingOverrideDegrees = null)
        {
            if (anchor == null)
            {
                throw new ArgumentNullException(nameof(anchor));
            }

            OriginLatitudeDegrees = anchor.LatitudeDegrees;
            OriginLongitudeDegrees = anchor.LongitudeDegrees;
            AnchorSharedEastFeet = anchor.AnchorSharedEastFeet;
            AnchorSharedNorthFeet = anchor.AnchorSharedNorthFeet;

            InternalOriginSharedEastFeet = internalOriginSharedEastFeet;
            InternalOriginSharedNorthFeet = internalOriginSharedNorthFeet;
            InternalOriginSharedElevationFeet = internalOriginSharedElevationFeet;

            AnchorTrueNorthDegrees = anchor.TrueNorthAngleDegrees;
            NativeTrueNorthDegrees = nativeTrueNorthDegrees
                ?? anchor.NativeBaseline?.TrueNorthAngleDegrees
                ?? anchor.TrueNorthAngleDegrees;
            DeltaTrueNorthDegrees = AnchorTrueNorthDegrees - NativeTrueNorthDegrees;
            GridConvergenceDegrees = gridConvergenceDegrees ?? anchor.GridConvergenceDegrees ?? 0.0;
            HeadingOverrideDegrees = headingOverrideDegrees ?? anchor.HeadingOverrideDegrees ?? 0.0;
            NetHeadingOffsetDegrees = DeltaTrueNorthDegrees + GridConvergenceDegrees + HeadingOverrideDegrees;

            VerticalDatumMode = anchor.VerticalDatumMode;
            ReferenceLevelInternalZFeet = anchor.ReferenceLevelInternalZFeet;
            ReferenceLevelSharedZFeet = InternalOriginSharedElevationFeet + ReferenceLevelInternalZFeet;
            GroundElevationAslMeters = anchor.GroundElevationAslMeters;
            VerticalNudgeMeters = anchor.VerticalNudgeMeters;

            AnchorGeoidUndulationMeters = Egm96GeoidGrid.GetUndulationMeters(OriginLatitudeDegrees, OriginLongitudeDegrees);
            OriginOrthometricAslMeters = VerticalDatumMode == VerticalDatumMode.SurveyedAsl
                ? 0.0
                : GroundElevationAslMeters;
            OriginWgs84HeightMeters = OriginOrthometricAslMeters + AnchorGeoidUndulationMeters + VerticalNudgeMeters;

            double nativeRad = NativeTrueNorthDegrees * DegreesToRadians;
            _cosNativeTrueNorth = Math.Cos(nativeRad);
            _sinNativeTrueNorth = Math.Sin(nativeRad);

            double headingRad = NetHeadingOffsetDegrees * DegreesToRadians;
            _cosNetHeading = Math.Cos(headingRad);
            _sinNetHeading = Math.Sin(headingRad);

            GeoPoint3D originEcef = GeodeticToEcef(OriginLatitudeDegrees, OriginLongitudeDegrees, OriginWgs84HeightMeters);
            _originEcefX = originEcef.X;
            _originEcefY = originEcef.Y;
            _originEcefZ = originEcef.Z;

            double latRad = OriginLatitudeDegrees * DegreesToRadians;
            double lonRad = OriginLongitudeDegrees * DegreesToRadians;
            double sinLat = Math.Sin(latRad);
            double cosLat = Math.Cos(latRad);
            double sinLon = Math.Sin(lonRad);
            double cosLon = Math.Cos(lonRad);

            _eastX = -sinLon;
            _eastY = cosLon;
            _eastZ = 0.0;

            _northX = -sinLat * cosLon;
            _northY = -sinLat * sinLon;
            _northZ = cosLat;

            _upX = cosLat * cosLon;
            _upY = cosLat * sinLon;
            _upZ = sinLat;
        }

        public double OriginLatitudeDegrees { get; }
        public double OriginLongitudeDegrees { get; }
        public double AnchorSharedEastFeet { get; }
        public double AnchorSharedNorthFeet { get; }

        public double InternalOriginSharedEastFeet { get; }
        public double InternalOriginSharedNorthFeet { get; }
        public double InternalOriginSharedElevationFeet { get; }

        public double NativeTrueNorthDegrees { get; }
        public double AnchorTrueNorthDegrees { get; }
        public double DeltaTrueNorthDegrees { get; }
        public double GridConvergenceDegrees { get; }
        public double HeadingOverrideDegrees { get; }
        public double NetHeadingOffsetDegrees { get; }

        public VerticalDatumMode VerticalDatumMode { get; }
        public double ReferenceLevelInternalZFeet { get; }
        public double ReferenceLevelSharedZFeet { get; }
        public double GroundElevationAslMeters { get; }
        public double VerticalNudgeMeters { get; }

        public double AnchorGeoidUndulationMeters { get; }
        public double OriginOrthometricAslMeters { get; }
        public double OriginWgs84HeightMeters { get; }

        /// <summary>
        /// Converts International Feet (Revit standard) to meters.
        /// </summary>
        public static double InternationalFeetToMeters(double internationalFeet) =>
            internationalFeet * InternationalFootMeters;

        /// <summary>
        /// Converts meters to International Feet (Revit standard).
        /// </summary>
        public static double MetersToInternationalFeet(double meters) =>
            meters / InternationalFootMeters;

        /// <summary>
        /// Converts US Survey Feet (projected CRS standard) to meters.
        /// </summary>
        public static double UsSurveyFeetToMeters(double usSurveyFeet) =>
            usSurveyFeet * UsSurveyFootMeters;

        /// <summary>
        /// Converts meters to US Survey Feet (projected CRS standard).
        /// </summary>
        public static double MetersToUsSurveyFeet(double meters) =>
            meters / UsSurveyFootMeters;

        /// <summary>
        /// Converts US Survey Feet to International Feet.
        /// </summary>
        public static double UsSurveyFeetToInternationalFeet(double usSurveyFeet) =>
            usSurveyFeet * (UsSurveyFootMeters / InternationalFootMeters);

        /// <summary>
        /// Converts International Feet to US Survey Feet.
        /// </summary>
        public static double InternationalFeetToUsSurveyFeet(double internationalFeet) =>
            internationalFeet * (InternationalFootMeters / UsSurveyFootMeters);

        /// <summary>
        /// Converts a Revit Internal coordinate (feet) to Revit Shared Coordinates (feet).
        /// </summary>
        public GeoPoint3D RevitInternalToRevitShared(GeoPoint3D internalFeet)
        {
            double sharedEast = InternalOriginSharedEastFeet
                + (_cosNativeTrueNorth * internalFeet.X)
                - (_sinNativeTrueNorth * internalFeet.Y);
            double sharedNorth = InternalOriginSharedNorthFeet
                + (_sinNativeTrueNorth * internalFeet.X)
                + (_cosNativeTrueNorth * internalFeet.Y);
            double sharedElev = InternalOriginSharedElevationFeet + internalFeet.Z;

            return new GeoPoint3D(sharedEast, sharedNorth, sharedElev);
        }

        /// <summary>
        /// Converts a Revit Shared Coordinate (feet) to Revit Internal coordinates (feet).
        /// </summary>
        public GeoPoint3D RevitSharedToRevitInternal(GeoPoint3D sharedFeet)
        {
            double dEast = sharedFeet.X - InternalOriginSharedEastFeet;
            double dNorth = sharedFeet.Y - InternalOriginSharedNorthFeet;

            double internalX = (_cosNativeTrueNorth * dEast) + (_sinNativeTrueNorth * dNorth);
            double internalY = (-_sinNativeTrueNorth * dEast) + (_cosNativeTrueNorth * dNorth);
            double internalZ = sharedFeet.Z - InternalOriginSharedElevationFeet;

            return new GeoPoint3D(internalX, internalY, internalZ);
        }

        /// <summary>
        /// Converts a Revit Shared Coordinate (feet) to local ENU meters pivoted at the anchor.
        /// </summary>
        public EnuPointMeters RevitSharedToEnu(GeoPoint3D sharedFeet)
        {
            double dxMeters = (sharedFeet.X - AnchorSharedEastFeet) * InternationalFootMeters;
            double dyMeters = (sharedFeet.Y - AnchorSharedNorthFeet) * InternationalFootMeters;

            double eastMeters = (dxMeters * _cosNetHeading) + (dyMeters * _sinNetHeading);
            double northMeters = (-dxMeters * _sinNetHeading) + (dyMeters * _cosNetHeading);

            double upMeters = VerticalDatumMode == VerticalDatumMode.SurveyedAsl
                ? sharedFeet.Z * InternationalFootMeters
                : (sharedFeet.Z - ReferenceLevelSharedZFeet) * InternationalFootMeters;

            return new EnuPointMeters(eastMeters, northMeters, upMeters);
        }

        /// <summary>
        /// Converts local ENU meters to Revit Shared Coordinates (feet).
        /// </summary>
        public GeoPoint3D EnuToRevitShared(EnuPointMeters enuMeters)
        {
            double dxMeters = (enuMeters.EastMeters * _cosNetHeading) - (enuMeters.NorthMeters * _sinNetHeading);
            double dyMeters = (enuMeters.EastMeters * _sinNetHeading) + (enuMeters.NorthMeters * _cosNetHeading);

            double sharedEast = AnchorSharedEastFeet + (dxMeters / InternationalFootMeters);
            double sharedNorth = AnchorSharedNorthFeet + (dyMeters / InternationalFootMeters);

            double sharedElev = VerticalDatumMode == VerticalDatumMode.SurveyedAsl
                ? enuMeters.UpMeters / InternationalFootMeters
                : ReferenceLevelSharedZFeet + (enuMeters.UpMeters / InternationalFootMeters);

            return new GeoPoint3D(sharedEast, sharedNorth, sharedElev);
        }

        /// <summary>
        /// Converts a Revit Internal coordinate (feet) to local ENU meters.
        /// </summary>
        public EnuPointMeters RevitInternalToEnu(GeoPoint3D internalFeet) =>
            RevitSharedToEnu(RevitInternalToRevitShared(internalFeet));

        /// <summary>
        /// Converts local ENU meters to Revit Internal coordinates (feet).
        /// </summary>
        public GeoPoint3D EnuToRevitInternal(EnuPointMeters enuMeters) =>
            RevitSharedToRevitInternal(EnuToRevitShared(enuMeters));

        /// <summary>
        /// Converts a Revit Internal direction vector to a local ENU direction vector using pure rotation
        /// (no anchor, shared-origin, or vertical-datum translation and no unit scaling).
        /// </summary>
        public EnuDirection RevitInternalDirectionToEnu(double x, double y, double z)
        {
            double sharedEast = (_cosNativeTrueNorth * x) - (_sinNativeTrueNorth * y);
            double sharedNorth = (_sinNativeTrueNorth * x) + (_cosNativeTrueNorth * y);

            double east = (sharedEast * _cosNetHeading) + (sharedNorth * _sinNetHeading);
            double north = (-sharedEast * _sinNetHeading) + (sharedNorth * _cosNetHeading);

            return new EnuDirection(east, north, z);
        }

        /// <summary>
        /// Converts a local ENU direction vector to a Revit Internal direction vector using pure rotation
        /// (no anchor, shared-origin, or vertical-datum translation and no unit scaling).
        /// </summary>
        public GeolocationVector3D EnuDirectionToRevitInternal(double east, double north, double up)
        {
            double sharedEast = (east * _cosNetHeading) - (north * _sinNetHeading);
            double sharedNorth = (east * _sinNetHeading) + (north * _cosNetHeading);

            double internalX = (_cosNativeTrueNorth * sharedEast) + (_sinNativeTrueNorth * sharedNorth);
            double internalY = (-_sinNativeTrueNorth * sharedEast) + (_cosNativeTrueNorth * sharedNorth);

            return new GeolocationVector3D(internalX, internalY, up);
        }

        /// <summary>
        /// Converts a local ENU direction vector to a Revit Internal direction vector using pure rotation.
        /// </summary>
        public GeolocationVector3D EnuDirectionToRevitInternal(EnuDirection direction) =>
            EnuDirectionToRevitInternal(direction.East, direction.North, direction.Up);

        /// <summary>
        /// Converts local ENU meters to WGS84 Earth-Centered, Earth-Fixed (ECEF) meters.
        /// </summary>
        public GeoPoint3D EnuToEcef(EnuPointMeters enuMeters)
        {
            double x = _originEcefX
                + (enuMeters.EastMeters * _eastX)
                + (enuMeters.NorthMeters * _northX)
                + (enuMeters.UpMeters * _upX);
            double y = _originEcefY
                + (enuMeters.EastMeters * _eastY)
                + (enuMeters.NorthMeters * _northY)
                + (enuMeters.UpMeters * _upY);
            double z = _originEcefZ
                + (enuMeters.EastMeters * _eastZ)
                + (enuMeters.NorthMeters * _northZ)
                + (enuMeters.UpMeters * _upZ);

            return new GeoPoint3D(x, y, z);
        }

        /// <summary>
        /// Converts WGS84 ECEF meters to local ENU meters.
        /// </summary>
        public EnuPointMeters EcefToEnu(GeoPoint3D ecefMeters)
        {
            double dx = ecefMeters.X - _originEcefX;
            double dy = ecefMeters.Y - _originEcefY;
            double dz = ecefMeters.Z - _originEcefZ;

            double east = (dx * _eastX) + (dy * _eastY) + (dz * _eastZ);
            double north = (dx * _northX) + (dy * _northY) + (dz * _northZ);
            double up = (dx * _upX) + (dy * _upY) + (dz * _upZ);

            return new EnuPointMeters(east, north, up);
        }

        /// <summary>
        /// Converts local ENU meters to WGS84 geodetic coordinates with EGM96 orthometric ASL height.
        /// </summary>
        public Wgs84Coordinate EnuToWgs84(EnuPointMeters enuMeters)
        {
            GeoPoint3D ecef = EnuToEcef(enuMeters);
            EcefToGeodetic(ecef, out double latDeg, out double lonDeg, out double ellipsoidHeightMeters);
            double undulation = Egm96GeoidGrid.GetUndulationMeters(latDeg, lonDeg);
            double orthometricAsl = ellipsoidHeightMeters - undulation - VerticalNudgeMeters;

            return new Wgs84Coordinate(latDeg, lonDeg, ellipsoidHeightMeters, orthometricAsl, undulation);
        }

        /// <summary>
        /// Converts WGS84 geodetic coordinates (with ellipsoidal height) to local ENU meters.
        /// </summary>
        public EnuPointMeters Wgs84ToEnu(double latitudeDegrees, double longitudeDegrees, double ellipsoidHeightMeters)
        {
            GeoPoint3D ecef = GeodeticToEcef(latitudeDegrees, longitudeDegrees, ellipsoidHeightMeters);
            return EcefToEnu(ecef);
        }

        /// <summary>
        /// Builds a <see cref="Wgs84Coordinate"/> from latitude, longitude, and orthometric ASL elevation
        /// using the embedded EGM96 geoid undulation and this frame's <see cref="VerticalNudgeMeters"/>.
        /// </summary>
        public Wgs84Coordinate Wgs84FromAsl(double latitudeDegrees, double longitudeDegrees, double orthometricAslMeters)
        {
            double undulation = Egm96GeoidGrid.GetUndulationMeters(latitudeDegrees, longitudeDegrees);
            double ellipsoidHeight = orthometricAslMeters + undulation + VerticalNudgeMeters;
            return new Wgs84Coordinate(latitudeDegrees, longitudeDegrees, ellipsoidHeight, orthometricAslMeters, undulation);
        }

        /// <summary>
        /// Converts a Revit Internal coordinate (feet) directly to WGS84 geodetic coordinates.
        /// </summary>
        public Wgs84Coordinate RevitInternalToWgs84(GeoPoint3D internalFeet) =>
            EnuToWgs84(RevitInternalToEnu(internalFeet));

        /// <summary>
        /// Converts WGS84 geodetic coordinates directly to Revit Internal coordinates (feet).
        /// </summary>
        public GeoPoint3D Wgs84ToRevitInternal(double latitudeDegrees, double longitudeDegrees, double ellipsoidHeightMeters) =>
            EnuToRevitInternal(Wgs84ToEnu(latitudeDegrees, longitudeDegrees, ellipsoidHeightMeters));

        /// <summary>
        /// Converts a Revit Shared Coordinate (feet) directly to WGS84 geodetic coordinates.
        /// </summary>
        public Wgs84Coordinate RevitSharedToWgs84(GeoPoint3D sharedFeet) =>
            EnuToWgs84(RevitSharedToEnu(sharedFeet));

        /// <summary>
        /// Converts WGS84 geodetic coordinates directly to Revit Shared Coordinates (feet).
        /// </summary>
        public GeoPoint3D Wgs84ToRevitShared(double latitudeDegrees, double longitudeDegrees, double ellipsoidHeightMeters) =>
            EnuToRevitShared(Wgs84ToEnu(latitudeDegrees, longitudeDegrees, ellipsoidHeightMeters));

        /// <summary>
        /// Projects a single <see cref="LotBoundaryPolygon"/> from Revit Shared Coordinates into local ENU meters.
        /// </summary>
        public ProjectedLotBoundary ProjectLotBoundaryToEnu(LotBoundaryPolygon polygon, double? sharedElevationFeet = null)
        {
            if (polygon == null)
            {
                throw new ArgumentNullException(nameof(polygon));
            }

            double elevFeet = sharedElevationFeet ?? (VerticalDatumMode == VerticalDatumMode.SurveyedAsl ? 0.0 : ReferenceLevelSharedZFeet);
            IReadOnlyList<LotBoundaryVertex> sourceVertices = polygon.Vertices ?? Array.Empty<LotBoundaryVertex>();
            var projected = new EnuPointMeters[sourceVertices.Count];
            for (int i = 0; i < sourceVertices.Count; i++)
            {
                LotBoundaryVertex v = sourceVertices[i];
                projected[i] = RevitSharedToEnu(new GeoPoint3D(v.EastFeet, v.NorthFeet, elevFeet));
            }

            return new ProjectedLotBoundary(polygon.Id, polygon.Name, projected, polygon.IsEnabled);
        }

        /// <summary>
        /// Projects a collection of <see cref="LotBoundaryPolygon"/> instances into local ENU meters.
        /// </summary>
        public IReadOnlyList<ProjectedLotBoundary> ProjectLotBoundariesToEnu(
            IEnumerable<LotBoundaryPolygon> polygons,
            double? sharedElevationFeet = null)
        {
            if (polygons == null)
            {
                throw new ArgumentNullException(nameof(polygons));
            }

            var result = new List<ProjectedLotBoundary>();
            foreach (LotBoundaryPolygon polygon in polygons)
            {
                if (polygon != null)
                {
                    result.Add(ProjectLotBoundaryToEnu(polygon, sharedElevationFeet));
                }
            }

            return result;
        }

        /// <summary>
        /// Converts WGS84 geodetic coordinates to ECEF meters.
        /// </summary>
        public static GeoPoint3D GeodeticToEcef(double latitudeDegrees, double longitudeDegrees, double ellipsoidHeightMeters)
        {
            double latRad = latitudeDegrees * DegreesToRadians;
            double lonRad = longitudeDegrees * DegreesToRadians;
            double sinLat = Math.Sin(latRad);
            double cosLat = Math.Cos(latRad);
            double sinLon = Math.Sin(lonRad);
            double cosLon = Math.Cos(lonRad);

            double n = Wgs84SemiMajorAxisMeters / Math.Sqrt(1.0 - (Wgs84EccentricitySq * sinLat * sinLat));
            double x = (n + ellipsoidHeightMeters) * cosLat * cosLon;
            double y = (n + ellipsoidHeightMeters) * cosLat * sinLon;
            double z = ((n * (1.0 - Wgs84EccentricitySq)) + ellipsoidHeightMeters) * sinLat;

            return new GeoPoint3D(x, y, z);
        }

        /// <summary>
        /// Converts WGS84 ECEF meters to geodetic latitude, longitude, and ellipsoidal height.
        /// </summary>
        public static void EcefToGeodetic(
            GeoPoint3D ecefMeters,
            out double latitudeDegrees,
            out double longitudeDegrees,
            out double ellipsoidHeightMeters)
        {
            double x = ecefMeters.X;
            double y = ecefMeters.Y;
            double z = ecefMeters.Z;

            double p = Math.Sqrt((x * x) + (y * y));
            double lonRad = Math.Atan2(y, x);

            if (p < 1e-12)
            {
                latitudeDegrees = z >= 0.0 ? 90.0 : -90.0;
                longitudeDegrees = 0.0;
                ellipsoidHeightMeters = Math.Abs(z) - Wgs84SemiMinorAxisMeters;
                return;
            }

            double theta = Math.Atan2(z * Wgs84SemiMajorAxisMeters, p * Wgs84SemiMinorAxisMeters);
            double sinTheta = Math.Sin(theta);
            double cosTheta = Math.Cos(theta);

            double latRad = Math.Atan2(
                z + (Wgs84SecondEccentricitySq * Wgs84SemiMinorAxisMeters * sinTheta * sinTheta * sinTheta),
                p - (Wgs84EccentricitySq * Wgs84SemiMajorAxisMeters * cosTheta * cosTheta * cosTheta));

            for (int i = 0; i < 3; i++)
            {
                double sinLat = Math.Sin(latRad);
                double n = Wgs84SemiMajorAxisMeters / Math.Sqrt(1.0 - (Wgs84EccentricitySq * sinLat * sinLat));
                latRad = Math.Atan2(z + (Wgs84EccentricitySq * n * sinLat), p);
            }

            double finalSinLat = Math.Sin(latRad);
            double finalCosLat = Math.Cos(latRad);
            double finalN = Wgs84SemiMajorAxisMeters / Math.Sqrt(1.0 - (Wgs84EccentricitySq * finalSinLat * finalSinLat));

            ellipsoidHeightMeters = Math.Abs(finalCosLat) > 1e-10
                ? (p / finalCosLat) - finalN
                : (Math.Abs(z) / Math.Abs(finalSinLat)) - (finalN * (1.0 - Wgs84EccentricitySq));

            latitudeDegrees = latRad * RadiansToDegrees;
            longitudeDegrees = lonRad * RadiansToDegrees;
        }
    }
}
