using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Synthetic.Platform.GoogleMaps
{
    /// <summary>
    /// Pure protocol helpers for Google Maps Geocoding and Maps Elevation REST endpoints:
    /// URL construction/encoding, JSON response/error parsing, and HTTP/API status mapping.
    /// </summary>
    public static class GoogleMapsRestProtocol
    {
        private const string GeocodeBaseUrl = "https://maps.googleapis.com/maps/api/geocode/json";
        private const string ElevationBaseUrl = "https://maps.googleapis.com/maps/api/elevation/json";

        /// <summary>
        /// Builds the Google Maps Geocoding API request URL with URI-escaped parameters.
        /// </summary>
        public static string BuildGeocodeUrl(string address, string apiKey)
        {
            string encodedAddress = Uri.EscapeDataString(address ?? string.Empty);
            string encodedKey = Uri.EscapeDataString(apiKey ?? string.Empty);
            return $"{GeocodeBaseUrl}?address={encodedAddress}&key={encodedKey}";
        }

        /// <summary>
        /// Builds the Google Maps Elevation API request URL with invariant-culture coordinates and URI-escaped key.
        /// </summary>
        public static string BuildElevationUrl(double latitudeDegrees, double longitudeDegrees, string apiKey)
        {
            string coords = string.Format(
                CultureInfo.InvariantCulture,
                "{0:0.######},{1:0.######}",
                latitudeDegrees,
                longitudeDegrees);
            string encodedLocations = Uri.EscapeDataString(coords);
            string encodedKey = Uri.EscapeDataString(apiKey ?? string.Empty);
            return $"{ElevationBaseUrl}?locations={encodedLocations}&key={encodedKey}";
        }

        /// <summary>
        /// Parses an HTTP response from the Google Maps Geocoding API into a typed <see cref="GoogleMapsGeocodeOutcome"/>,
        /// scrubbing any active API key from returned error messages.
        /// </summary>
        public static GoogleMapsGeocodeOutcome ParseGeocodeResponse(
            int httpStatusCode,
            string? responseBody,
            string? apiKey = null)
        {
            if (!TryParseGoogleEnvelope(
                httpStatusCode,
                responseBody,
                apiKey,
                out JObject? root,
                out GoogleMapsApiErrorKind errorKind,
                out string errorMessage))
            {
                return GoogleMapsGeocodeOutcome.Failure(errorKind, errorMessage);
            }

            var candidates = new List<GoogleMapsGeocodeCandidate>();
            if (root!["results"] is JArray results)
            {
                foreach (JToken item in results)
                {
                    if (!(item is JObject obj))
                    {
                        continue;
                    }

                    JToken? location = obj["geometry"]?["location"];
                    double? lat = location?["lat"]?.Value<double?>();
                    double? lng = location?["lng"]?.Value<double?>();
                    if (!lat.HasValue || !lng.HasValue)
                    {
                        continue;
                    }

                    string formattedAddress = obj["formatted_address"]?.Value<string>() ?? string.Empty;
                    string? placeId = obj["place_id"]?.Value<string>();
                    candidates.Add(new GoogleMapsGeocodeCandidate(
                        formattedAddress,
                        lat.Value,
                        lng.Value,
                        placeId));
                }
            }

            if (candidates.Count == 0)
            {
                return GoogleMapsGeocodeOutcome.Failure(
                    GoogleMapsApiErrorKind.ZeroResults,
                    "Geocoding returned OK with no usable candidates.");
            }

            return GoogleMapsGeocodeOutcome.Success(candidates);
        }

        /// <summary>
        /// Parses an HTTP response from the Google Maps Elevation API into a typed <see cref="GoogleMapsElevationOutcome"/>,
        /// scrubbing any active API key from returned error messages.
        /// </summary>
        public static GoogleMapsElevationOutcome ParseElevationResponse(
            int httpStatusCode,
            string? responseBody,
            string? apiKey = null)
        {
            if (!TryParseGoogleEnvelope(
                httpStatusCode,
                responseBody,
                apiKey,
                out JObject? root,
                out GoogleMapsApiErrorKind errorKind,
                out string errorMessage))
            {
                return GoogleMapsElevationOutcome.Failure(errorKind, errorMessage);
            }

            if (root!["results"] is JArray results)
            {
                foreach (JToken item in results)
                {
                    if (!(item is JObject obj))
                    {
                        continue;
                    }

                    double? elevation = obj["elevation"]?.Value<double?>();
                    if (!elevation.HasValue)
                    {
                        continue;
                    }

                    double? resolution = obj["resolution"]?.Value<double?>();
                    return GoogleMapsElevationOutcome.Success(elevation.Value, resolution);
                }
            }

            return GoogleMapsElevationOutcome.Failure(
                GoogleMapsApiErrorKind.ZeroResults,
                "Elevation API returned OK with no usable elevation samples.");
        }

        /// <summary>
        /// Maps an HTTP status code to a <see cref="GoogleMapsApiErrorKind"/>.
        /// </summary>
        public static GoogleMapsApiErrorKind MapHttpStatusCode(int httpStatusCode)
        {
            if (httpStatusCode == 403)
            {
                return GoogleMapsApiErrorKind.RequestDenied;
            }

            if (httpStatusCode == 429)
            {
                return GoogleMapsApiErrorKind.OverQueryLimit;
            }

            if (httpStatusCode == 408 || httpStatusCode >= 500)
            {
                return GoogleMapsApiErrorKind.OfflineOrTimeout;
            }

            return GoogleMapsApiErrorKind.UnexpectedError;
        }

        /// <summary>
        /// Maps a Google Maps REST JSON <c>status</c> string to a <see cref="GoogleMapsApiErrorKind"/>.
        /// </summary>
        public static GoogleMapsApiErrorKind MapGoogleApiStatus(string? apiStatus)
        {
            switch ((apiStatus ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "OK":
                    return GoogleMapsApiErrorKind.None;
                case "ZERO_RESULTS":
                    return GoogleMapsApiErrorKind.ZeroResults;
                case "REQUEST_DENIED":
                    return GoogleMapsApiErrorKind.RequestDenied;
                case "OVER_QUERY_LIMIT":
                case "OVER_DAILY_LIMIT":
                    return GoogleMapsApiErrorKind.OverQueryLimit;
                case "UNKNOWN_ERROR":
                    return GoogleMapsApiErrorKind.OfflineOrTimeout;
                default:
                    return GoogleMapsApiErrorKind.UnexpectedError;
            }
        }

        private static bool TryParseGoogleEnvelope(
            int httpStatusCode,
            string? responseBody,
            string? apiKey,
            out JObject? root,
            out GoogleMapsApiErrorKind errorKind,
            out string errorMessage)
        {
            root = null;
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                errorKind = httpStatusCode >= 200 && httpStatusCode < 300
                    ? GoogleMapsApiErrorKind.UnexpectedError
                    : MapHttpStatusCode(httpStatusCode);
                errorMessage = $"Google Maps API returned empty body (HTTP {httpStatusCode}).";
                return false;
            }

            try
            {
                root = JObject.Parse(responseBody!);
            }
            catch (JsonException ex)
            {
                errorKind = httpStatusCode >= 200 && httpStatusCode < 300
                    ? GoogleMapsApiErrorKind.UnexpectedError
                    : MapHttpStatusCode(httpStatusCode);
                string raw = httpStatusCode >= 200 && httpStatusCode < 300
                    ? $"Google Maps API returned malformed JSON: {ex.Message}"
                    : $"Google Maps API failed with HTTP {httpStatusCode}: {responseBody}";
                errorMessage = SecretRedactor.Redact(raw, apiKey);
                return false;
            }

            string? status = root["status"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(status))
            {
                errorKind = httpStatusCode >= 200 && httpStatusCode < 300
                    ? GoogleMapsApiErrorKind.UnexpectedError
                    : MapHttpStatusCode(httpStatusCode);
                errorMessage = SecretRedactor.Redact(
                    $"Google Maps API response missing status field (HTTP {httpStatusCode}).",
                    apiKey);
                return false;
            }

            GoogleMapsApiErrorKind mappedStatus = MapGoogleApiStatus(status);
            if (mappedStatus != GoogleMapsApiErrorKind.None)
            {
                errorKind = mappedStatus;
                string? apiError = root["error_message"]?.Value<string>();
                string rawMessage = string.IsNullOrWhiteSpace(apiError)
                    ? $"Google Maps API returned status {status} (HTTP {httpStatusCode})."
                    : $"Google Maps API returned {status}: {apiError}";
                errorMessage = SecretRedactor.Redact(rawMessage, apiKey);
                return false;
            }

            if (httpStatusCode < 200 || httpStatusCode >= 300)
            {
                errorKind = MapHttpStatusCode(httpStatusCode);
                errorMessage = SecretRedactor.Redact(
                    $"Google Maps API failed with HTTP {httpStatusCode}.",
                    apiKey);
                return false;
            }

            errorKind = GoogleMapsApiErrorKind.None;
            errorMessage = string.Empty;
            return true;
        }
    }
}
