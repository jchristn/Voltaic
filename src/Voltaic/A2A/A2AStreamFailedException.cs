namespace Voltaic.A2A
{
    using System;

    /// <summary>
    /// Wraps an error that ended an HTTP+JSON stream after its headers were sent, when the only way left to report it is to
    /// close the connection.
    /// </summary>
    internal sealed class A2AStreamFailedException : Exception
    {
        internal A2AStreamFailedException(Exception cause)
            : base(cause.Message, cause)
        {
            Cause = cause;
        }

        internal Exception Cause { get; }
    }
}
