namespace Voltaic.Core
{
    using System;
    using System.IO;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads HTTP response bodies with a size limit.
    /// </summary>
    internal static class BoundedContent
    {
        internal static async Task<byte[]> ReadAsync(HttpResponseMessage response, int limit, CancellationToken token)
        {
            if (response.Content.Headers.ContentLength > limit) throw TooLarge(limit);
            using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using MemoryStream body = new MemoryStream();
            byte[] chunk = new byte[16384];
            while (true)
            {
                int read = await stream.ReadAsync(chunk.AsMemory(), token).ConfigureAwait(false);
                if (read == 0) return body.ToArray();
                if (body.Length + read > limit) throw TooLarge(limit);
                body.Write(chunk, 0, read);
            }
        }

        private static HttpRequestException TooLarge(int limit)
        {
            return new HttpRequestException($"The response is larger than {limit} bytes.");
        }
    }
}
