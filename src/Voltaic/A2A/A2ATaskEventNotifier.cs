namespace Voltaic.A2A
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Channels;
    using Voltaic.Core;

    internal sealed class A2ATaskEventNotifier
    {
        private readonly object _Lock = new object();
        private readonly Dictionary<string, List<Channel<StreamResponse>>> _Channels = new Dictionary<string, List<Channel<StreamResponse>>>(StringComparer.Ordinal);

        public Channel<StreamResponse> CreateChannel(string taskId)
        {
            Channel<StreamResponse> channel = Channel.CreateUnbounded<StreamResponse>();
            lock (_Lock)
            {
                if (!_Channels.TryGetValue(taskId, out List<Channel<StreamResponse>>? channels))
                {
                    channels = new List<Channel<StreamResponse>>();
                    _Channels[taskId] = channels;
                }

                channels.Add(channel);
            }

            return channel;
        }

        public void RemoveChannel(string taskId, Channel<StreamResponse> channel)
        {
            lock (_Lock)
            {
                if (_Channels.TryGetValue(taskId, out List<Channel<StreamResponse>>? channels))
                {
                    channels.Remove(channel);
                    if (channels.Count == 0)
                    {
                        _Channels.Remove(taskId);
                    }
                }
            }
        }

        public void Notify(string taskId, StreamResponse response)
        {
            List<Channel<StreamResponse>> channels;
            lock (_Lock)
            {
                if (!_Channels.TryGetValue(taskId, out List<Channel<StreamResponse>>? existing))
                {
                    return;
                }

                channels = existing.ToList();
            }

            foreach (Channel<StreamResponse> channel in channels)
            {
                channel.Writer.TryWrite(response);
            }
        }
    }
}
