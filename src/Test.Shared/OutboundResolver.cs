namespace Test.Shared
{
    using System;
    using System.Net;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;

    /// <summary>
    /// Replaces how an <see cref="OutboundAddressPolicy"/> resolves host names, so that tests need no DNS.
    /// </summary>
    internal static class OutboundResolver
    {
        public static void Use(OutboundAddressPolicy policy, params IPAddress[] addresses)
        {
            Func<string, CancellationToken, Task<IPAddress[]>> resolver = (host, token) => Task.FromResult(addresses);
            typeof(OutboundAddressPolicy).GetProperty("Resolver", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(policy, resolver);
        }
    }
}
