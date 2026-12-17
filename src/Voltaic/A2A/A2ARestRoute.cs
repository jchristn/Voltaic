namespace Voltaic.A2A
{
    using System;
    using Voltaic.Core;

    /// <summary>
    /// An HTTP+JSON request path, taken apart. Every route also has a form with a leading tenant segment.
    /// </summary>
    internal sealed class A2ARestRoute
    {
        private A2ARestRoute(string? method, string template, string tenant, string taskId, string configId)
        {
            Method = method;
            Template = template;
            Tenant = tenant;
            TaskId = taskId;
            ConfigId = configId;
        }

        /// <summary>
        /// The A2A method the route serves, or null when the path is not a route.
        /// </summary>
        internal string? Method { get; }

        /// <summary>
        /// The route template for telemetry, which never carries an ID or a tenant.
        /// </summary>
        internal string Template { get; }

        internal string Tenant { get; }

        internal string TaskId { get; }

        internal string ConfigId { get; }

        internal static A2ARestRoute Parse(string httpMethod, string path)
        {
            string[] segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            A2ARestRoute? route = Match(httpMethod, segments, 0, String.Empty);
            if (route == null && segments.Length > 1) route = Match(httpMethod, segments, 1, Uri.UnescapeDataString(segments[0]));
            return route ?? new A2ARestRoute(null, VoltaicTelemetryNames.SpanHttpUnmatchedRoute, String.Empty, String.Empty, String.Empty);
        }

        private static A2ARestRoute? Match(string httpMethod, string[] segments, int start, string tenant)
        {
            int count = segments.Length - start;
            if (count < 1) return null;
            string prefix = start == 0 ? String.Empty : "/{tenant}";
            string first = segments[start];
            if (count == 1)
            {
                if (first == "message:send") return new A2ARestRoute(A2AProtocol.SendMessage, prefix + "/message:send", tenant, String.Empty, String.Empty);
                if (first == "message:stream") return new A2ARestRoute(A2AProtocol.SendStreamingMessage, prefix + "/message:stream", tenant, String.Empty, String.Empty);
                if (StringComparer.OrdinalIgnoreCase.Equals("/" + first, A2AProtocol.ExtendedAgentCardPath)) return new A2ARestRoute(A2AProtocol.GetExtendedAgentCard, prefix + A2AProtocol.ExtendedAgentCardPath, tenant, String.Empty, String.Empty);
            }

            if (first != "tasks") return null;
            if (count == 1) return new A2ARestRoute(A2AProtocol.ListTasks, prefix + "/tasks", tenant, String.Empty, String.Empty);

            string second = segments[start + 1];
            if (count == 2 && second.EndsWith(":cancel", StringComparison.Ordinal)) return new A2ARestRoute(A2AProtocol.CancelTask, prefix + "/tasks/{id}:cancel", tenant, Id(second, ":cancel"), String.Empty);
            if (count == 2 && second.EndsWith(":subscribe", StringComparison.Ordinal)) return new A2ARestRoute(A2AProtocol.SubscribeToTask, prefix + "/tasks/{id}:subscribe", tenant, Id(second, ":subscribe"), String.Empty);
            if (count == 2) return new A2ARestRoute(A2AProtocol.GetTask, prefix + "/tasks/{id}", tenant, Id(second, String.Empty), String.Empty);
            if (segments[start + 2] != "pushNotificationConfigs" || count > 4) return null;
            if (count == 3)
            {
                string method = httpMethod == "POST" ? A2AProtocol.CreateTaskPushNotificationConfig : A2AProtocol.ListTaskPushNotificationConfig;
                return new A2ARestRoute(method, prefix + "/tasks/{id}/pushNotificationConfigs", tenant, Id(second, String.Empty), String.Empty);
            }

            string itemMethod = httpMethod == "DELETE" ? A2AProtocol.DeleteTaskPushNotificationConfig : A2AProtocol.GetTaskPushNotificationConfig;
            return new A2ARestRoute(itemMethod, prefix + "/tasks/{id}/pushNotificationConfigs/{configId}", tenant, Id(second, String.Empty), Id(segments[start + 3], String.Empty));
        }

        private static string Id(string segment, string suffix)
        {
            return Uri.UnescapeDataString(segment.Substring(0, segment.Length - suffix.Length));
        }
    }
}
