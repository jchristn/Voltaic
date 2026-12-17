namespace Voltaic.Core
{
    using System;

    /// <summary>
    /// Base64url without padding (RFC 7515 section 2).
    /// </summary>
    internal static class Base64UrlText
    {
        internal static string Encode(ReadOnlySpan<byte> bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>
        /// Returns the bytes, or null when the text is not canonical unpadded base64url.
        /// </summary>
        internal static byte[]? Decode(string? text)
        {
            if (String.IsNullOrEmpty(text) || text.Length % 4 == 1) return null;
            foreach (char c in text)
            {
                if (!Char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') return null;
            }

            byte[] bytes = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));

            // Unused trailing bits must be zero, so that one value has one spelling.
            return Encode(bytes) == text ? bytes : null;
        }
    }
}
