namespace Voltaic.A2A
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;

    /// <summary>
    /// HTTP caching of the public Agent Card (A2A v1.0 section 8.6, RFC 9110, RFC 9111).
    /// </summary>
    internal static class A2ACardCaching
    {
        /// <summary>
        /// The extended card depends on the caller, so no cache may keep it.
        /// </summary>
        internal const string PrivateCacheControl = "private, no-store";

        internal static readonly TimeSpan DefaultMaxAge = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Throws when a maximum age is negative or longer than a year.
        /// </summary>
        internal static TimeSpan Validate(TimeSpan value)
        {
            if (value < TimeSpan.Zero || value > TimeSpan.FromDays(365)) throw new ArgumentOutOfRangeException(nameof(value), "The Agent Card maximum age must be between zero and 365 days.");
            return value;
        }

        internal static string CacheControl(TimeSpan maxAge)
        {
            long seconds = (long)maxAge.TotalSeconds;
            return seconds <= 0 ? "no-cache" : "public, max-age=" + seconds.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The strong entity tag of a body: a hash of exactly the bytes sent.
        /// </summary>
        internal static string ETag(byte[] body)
        {
            return "\"" + Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant() + "\"";
        }

        /// <summary>
        /// Whether an <c>If-None-Match</c> value (a list of tags, or <c>*</c>) names the tag. Uses the weak comparison
        /// RFC 9110 requires here.
        /// </summary>
        internal static bool Matches(string? ifNoneMatch, string etag)
        {
            if (String.IsNullOrWhiteSpace(ifNoneMatch)) return false;
            foreach (string part in ifNoneMatch.Split(','))
            {
                string candidate = part.Trim();
                if (candidate == "*") return true;
                if (candidate.StartsWith("W/", StringComparison.Ordinal)) candidate = candidate.Substring(2);
                if (StringComparer.Ordinal.Equals(candidate, etag)) return true;
            }

            return false;
        }
    }
}
