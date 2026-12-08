namespace Voltaic.A2A
{
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One piece of content in a <see cref="Message"/> or <see cref="Artifact"/>: text, raw bytes, a URL reference,
    /// or structured data. Exactly one content property should be set; <see cref="ContentCase"/> reports which.
    /// Instances are not thread-safe.
    /// </summary>
    public class Part
    {
        /// <summary>
        /// Gets or sets text content. Null when another content variant is used.
        /// </summary>
        public string? Text { get; set; }

        /// <summary>
        /// Gets or sets raw binary content (base64-encoded in JSON). Null when another content variant is used.
        /// </summary>
        public byte[]? Raw { get; set; }

        /// <summary>
        /// Gets or sets a URL referencing the content. Null when another content variant is used.
        /// </summary>
        public string? Url { get; set; }

        /// <summary>
        /// Gets or sets structured JSON content. Null when another content variant is used.
        /// </summary>
        public object? Data { get; set; }

        /// <summary>
        /// Gets or sets optional metadata associated with the part. Null when none is provided.
        /// </summary>
        public Dictionary<string, object?>? Metadata { get; set; }

        /// <summary>
        /// Gets or sets an optional file name for file content (<see cref="Raw"/> or <see cref="Url"/>). Null when not provided.
        /// </summary>
        public string? Filename { get; set; }

        /// <summary>
        /// Gets or sets the media type of the content, for example <c>image/png</c>. Null when not provided.
        /// </summary>
        public string? MediaType { get; set; }

        /// <summary>
        /// Gets which content variant is set, checked in the order text, raw, URL, data;
        /// <see cref="PartContentCase.None"/> when none is. Not serialized.
        /// </summary>
        [JsonIgnore]
        public PartContentCase ContentCase =>
            Text != null ? PartContentCase.Text :
            Raw != null ? PartContentCase.Raw :
            Url != null ? PartContentCase.Url :
            Data != null ? PartContentCase.Data :
            PartContentCase.None;

        /// <summary>
        /// Creates a text part.
        /// </summary>
        /// <param name="text">The text content. Should not be null; a null value produces a part with no content.</param>
        /// <returns>A new part carrying <paramref name="text"/>.</returns>
        public static Part FromText(string text)
        {
            return new Part { Text = text };
        }

        /// <summary>
        /// Creates a part carrying raw bytes.
        /// </summary>
        /// <param name="raw">The binary content. Should not be null; a null value produces a part with no content.</param>
        /// <param name="mediaType">Optional media type of the content. Default is null.</param>
        /// <param name="filename">Optional file name. Default is null.</param>
        /// <returns>A new part carrying <paramref name="raw"/>.</returns>
        public static Part FromRaw(byte[] raw, string? mediaType = null, string? filename = null)
        {
            return new Part { Raw = raw, MediaType = mediaType, Filename = filename };
        }

        /// <summary>
        /// Creates a part that references content by URL.
        /// </summary>
        /// <param name="url">The content URL. Should not be null; a null value produces a part with no content.</param>
        /// <param name="mediaType">Optional media type of the content. Default is null.</param>
        /// <param name="filename">Optional file name. Default is null.</param>
        /// <returns>A new part referencing <paramref name="url"/>.</returns>
        public static Part FromUrl(string url, string? mediaType = null, string? filename = null)
        {
            return new Part { Url = url, MediaType = mediaType, Filename = filename };
        }

        /// <summary>
        /// Creates a part carrying structured data.
        /// </summary>
        /// <param name="data">A JSON-serializable value. Null produces a part with no content.</param>
        /// <returns>A new part carrying <paramref name="data"/>.</returns>
        public static Part FromData(object? data)
        {
            return new Part { Data = data };
        }
    }
}
