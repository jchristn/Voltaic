namespace Voltaic.A2A
{
    /// <summary>
    /// The call names an agent that does not exist, or that the resolver does not show to the caller. HTTP hosts answer 404
    /// and gRPC answers NOT_FOUND.
    /// </summary>
    internal sealed class A2AAgentNotFoundException : A2AProtocolException
    {
        internal A2AAgentNotFoundException()
            : base(A2AErrorCode.InvalidRequest, "Agent not found.")
        {
        }
    }
}
