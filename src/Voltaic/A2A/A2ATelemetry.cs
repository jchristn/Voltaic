namespace Voltaic.A2A
{
    using System;
    using Voltaic.Core;

    /// <summary>
    /// Maps A2A HTTP+JSON and gRPC request paths to the A2A method they call, a bounded telemetry label. Thread-safe (stateless).
    /// </summary>
    internal static class A2ATelemetry
    {
        /// <summary>
        /// Returns the A2A method an HTTP+JSON request path (with or without a query) calls, or <c>_OTHER</c>.
        /// </summary>
        internal static string RestMethodOf(string httpMethod, string pathAndQuery)
        {
            string path = pathAndQuery.Split('?')[0];
            return A2ARestRoute.Parse(httpMethod, path).Method ?? VoltaicTelemetryNames.OtherValue;
        }

        /// <summary>
        /// Returns the A2A method of a gRPC path (<c>/lf.a2a.v1.A2AService/SendMessage</c> is <c>SendMessage</c>), or
        /// <c>_OTHER</c>.
        /// </summary>
        internal static string GrpcMethodOf(string path)
        {
            string trimmed = path.Split('?')[0];
            int slash = trimmed.LastIndexOf('/');
            string method = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
            return A2AProtocol.IsValidMethod(method) ? method : VoltaicTelemetryNames.OtherValue;
        }
    }
}
