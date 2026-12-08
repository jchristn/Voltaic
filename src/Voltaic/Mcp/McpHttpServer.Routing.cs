namespace Voltaic.Mcp
{
    using Voltaic.Core;
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Text;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class McpHttpServer
    {
        private async Task<HttpListenerContext?> AcceptContextAsync(CancellationToken token)
        {
            try
            {
                if (_IsStopping || _Listener == null || !_Listener.IsListening)
                {
                    return null;
                }

                return await _Listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            catch (HttpListenerException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
            catch
            {
                return null;
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context, CancellationToken token)
        {
            VoltaicOperation? operation = HttpListenerTelemetry.StartRequest(context.Request, VoltaicTelemetryNames.ProtocolMcp, RouteOf(context.Request.Url?.AbsolutePath ?? ""));
            try
            {
                await HandleRequestCoreAsync(context, token).ConfigureAwait(false);
            }
            finally
            {
                HttpListenerTelemetry.Finish(operation, context.Response);
            }
        }

        // The route template of a request path for telemetry: a configured endpoint path, never the raw path.
        private string RouteOf(string path)
        {
            if (!String.IsNullOrEmpty(_McpPath) && IsEndpointPath(path, _McpPath)) return _McpPath;
            if (_EnableLegacyEndpoints && IsEndpointPath(path, _RpcPath)) return _RpcPath;
            if (_EnableLegacyEndpoints && IsEndpointPath(path, _EventsPath)) return _EventsPath;
            if (path == "/") return "/";
            if (IsProtectedResourceMetadataPath(path)) return "/.well-known/oauth-protected-resource";
            return VoltaicTelemetryNames.SpanHttpUnmatchedRoute;
        }

        private async Task HandleRequestCoreAsync(HttpListenerContext context, CancellationToken token)
        {
            try
            {
                string path = context.Request.Url?.AbsolutePath ?? "";

                // Carries the authenticated caller (Principal + Claims) into method/tool handlers via
                // an ambient AsyncLocal. Null unless an AuthenticationHandler authenticated this request.
                RpcCallContext? callContext = null;

                // A server bound to a loopback name serves loopback clients only (http.sys routes by Host
                // header, so a remote client could otherwise reach it by spoofing Host: localhost).
                if (!HttpAccessGuard.IsRemoteAllowed(context.Request, _RestrictToLoopbackClients))
                {
                    VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "loopback_only");
                    LogMessage($"Rejected remote client {context.Request.RemoteEndPoint}: the server accepts loopback clients only");
                    await HttpAccessGuard.RejectAsync(context, 403, "Remote connections are not allowed.", token).ConfigureAwait(false);
                    return;
                }

                // Origin validation (MCP Streamable HTTP security requirement), before preflight and auth.
                string? origin = HttpAccessGuard.GetOrigin(context.Request);
                if (!_OriginPolicy.IsAllowed(origin))
                {
                    VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "origin");
                    LogMessage($"Rejected request from disallowed origin '{origin}' for {path}");
                    await HttpAccessGuard.RejectAsync(context, 403, "Origin not allowed.", token).ConfigureAwait(false);
                    return;
                }

                // Handle CORS preflight
                if (context.Request.HttpMethod == "OPTIONS")
                {
                    HandleCorsPreflightRequest(context);
                    return;
                }

                // Health check endpoint is always unauthenticated, unless an endpoint is mounted at the root.
                if (path == "/" && !ServesEndpointAtRoot())
                {
                    await HandleHealthCheckAsync(context, token).ConfigureAwait(false);
                    return;
                }

                // Protected resource metadata (RFC 9728) must be readable without a token.
                if (IsProtectedResourceMetadataPath(path))
                {
                    await HandleProtectedResourceMetadataAsync(context, token).ConfigureAwait(false);
                    return;
                }

                // Every other request must authenticate, including ping: MCP authorization requires a 401 for a
                // missing or invalid token on every request (2025-03-26 and later).
                string? requestBody = null;
                if (_AuthenticationHandler != null)
                {
                    // Buffer a POST body first, so a handler that reads the request stream (for example to verify a
                    // signature) does not leave the dispatcher with an empty body.
                    if (context.Request.HttpMethod == "POST" && context.Request.HasEntityBody)
                    {
                        requestBody = await ReadRequestBodyAsync(context).ConfigureAwait(false);
                    }

                    AuthenticationResult authResult = await _AuthenticationHandler(context.Request).ConfigureAwait(false);
                    if (!authResult.IsAuthenticated)
                    {
                        VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, authResult.StatusCode == 403 ? "insufficient_scope" : "authentication");
                        await HttpAccessGuard.WriteAuthenticationFailureAsync(context, authResult, _EnableCors, _CorsHeaders, token, ResourceMetadataUrl(context)).ConfigureAwait(false);
                        LogMessage($"Authentication failed for {path}: {authResult.ErrorMessage ?? "no details"}");
                        return;
                    }

                    // Make the authenticated caller ambient for the remainder of this request.
                    callContext = new RpcCallContext(authResult.Principal, authResult.Claims);
                }

                // Push the ambient caller context (a no-op that restores null when unauthenticated) so it
                // flows into every method/tool handler dispatched below and is cleared when the request ends.
                using (RpcCallContext.Push(callContext))
                {
                    if (!String.IsNullOrEmpty(_McpPath) && IsEndpointPath(path, _McpPath))
                    {
                        await HandleMcpRequestAsync(context, requestBody, token).ConfigureAwait(false);
                    }
                    else if (_EnableLegacyEndpoints && IsEndpointPath(path, _RpcPath))
                    {
                        await HandleRpcRequestAsync(context, requestBody, token).ConfigureAwait(false);
                    }
                    else if (_EnableLegacyEndpoints && IsEndpointPath(path, _EventsPath))
                    {
                        await HandleSseRequestAsync(context, token).ConfigureAwait(false);
                    }
                    else
                    {
                        context.Response.StatusCode = 404;
                        context.Response.Close();
                    }
                }
            }
            catch (MessageTooLargeException tooLarge)
            {
                VoltaicInstruments.RejectedMessage(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "too_large");
                LogMessage($"Rejected a request body larger than MaxMessageSize ({tooLarge.Limit} bytes)");
                try
                {
                    await WriteJsonRpcErrorAsync(context, 413, null, new McpProtocolException(-32600, "Invalid Request: " + tooLarge.Message), token).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore errors while sending error response
                }
            }
            catch (Exception ex)
            {
                LogMessage($"Error handling request: {ex.Message}");
                try
                {
                    context.Response.StatusCode = 500;
                    context.Response.Close();
                }
                catch
                {
                    // Ignore errors while sending error response
                }
            }
        }

        // An endpoint matches its exact path, with or without a trailing slash (not every path that starts with it).
        private static bool IsEndpointPath(string path, string endpoint)
        {
            string trimmed = endpoint.TrimEnd('/');
            if (trimmed.Length == 0) return path == "/" || path.Length == 0;
            return StringComparer.Ordinal.Equals(path, trimmed) || StringComparer.Ordinal.Equals(path, trimmed + "/");
        }

        // 403 with an RFC 6750 insufficient_scope challenge, for a handler that threw McpInsufficientScopeException.
        private Task WriteInsufficientScopeAsync(HttpListenerContext context, object? id, string scope, string? message, string? sessionId, CancellationToken token)
        {
            JsonRpcResponse response = new JsonRpcResponse { Id = id, Error = new JsonRpcError { Code = McpInsufficientScopeException.ErrorCode, Message = message ?? "Insufficient scope" } };
            return WriteInsufficientScopeBodyAsync(context, scope, VoltaicJsonSerializer.Serialize(response), sessionId, token);
        }

        // Answers 403 with an RFC 6750 insufficient_scope challenge (plus resource_metadata when configured).
        private async Task WriteInsufficientScopeBodyAsync(HttpListenerContext context, string scope, string json, string? sessionId, CancellationToken token)
        {
            VoltaicInstruments.AccessDenied(VoltaicTelemetryNames.ProtocolMcp, VoltaicTelemetryNames.TransportHttp, "insufficient_scope");
            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);
            if (sessionId != null) SetSessionIdHeaders(context.Response, sessionId);
            // RFC 6750 scope tokens exclude the quote and the backslash, so neither may reach the quoted string.
            string challenge = "Bearer error=\"insufficient_scope\", scope=\"" + new string(scope.Where(character => character >= 0x20 && character <= 0x7E && character != '"' && character != '\\').ToArray()) + "\"";
            string? metadataUrl = ResourceMetadataUrl(context);
            if (metadataUrl != null) challenge += ", resource_metadata=\"" + metadataUrl + "\"";
            context.Response.AddHeader("WWW-Authenticate", challenge);

            byte[] body = Encoding.UTF8.GetBytes(json);
            context.Response.StatusCode = 403;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = body.Length;
            await context.Response.OutputStream.WriteAsync(body, 0, body.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        // The metadata URL clients discover from a challenge (RFC 9728): derived from the configured resource
        // identifier, which is the server's public URL, so it stays correct behind a TLS-terminating proxy. The
        // well-known path is inserted between the authority and the resource's path.
        private string? ResourceMetadataUrl(HttpListenerContext context)
        {
            if (_ProtectedResourceMetadata == null) return null;
            if (Uri.TryCreate(_ProtectedResourceMetadata.Resource, UriKind.Absolute, out Uri? resource)
                && (resource.Scheme == Uri.UriSchemeHttps || resource.Scheme == Uri.UriSchemeHttp))
            {
                string resourcePath = resource.AbsolutePath.TrimEnd('/');
                return resource.GetLeftPart(UriPartial.Authority) + McpProtocol.ProtectedResourceMetadataPath + resourcePath;
            }

            if (context.Request.Url == null) return null;
            return context.Request.Url.GetLeftPart(UriPartial.Authority) + McpProtocol.ProtectedResourceMetadataPath;
        }

        // A notification the server cannot accept (a malformed message that has a method but no id).
        // True for an invalid message that is not a request: a notification or a response the server cannot accept
        // (for example with a wrong jsonrpc member or non-object params). It has no ID to answer, so the transport
        // must reject it with an HTTP error status. A message with an id and a method is a request, answered with a
        // JSON-RPC error instead.
        private bool ServesEndpointAtRoot()
        {
            return new[] { _McpPath, _RpcPath, _EventsPath }.Any(endpoint => !String.IsNullOrEmpty(endpoint) && endpoint.TrimEnd('/').Length == 0);
        }

        private void HandleCorsPreflightRequest(HttpListenerContext context)
        {
            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);

            context.Response.StatusCode = 204;
            context.Response.Close();
        }

        // A handshake-era MCP-Protocol-Version header must name a version this server negotiates (the handshake cap
        // applies) and, on a session, the version that session negotiated; anything else gets 400.
        private bool ValidateProtocolVersionHeader(HttpListenerContext context)
        {
            string? version = context.Request.Headers[McpProtocol.ProtocolVersionHeader];
            if (String.IsNullOrWhiteSpace(version))
            {
                return true;
            }

            if (!McpProtocol.IsHandshakeVersion(version) || !_Endpoint.SupportedVersions().Contains(version!)) return false;

            string? sessionId = GetSessionId(context);
            if (!String.IsNullOrEmpty(sessionId) && _SessionVersions.TryGetValue(sessionId!, out string? negotiated) && !String.IsNullOrEmpty(negotiated))
            {
                return StringComparer.Ordinal.Equals(version, negotiated);
            }

            return true;
        }

        private static bool IsJsonContentType(string? contentType)
        {
            if (String.IsNullOrWhiteSpace(contentType)) return false;
            string mediaType = contentType!.Split(';')[0].Trim();
            return StringComparer.OrdinalIgnoreCase.Equals(mediaType, "application/json");
        }

        /// <summary>
        /// Returns true when the Accept header permits <paramref name="mediaType"/>. A missing Accept header means
        /// any type (RFC 9110), and media ranges such as <c>*/*</c> and <c>application/*</c> match.
        /// </summary>
        private static bool RequestAccepts(HttpListenerContext context, string mediaType)
        {
            string? acceptHeader = context.Request.Headers["Accept"];
            if (String.IsNullOrWhiteSpace(acceptHeader))
            {
                return true;
            }

            string typeRange = mediaType.Split('/')[0] + "/*";
            string[] parts = acceptHeader.Split(',');
            foreach (string part in parts)
            {
                string value = part.Split(';')[0].Trim();
                if (StringComparer.OrdinalIgnoreCase.Equals(value, mediaType)
                    || value == "*/*"
                    || StringComparer.OrdinalIgnoreCase.Equals(value, typeRange))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task SendTextResponseAsync(HttpListenerContext context, int statusCode, string body, CancellationToken token)
        {
            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);

            context.Response.StatusCode = statusCode;
            context.Response.ContentType = "text/plain";
            byte[] errorBytes = Encoding.UTF8.GetBytes(body);
            context.Response.ContentLength64 = errorBytes.Length;
            await context.Response.OutputStream.WriteAsync(errorBytes, 0, errorBytes.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        // The metadata is served only at the well-known URL derived from the configured resource identifier (RFC 9728
        // section 3.3: the resource in the document must match the URL it was fetched from). Without a configured
        // document, both the root and the MCP-path forms are recognized so they answer 404.
        private bool IsProtectedResourceMetadataPath(string path)
        {
            string trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
            McpProtectedResourceMetadata? metadata = _ProtectedResourceMetadata;
            if (metadata != null && Uri.TryCreate(metadata.Resource, UriKind.Absolute, out Uri? resource))
            {
                string resourcePath = resource.AbsolutePath.TrimEnd('/');
                return StringComparer.OrdinalIgnoreCase.Equals(trimmed, McpProtocol.ProtectedResourceMetadataPath + resourcePath);
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(trimmed, McpProtocol.ProtectedResourceMetadataPath)) return true;
            string mcpPath = _McpPath.TrimEnd('/');
            return !String.IsNullOrEmpty(mcpPath) && StringComparer.OrdinalIgnoreCase.Equals(trimmed, McpProtocol.ProtectedResourceMetadataPath + mcpPath);
        }

        private async Task HandleProtectedResourceMetadataAsync(HttpListenerContext context, CancellationToken token)
        {
            McpProtectedResourceMetadata? metadata = _ProtectedResourceMetadata;
            if (metadata == null)
            {
                await SendTextResponseAsync(context, 404, "Not found", token).ConfigureAwait(false);
                return;
            }

            if (context.Request.HttpMethod != "GET")
            {
                context.Response.AddHeader("Allow", "GET, OPTIONS");
                await SendTextResponseAsync(context, 405, "Method not allowed", token).ConfigureAwait(false);
                return;
            }

            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            byte[] buffer = Encoding.UTF8.GetBytes(VoltaicJsonSerializer.Serialize(metadata));
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            context.Response.Close();
        }

        private async Task HandleHealthCheckAsync(HttpListenerContext context, CancellationToken token)
        {
            HttpAccessGuard.ApplyCorsHeaders(context, _EnableCors, _CorsHeaders);

            context.Response.StatusCode = 200;

            if (context.Request.HttpMethod == "GET")
            {
                context.Response.ContentType = "application/json";
                byte[] buffer = Encoding.UTF8.GetBytes("{\"status\":\"Ok\"}");
                context.Response.ContentLength64 = buffer.Length;
                await context.Response.OutputStream.WriteAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
            }

            context.Response.Close();
        }

        // Reads the body up to MaxMessageSize bytes; a larger body (declared or actual) throws MessageTooLargeException.
        private async Task<string> ReadRequestBodyAsync(HttpListenerContext context)
        {
            int limit = _MaxMessageSize;
            if (context.Request.ContentLength64 > limit) throw new MessageTooLargeException(limit);
            using (MemoryStream body = new MemoryStream())
            {
                byte[] chunk = new byte[16384];
                while (true)
                {
                    int read = await context.Request.InputStream.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                    if (read == 0) break;
                    if (body.Length + read > limit) throw new MessageTooLargeException(limit);
                    body.Write(chunk, 0, read);
                }

                using (StreamReader reader = new StreamReader(new MemoryStream(body.GetBuffer(), 0, (int)body.Length), Encoding.UTF8))
                {
                    return await reader.ReadToEndAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
