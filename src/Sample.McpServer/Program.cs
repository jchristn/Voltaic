namespace Sample.McpServer
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;
    using Voltaic.Mcp;
    class Program
    {
        private const int _HttpPort = 8100;
        private const int _TcpPort = 8101;
        private const int _WebsocketPort = 8102;
        private const string _Localhost = "127.0.0.1";

        // Tool handler functions - defined once and reused
        private static readonly Func<RpcParameters?, object> _GenerateRandomNumberHandler = (args) =>
        {
            int min = 0;
            int max = 100;

            if ((args?.HasValue ?? false))
            {
                min = (int)(args?.GetInt64("min") ?? min);
                max = (int)(args?.GetInt64("max") ?? max);
            }

            Random random = new Random();
            return random.Next(min, max + 1);
        };

        private static readonly Func<RpcParameters?, object> _AddHandler = (args) =>
        {
            double a = 0;
            double b = 0;

            if ((args?.HasValue ?? false))
            {
                a = args?.GetDouble("a") ?? a;
                b = args?.GetDouble("b") ?? b;
            }

            return a + b;
        };

        private static readonly Func<RpcParameters?, object> _MultiplyHandler = (args) =>
        {
            double a = 0;
            double b = 0;

            if ((args?.HasValue ?? false))
            {
                a = args?.GetDouble("a") ?? a;
                b = args?.GetDouble("b") ?? b;
            }

            return a * b;
        };

        private static readonly Func<RpcParameters?, object> _DivideHandler = (args) =>
        {
            double a = 0;
            double b = 1;

            if ((args?.HasValue ?? false))
            {
                a = args?.GetDouble("a") ?? a;
                b = args?.GetDouble("b") ?? b;
            }

            if (b == 0)
                throw new ArgumentException("Division by zero is not allowed");

            return a / b;
        };

        private static readonly Func<RpcParameters?, object> _SubtractHandler = (args) =>
        {
            double a = 0;
            double b = 0;

            if ((args?.HasValue ?? false))
            {
                a = args?.GetDouble("a") ?? a;
                b = args?.GetDouble("b") ?? b;
            }

            return a - b;
        };

        private static readonly Func<RpcParameters?, object> _GreetHandler = (args) =>
        {
            string name = "World";

            name = args?.GetString("name") ?? "World";

            return $"Hello, {name}!";
        };

        private static readonly Func<RpcParameters?, object> _GetTimeHandler = (_) => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");

        private static readonly Func<RpcParameters?, object> _EchoHandler = (args) =>
        {
            return args?.GetString("message") ?? "empty";
        };

        // Async handler with cancellation support
        private static readonly Func<RpcParameters?, CancellationToken, Task<object>> _SlowComputeHandler = async (args, token) =>
        {
            double value = args?.GetDouble("value") ?? 0;
            await Task.Delay(500, token);
            return (object)(value * value);
        };

        // Tools an earlier version of this server published under another name.
        private static readonly Dictionary<string, string> _RenamedTools = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "sum", "add" },
            { "product", "multiply" }
        };

        // Clients cache tool lists and models repeat names from earlier in a conversation. Naming the replacement lets
        // the model correct itself; returning null keeps the standard "was not found" error.
        private static Task<McpToolCallResult?> AnswerUnknownToolAsync(McpUnknownToolCall call, CancellationToken token)
        {
            if (!_RenamedTools.TryGetValue(call.Name, out string? newName)) return Task.FromResult<McpToolCallResult?>(null);

            McpToolCallResult result = McpToolCallResult.FromText($"'{call.Name}' is now called '{newName}'. Call '{newName}' with the same arguments.");
            result.IsError = true;
            return Task.FromResult<McpToolCallResult?>(result);
        }

        static async Task Main(string[] args)
        {
            Console.WriteLine("=== Voltaic MCP Sample Server ===");
            Console.WriteLine($"HTTP Server:       http://{_Localhost}:{_HttpPort}/mcp");
            Console.WriteLine($"Legacy HTTP RPC:   http://{_Localhost}:{_HttpPort}/rpc");
            Console.WriteLine($"TCP Server:        tcp://{_Localhost}:{_TcpPort}");
            Console.WriteLine($"WebSocket Server:  ws://{_Localhost}:{_WebsocketPort}/mcp");
            Console.WriteLine();
            Console.WriteLine("Press Ctrl+C to stop");
            Console.WriteLine();

            CancellationTokenSource cts = new CancellationTokenSource();

            // Create all three server types. Each publishes only what this sample registers; pass
            // includeDiagnosticTools: true to also publish Voltaic's echo and getTime diagnostic tools.
            // The MCP protocol methods, including ping, are always registered.
            McpHttpServer httpServer = new McpHttpServer(_Localhost, _HttpPort, "/rpc", "/events");

            // initialize negotiates at most MaximumHandshakeProtocolVersion (default 2025-11-25). Stateless
            // 2026-07-28 clients such as Claude Code 2.1.x use server/discover instead and need no setting.
            // Uncomment to pin handshake clients to an older revision:
            // httpServer.MaximumHandshakeProtocolVersion = McpProtocol.ProtocolVersion20250618;
            McpTcpServer tcpServer = new McpTcpServer(IPAddress.Parse(_Localhost), _TcpPort);
            McpWebsocketsServer wsServer = new McpWebsocketsServer(_Localhost, _WebsocketPort, "/mcp");

            Console.CancelKeyPress += (sender, e) =>
            {
                e.Cancel = true;
                Console.WriteLine();
                Console.WriteLine("Stopping servers...");
                cts.Cancel();
                httpServer.Stop();
                tcpServer.Stop();
                wsServer.Stop();
            };

            // Register logging for all servers
            httpServer.Log += (sender, message) => Console.WriteLine($"[HTTP] {message}");
            tcpServer.Log += (sender, message) => Console.WriteLine($"[TCP] {message}");
            wsServer.Log += (sender, message) => Console.WriteLine($"[WS] {message}");

            // Answer calls that still use a tool's old name
            httpServer.UnknownToolHandler = AnswerUnknownToolAsync;
            tcpServer.UnknownToolHandler = AnswerUnknownToolAsync;
            wsServer.UnknownToolHandler = AnswerUnknownToolAsync;

            // Register custom tools on HTTP server (uses RegisterTool for MCP protocol)
            RegisterHttpTools(httpServer);

            // Register custom methods on TCP server
            RegisterTcpMethods(tcpServer);

            // Register custom methods on WebSocket server
            RegisterWebSocketMethods(wsServer);

            try
            {
                // Start all servers in parallel
                Task httpTask = Task.Run(async () => await httpServer.StartAsync(cts.Token).ConfigureAwait(false));
                Task tcpTask = Task.Run(async () => await tcpServer.StartAsync(cts.Token).ConfigureAwait(false));
                Task wsTask = Task.Run(async () => await wsServer.StartAsync(cts.Token).ConfigureAwait(false));

                // Wait for cancellation
                await Task.WhenAll(httpTask, tcpTask, wsTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Servers stopped by user");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Server error: {ex.Message}");
                Environment.Exit(1);
            }
            finally
            {
                httpServer.Dispose();
                tcpServer.Dispose();
                wsServer.Dispose();
            }

            Console.WriteLine("=== Servers Stopped ===");
        }

        private static void RegisterHttpTools(McpHttpServer server)
        {
            server.RegisterTool(
                "generateRandomNumber",
                "Generates a random number between the specified minimum and maximum values (inclusive)",
                new
                {
                    type = "object",
                    properties = new
                    {
                        min = new { type = "integer", description = "Minimum value (inclusive)" },
                        max = new { type = "integer", description = "Maximum value (inclusive)" }
                    },
                    required = new[] { "min", "max" }
                },
                _GenerateRandomNumberHandler);

            server.RegisterTool(
                "add",
                "Adds two numbers together and returns the result",
                new
                {
                    type = "object",
                    properties = new
                    {
                        a = new { type = "number", description = "First number" },
                        b = new { type = "number", description = "Second number" }
                    },
                    required = new[] { "a", "b" }
                },
                _AddHandler);

            server.RegisterTool(
                "multiply",
                "Multiplies two numbers together and returns the result",
                new
                {
                    type = "object",
                    properties = new
                    {
                        a = new { type = "number", description = "First number" },
                        b = new { type = "number", description = "Second number" }
                    },
                    required = new[] { "a", "b" }
                },
                _MultiplyHandler);

            server.RegisterTool(
                "divide",
                "Divides the first number by the second number and returns the result",
                new
                {
                    type = "object",
                    properties = new
                    {
                        a = new { type = "number", description = "Numerator" },
                        b = new { type = "number", description = "Denominator (cannot be zero)" }
                    },
                    required = new[] { "a", "b" }
                },
                _DivideHandler);

            server.RegisterTool(
                "subtract",
                "Subtracts the second number from the first number and returns the result",
                new
                {
                    type = "object",
                    properties = new
                    {
                        a = new { type = "number", description = "First number" },
                        b = new { type = "number", description = "Second number" }
                    },
                    required = new[] { "a", "b" }
                },
                _SubtractHandler);

            server.RegisterTool(
                "greet",
                "Generates a greeting message for the specified name",
                new
                {
                    type = "object",
                    properties = new
                    {
                        name = new { type = "string", description = "Name of the person to greet" }
                    },
                    required = new[] { "name" }
                },
                _GreetHandler);

            server.RegisterTool(
                "getTime",
                "Returns the current UTC time in ISO format",
                new
                {
                    type = "object",
                    properties = new { },
                    required = new string[] { }
                },
                _GetTimeHandler);

            server.RegisterTool(
                "echo",
                "Echoes back the provided message",
                new
                {
                    type = "object",
                    properties = new
                    {
                        message = new { type = "string", description = "The message to echo back" }
                    },
                    required = new[] { "message" }
                },
                _EchoHandler);

            server.RegisterTool(
                "slowCompute",
                "Performs a slow computation (demonstrates async handler with cancellation support)",
                new
                {
                    type = "object",
                    properties = new
                    {
                        value = new { type = "number", description = "The input value to square" }
                    },
                    required = new[] { "value" }
                },
                _SlowComputeHandler);

            server.RegisterTool(
                "addStructured",
                "Adds two numbers and returns structured content",
                new
                {
                    type = "object",
                    properties = new
                    {
                        a = new { type = "number", description = "First number" },
                        b = new { type = "number", description = "Second number" }
                    },
                    required = new[] { "a", "b" }
                },
                new
                {
                    type = "object",
                    properties = new
                    {
                        total = new { type = "number", description = "The sum" }
                    },
                    required = new[] { "total" }
                },
                args =>
                {
                    double a = args?.GetDouble("a") ?? 0;
                    double b = args?.GetDouble("b") ?? 0;
                    return McpToolCallResult.FromStructured(new { total = a + b });
                });

            server.RegisterResource(
                "voltaic://sample/status",
                "status",
                "text/plain",
                () => new McpReadResourceResult
                {
                    Contents = new List<object>
                    {
                        new McpTextResourceContents
                        {
                            Uri = "voltaic://sample/status",
                            MimeType = "text/plain",
                            Text = "Sample server is running"
                        }
                    }
                });

            server.RegisterResourceTemplate(
                "voltaic://sample/{name}",
                "sample-item",
                "text/plain",
                uri => new McpReadResourceResult
                {
                    Contents = new List<object>
                    {
                        new McpTextResourceContents
                        {
                            Uri = uri,
                            MimeType = "text/plain",
                            Text = $"Dynamic sample resource for {uri}"
                        }
                    }
                });

            server.RegisterPrompt(
                "summarize",
                "Creates a short summary prompt for a topic",
                new[]
                {
                    new McpPromptArgument
                    {
                        Name = "topic",
                        Description = "Topic to summarize",
                        Required = true
                    }
                },
                args =>
                {
                    string topic = args?.GetString("topic") ?? "the topic";

                    return new McpGetPromptResult
                    {
                        Description = "Summary prompt",
                        Messages = new List<McpPromptMessage>
                        {
                            new McpPromptMessage
                            {
                                Role = "user",
                                Content = new McpTextContent
                                {
                                    Text = $"Summarize {topic} in three bullets."
                                }
                            }
                        }
                    };
                });

            server.RegisterCompletionProvider(
                "ref/prompt",
                "summarize",
                "topic",
                (request, token) => Task.FromResult(new McpCompleteResult
                {
                    Completion = new McpCompletion
                    {
                        Values = new List<string>
                        {
                            "Voltaic",
                            "Model Context Protocol",
                            "JSON-RPC"
                        }
                        .Where(value => value.StartsWith(request.Argument.Value, StringComparison.OrdinalIgnoreCase))
                        .Take(100)
                        .ToList()
                    }
                }));
        }

        private static void RegisterTcpMethods(McpTcpServer server)
        {
            // generateRandomNumber method
            server.RegisterMethod("generateRandomNumber", (args) =>
            {
                int min = 0;
                int max = 100;

                if ((args?.HasValue ?? false))
                {
                    min = (int)(args?.GetInt64("min") ?? min);
                    max = (int)(args?.GetInt64("max") ?? max);
                }

                Random random = new Random();
                return random.Next(min, max + 1);
            });

            // add method
            server.RegisterMethod("add", (args) =>
            {
                double a = 0;
                double b = 0;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                return a + b;
            });

            // multiply method
            server.RegisterMethod("multiply", (args) =>
            {
                double a = 0;
                double b = 0;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                return a * b;
            });

            // divide method
            server.RegisterMethod("divide", (args) =>
            {
                double a = 0;
                double b = 1;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                if (b == 0)
                    throw new ArgumentException("Division by zero is not allowed");

                return a / b;
            });

            // subtract method
            server.RegisterMethod("subtract", (args) =>
            {
                double a = 0;
                double b = 0;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                return a - b;
            });

            // greet method
            server.RegisterMethod("greet", (args) =>
            {
                string name = "World";

                name = args?.GetString("name") ?? "World";

                return $"Hello, {name}!";
            });

            // getTime method
            server.RegisterMethod("getTime", (_) => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));

            // echo method
            server.RegisterMethod("echo", (args) =>
            {
                return args?.GetString("message") ?? "empty";
            });

            // async method with cancellation support
            server.RegisterMethod("slowCompute", _SlowComputeHandler);
        }

        private static void RegisterWebSocketMethods(McpWebsocketsServer server)
        {
            // generateRandomNumber method
            server.RegisterMethod("generateRandomNumber", (args) =>
            {
                int min = 0;
                int max = 100;

                if ((args?.HasValue ?? false))
                {
                    min = (int)(args?.GetInt64("min") ?? min);
                    max = (int)(args?.GetInt64("max") ?? max);
                }

                Random random = new Random();
                return random.Next(min, max + 1);
            });

            // add method
            server.RegisterMethod("add", (args) =>
            {
                double a = 0;
                double b = 0;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                return a + b;
            });

            // multiply method
            server.RegisterMethod("multiply", (args) =>
            {
                double a = 0;
                double b = 0;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                return a * b;
            });

            // divide method
            server.RegisterMethod("divide", (args) =>
            {
                double a = 0;
                double b = 1;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                if (b == 0)
                    throw new ArgumentException("Division by zero is not allowed");

                return a / b;
            });

            // subtract method
            server.RegisterMethod("subtract", (args) =>
            {
                double a = 0;
                double b = 0;

                if ((args?.HasValue ?? false))
                {
                    a = args?.GetDouble("a") ?? a;
                    b = args?.GetDouble("b") ?? b;
                }

                return a - b;
            });

            // greet method
            server.RegisterMethod("greet", (args) =>
            {
                string name = "World";

                name = args?.GetString("name") ?? "World";

                return $"Hello, {name}!";
            });

            // getTime method
            server.RegisterMethod("getTime", (_) => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"));

            // echo method
            server.RegisterMethod("echo", (args) =>
            {
                return args?.GetString("message") ?? "empty";
            });

            // async method with cancellation support
            server.RegisterMethod("slowCompute", _SlowComputeHandler);
        }
    }
}
