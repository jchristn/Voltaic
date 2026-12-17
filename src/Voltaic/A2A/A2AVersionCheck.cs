namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using Voltaic.Core;

    /// <summary>
    /// Decides whether a request's A2A protocol version is served (A2A v1.0 section 3.6).
    /// </summary>
    internal static class A2AVersionCheck
    {
        internal const string DataKey = "supportedVersions";
        private const int _MaxEchoLength = 32;

        /// <summary>
        /// Returns null when the version is served, or the error to send. An empty value counts as missing; a missing
        /// version is served as 1.0 unless <paramref name="required"/>. Only <c>Major.Minor</c> is compared.
        /// </summary>
        internal static A2AProtocolException? Check(string? requested, bool required, string transport)
        {
            string value = requested?.Trim() ?? String.Empty;
            if (value.Length == 0 && !required) return null;
            if (value.Length > 0 && IsSupported(value)) return null;

            VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolA2A, transport, "unsupported_version");
            string supported = String.Join(", ", A2AProtocol.SupportedVersions);
            string problem = value.Length == 0
                ? $"The {A2AProtocol.VersionHeader} header is required."
                : $"A2A protocol version '{Printable(value)}' is not supported.";
            return Error($"{problem} Supported versions: {supported}.", A2AProtocol.SupportedVersions);
        }

        /// <summary>
        /// Builds the error, with the supported versions in its data.
        /// </summary>
        internal static A2AProtocolException Error(string message, IEnumerable<string> supportedVersions)
        {
            return new A2AProtocolException(
                A2AErrorCode.VersionNotSupported,
                message,
                new Dictionary<string, object?> { { DataKey, supportedVersions.ToList() } });
        }

        private static bool IsSupported(string value)
        {
            string[] parts = value.Split('.');
            if (parts.Length != 2 && parts.Length != 3) return false;
            foreach (string part in parts)
            {
                if (!Int32.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int _)) return false;
            }

            string majorMinor = Int32.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
                + "." + Int32.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return A2AProtocol.SupportedVersions.Contains(majorMinor, StringComparer.Ordinal);
        }

        // The client's text, shortened and limited to printable ASCII, so it is safe to send back and to log.
        private static string Printable(string value)
        {
            StringBuilder text = new StringBuilder();
            foreach (char c in value.Take(_MaxEchoLength)) text.Append(c >= ' ' && c < 127 && c != '\'' ? c : '?');
            if (value.Length > _MaxEchoLength) text.Append("...");
            return text.ToString();
        }
    }
}
