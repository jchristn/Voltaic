namespace Test.Shared
{
    using System.Text;
    using Touchstone.Core;
    using Voltaic.Core;
    using Voltaic.Mcp;
    public static class MessageFramingSuites
    {
        public static TestSuiteDescriptor Framing()
        {
            const string suiteId = "MessageFraming";

            return new TestSuiteDescriptor(
                suiteId,
                "Message Framing API",
                new List<TestCaseDescriptor>
                {
                    Case(suiteId, "CreateBuffer", "CreateBuffer returns reusable default buffer", ct =>
                    {
                        byte[] buffer = MessageFraming.CreateBuffer();
                        TestAssert.Equal(4096, buffer.Length);
                        return Task.CompletedTask;
                    }),

                    Case(suiteId, "WriteMessageWithoutContentType", "WriteMessageAsync writes required Content-Length header", async ct =>
                    {
                        using MemoryStream stream = new MemoryStream();
                        await MessageFraming.WriteMessageAsync(stream, "{\"ok\":true}", token: ct).ConfigureAwait(false);
                        string wire = Encoding.UTF8.GetString(stream.ToArray());

                        TestAssert.True(wire.StartsWith("Content-Length: 11\r\n\r\n"), "Wire message should include content length and header delimiter.");
                        TestAssert.True(wire.EndsWith("{\"ok\":true}"), "Wire message should include body.");
                    }),

                    Case(suiteId, "WriteMessageWithContentType", "WriteMessageAsync includes optional Content-Type header", async ct =>
                    {
                        using MemoryStream stream = new MemoryStream();
                        await MessageFraming.WriteMessageAsync(stream, "{}", "application/json", ct).ConfigureAwait(false);
                        string wire = Encoding.UTF8.GetString(stream.ToArray());

                        TestAssert.True(wire.Contains("Content-Type: application/json\r\n"), "Wire message should include content type.");
                    }),

                    Case(suiteId, "ReadFrame", "ReadFrameAsync reads a complete framed message", async ct =>
                    {
                        string body = "{\"jsonrpc\":\"2.0\"}";
                        byte[] bytes = Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}");
                        using MemoryStream stream = new MemoryStream(bytes);
                        byte[] buffer = MessageFraming.CreateBuffer();

                        MessageFrameReadResult frame = await MessageFraming.ReadFrameAsync(stream, buffer, 0, 0, ct).ConfigureAwait(false);
                        TestAssert.Equal(body, frame.Message);
                        TestAssert.True(Object.ReferenceEquals(buffer, frame.Buffer), "A message that fits should keep the caller's buffer.");
                        TestAssert.Equal(bytes.Length, frame.NewOffset);
                        TestAssert.Equal(0, frame.NewCount);
                    }),

                    Case(suiteId, "ReadMessage", "The obsolete ReadMessageAsync still returns the message and buffer state", async ct =>
                    {
                        string body = "{\"jsonrpc\":\"2.0\"}";
                        byte[] bytes = Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}");
                        using MemoryStream stream = new MemoryStream(bytes);
                        byte[] buffer = MessageFraming.CreateBuffer();

#pragma warning disable CS0618 // ReadMessageAsync is obsolete; this case keeps the deprecated API covered until it is removed.
                        string? message = (await MessageFraming.ReadMessageAsync(stream, buffer, 0, 0, ct).ConfigureAwait(false)).message;
                        using MemoryStream ended = new MemoryStream(Array.Empty<byte>());
                        int endedCount = (await MessageFraming.ReadMessageAsync(ended, buffer, 0, 0, ct).ConfigureAwait(false)).newCount;
#pragma warning restore CS0618
                        TestAssert.Equal(body, message);
                        TestAssert.Equal(0, endedCount);
                    }),

                    Case(suiteId, "FrameReadResultValidatesArguments", "MessageFrameReadResult exposes its values and rejects invalid ones", ct =>
                    {
                        byte[] buffer = new byte[8];
                        MessageFrameReadResult result = new MessageFrameReadResult("{}", buffer, 2, 3);
                        TestAssert.Equal("{}", result.Message);
                        TestAssert.True(Object.ReferenceEquals(buffer, result.Buffer), "The buffer should not be copied.");
                        TestAssert.Equal(2, result.NewOffset);
                        TestAssert.Equal(3, result.NewCount);
                        TestAssert.Null(new MessageFrameReadResult(null, buffer, 0, 0).Message, "A null message is allowed.");

                        TestAssert.Throws<ArgumentNullException>(() => new MessageFrameReadResult("{}", null!, 0, 0), "A null buffer should fail.");
                        TestAssert.Throws<ArgumentOutOfRangeException>(() => new MessageFrameReadResult("{}", buffer, -1, 0), "A negative offset should fail.");
                        TestAssert.Throws<ArgumentOutOfRangeException>(() => new MessageFrameReadResult("{}", buffer, 0, -1), "A negative count should fail.");
                        return Task.CompletedTask;
                    }),

                    Case(suiteId, "ReadMultipleMessages", "ReadFrameAsync preserves buffered second message", async ct =>
                    {
                        string first = "{\"id\":1}";
                        string second = "{\"id\":2}";
                        string wire = Frame(first) + Frame(second);
                        using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
                        byte[] buffer = MessageFraming.CreateBuffer();

                        MessageFrameReadResult frame1 = await MessageFraming.ReadFrameAsync(stream, buffer, 0, 0, ct).ConfigureAwait(false);
                        string? message1 = frame1.Message;
                        byte[] buffer1 = frame1.Buffer;
                        int offset1 = frame1.NewOffset;
                        int count1 = frame1.NewCount;
                        MessageFrameReadResult frame2 = await MessageFraming.ReadFrameAsync(stream, buffer1, offset1, count1, ct).ConfigureAwait(false);
                        string? message2 = frame2.Message;
                        int offset2 = frame2.NewOffset;
                        int count2 = frame2.NewCount;

                        TestAssert.Equal(first, message1);
                        TestAssert.Equal(second, message2);
                        TestAssert.Equal(0, count2);
                        TestAssert.True(offset2 >= 0, "Offset should remain valid.");
                    }),

                    Case(suiteId, "ReadInvalidHeader", "ReadFrameAsync rejects missing Content-Length", async ct =>
                    {
                        using MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes("Bad: 1\r\n\r\n{}"));
                        await TestAssert.ThrowsAsync<InvalidDataException>(
                            () => MessageFraming.ReadFrameAsync(stream, MessageFraming.CreateBuffer(), 0, 0, ct),
                            "Missing content length should fail.").ConfigureAwait(false);
                    }),
                });
        }

        private static TestCaseDescriptor Case(
            string suiteId,
            string caseId,
            string displayName,
            Func<CancellationToken, Task> executeAsync)
        {
            return new TestCaseDescriptor(suiteId, caseId, displayName, executeAsync, new[] { "api", "framing" });
        }

        private static string Frame(string body)
        {
            return $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
        }
    }
}
