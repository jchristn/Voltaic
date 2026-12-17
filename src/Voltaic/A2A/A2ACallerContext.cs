namespace Voltaic.A2A
{
    using System;
    using System.Threading;

    /// <summary>
    /// The call an agent handler is working for, ambient while it runs. An in-process operation the handler starts without a
    /// context acts for that caller, so a handler cannot reach another caller's tasks by accident.
    /// </summary>
    internal sealed class A2ACallerContext
    {
        private static readonly AsyncLocal<A2ACallerContext?> _Current = new AsyncLocal<A2ACallerContext?>();
        private readonly A2AEndpoint _Endpoint;
        private readonly A2ACallContext _Context;

        private A2ACallerContext(A2AEndpoint endpoint, A2ACallContext context)
        {
            _Endpoint = endpoint;
            _Context = context;
        }

        /// <summary>
        /// Makes a call ambient for the rest of the calling asynchronous method. It ends with that method.
        /// </summary>
        internal static void Set(A2AEndpoint endpoint, A2ACallContext context)
        {
            _Current.Value = new A2ACallerContext(endpoint, context);
        }

        /// <summary>
        /// The ambient call as another operation on an endpoint sees it, or null when there is none. Agent IDs and tenants mean
        /// nothing on a different endpoint, so only the caller is carried over there.
        /// </summary>
        internal static A2ACallContext? CurrentFor(A2AEndpoint endpoint)
        {
            A2ACallerContext? current = _Current.Value;
            if (current == null || current._Context.IsHost) return null;
            return ReferenceEquals(current._Endpoint, endpoint) ? current._Context : new A2ACallContext { Caller = current._Context.Caller };
        }
    }
}
