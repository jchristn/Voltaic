namespace Test.Shared
{
    using Voltaic.Core;

    /// <summary>
    /// A standard <see cref="JsonRpcError"/> factory and the code and message it should produce, for the model suites.
    /// </summary>
    internal sealed class ErrorFactoryCase
    {
        internal ErrorFactoryCase(string name, Func<JsonRpcError> create, int code, string message)
        {
            Name = name;
            Create = create;
            Code = code;
            Message = message;
        }

        internal string Name { get; }

        internal Func<JsonRpcError> Create { get; }

        internal int Code { get; }

        internal string Message { get; }
    }
}
