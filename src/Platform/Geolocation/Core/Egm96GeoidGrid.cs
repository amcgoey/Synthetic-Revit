using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Offline NGA 15-arcminute (0.25°) EGM96 geoid undulation grid backed by an embedded gzipped
    /// little-endian <see cref="short"/> centimeter resource.
    /// </summary>
    public static class Egm96GeoidGrid
    {
        private const string ResourceLogicalName = "Synthetic.Platform.Geolocation.egm96_15_int16.bin.gz";
        private const int Rows = 721;
        private const int Columns = 1440;
        private const int TotalCells = Rows * Columns;
        private const double GridSpacingInv = 4.0; // 1 / 0.25 degrees
        private const double CentimetersToMeters = 0.01;

        private static readonly Lazy<short[]> s_gridCentimeters = new Lazy<short[]>(LoadGridCentimeters);

        /// <summary>
        /// Computes the EGM96 geoid undulation <c>N</c> in meters at the specified WGS84 latitude and longitude
        /// using bilinear interpolation, pole clamping, and antimeridian wrap-around.
        /// </summary>
        /// <param name="latitudeDegrees">WGS84 latitude in decimal degrees.</param>
        /// <param name="longitudeDegrees">WGS84 longitude in decimal degrees.</param>
        /// <returns>Geoid undulation in meters (<c>h_WGS84 = H_ASL + N</c>), or <c>0.0</c> for non-finite inputs.</returns>
        public static double GetUndulationMeters(double latitudeDegrees, double longitudeDegrees)
        {
            if (double.IsNaN(latitudeDegrees) || double.IsInfinity(latitudeDegrees) ||
                double.IsNaN(longitudeDegrees) || double.IsInfinity(longitudeDegrees))
            {
                return 0.0;
            }

            double clampedLat = latitudeDegrees;
            if (clampedLat > 90.0)
            {
                clampedLat = 90.0;
            }
            else if (clampedLat < -90.0)
            {
                clampedLat = -90.0;
            }

            double wrappedLon = longitudeDegrees % 360.0;
            if (wrappedLon < 0.0)
            {
                wrappedLon += 360.0;
            }
            if (wrappedLon >= 360.0)
            {
                wrappedLon -= 360.0;
            }

            double r = (90.0 - clampedLat) * GridSpacingInv;
            int r0 = (int)Math.Floor(r);
            if (r0 < 0)
            {
                r0 = 0;
            }
            else if (r0 >= Rows - 1)
            {
                r0 = Rows - 1;
            }
            int r1 = r0 < Rows - 1 ? r0 + 1 : Rows - 1;
            double dr = r - r0;
            if (dr < 0.0)
            {
                dr = 0.0;
            }
            else if (dr > 1.0)
            {
                dr = 1.0;
            }

            double c = wrappedLon * GridSpacingInv;
            double cFloor = Math.Floor(c);
            int c0 = ((int)cFloor) % Columns;
            if (c0 < 0)
            {
                c0 += Columns;
            }
            int c1 = (c0 + 1) % Columns;
            double dc = c - cFloor;

            short[] grid = s_gridCentimeters.Value;
            int row0Offset = r0 * Columns;
            int row1Offset = r1 * Columns;

            double n00 = grid[row0Offset + c0] * CentimetersToMeters;
            double n01 = grid[row0Offset + c1] * CentimetersToMeters;
            double n10 = grid[row1Offset + c0] * CentimetersToMeters;
            double n11 = grid[row1Offset + c1] * CentimetersToMeters;

            double oneMinusDr = 1.0 - dr;
            double oneMinusDc = 1.0 - dc;

            return (n00 * oneMinusDr * oneMinusDc)
                 + (n01 * oneMinusDr * dc)
                 + (n10 * dr * oneMinusDc)
                 + (n11 * dr * dc);
        }

        private static short[] LoadGridCentimeters()
        {
            Assembly assembly = typeof(Egm96GeoidGrid).Assembly;
            using Stream? compressedStream = assembly.GetManifestResourceStream(ResourceLogicalName);
            if (compressedStream == null)
            {
                throw new InvalidOperationException(
                    $"Embedded EGM96 geoid resource '{ResourceLogicalName}' was not found in '{assembly.FullName}'.");
            }

            using var gzipStream = new GZipStream(compressedStream, CompressionMode.Decompress);
            byte[] rawBytes = new byte[TotalCells * 2];
            int totalRead = 0;
            while (totalRead < rawBytes.Length)
            {
                int read = gzipStream.Read(rawBytes, totalRead, rawBytes.Length - totalRead);
                if (read == 0)
                {
                    break;
                }
                totalRead += read;
            }

            if (totalRead != rawBytes.Length)
            {
                throw new InvalidDataException(
                    $"Embedded EGM96 geoid resource '{ResourceLogicalName}' decoded {totalRead} bytes, expected {rawBytes.Length} bytes.");
            }

            short[] grid = new short[TotalCells];
            for (int i = 0; i < TotalCells; i++)
            {
                int byteIndex = i * 2;
                grid[i] = (short)(rawBytes[byteIndex] | (rawBytes[byteIndex + 1] << 8));
            }

            return grid;
        }
    }
}
