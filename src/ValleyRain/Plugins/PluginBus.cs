#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;

namespace ValleyRain
{
    /// <summary>
    /// Message delivered through <see cref="IPluginMessaging"/>. Payloads are whatever the
    /// publisher passed: prefer strings, primitives or simple DTOs so other plugins can read
    /// them without referencing the publisher assembly.
    /// </summary>
    public sealed class PluginMessage
    {
        internal PluginMessage(string channel, string sender, object? payload)
        {
            Channel = channel;
            SenderPlugin = sender;
            Payload = payload;
        }

        public string Channel { get; }
        public string SenderPlugin { get; }
        public object? Payload { get; }

        public string? PayloadText => Payload as string;
    }

    /// <summary>Simple in-process publish/subscribe channel between plugins.</summary>
    public interface IPluginMessaging
    {
        /// <summary>Sends a message to every subscriber of <paramref name="channel"/> (including itself).</summary>
        int Publish(string channel, object? payload = null);

        /// <summary>Subscribes to a channel; the handler runs synchronously on the publisher's thread.</summary>
        void Subscribe(string channel, Action<PluginMessage> handler);

        void Unsubscribe(string channel, Action<PluginMessage> handler);

        /// <summary>Channels this plugin currently listens to.</summary>
        IReadOnlyList<string> Channels { get; }
    }

    /// <summary>
    /// Server-wide plugin message bus. Subscriptions are tracked per plugin so unloading a
    /// plugin removes exactly its handlers, and one failing subscriber never blocks the rest.
    /// </summary>
    internal static class PluginBus
    {
        private sealed class Subscription
        {
            public string Owner = "";
            public string Channel = "";
            public Action<PluginMessage> Handler = null!;
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<string, List<Subscription>> Channels =
            new(StringComparer.OrdinalIgnoreCase);

        public static void Subscribe(string owner, string channel, Action<PluginMessage> handler)
        {
            if (string.IsNullOrWhiteSpace(channel) || handler == null)
                return;

            lock (Sync)
            {
                if (!Channels.TryGetValue(channel, out List<Subscription>? list))
                {
                    list = new List<Subscription>();
                    Channels[channel] = list;
                }

                list.Add(new Subscription { Owner = owner, Channel = channel, Handler = handler });
            }
        }

        public static bool Unsubscribe(string owner, string channel, Action<PluginMessage> handler)
        {
            lock (Sync)
            {
                if (!Channels.TryGetValue(channel, out List<Subscription>? list))
                    return false;

                int removed = list.RemoveAll(item =>
                    string.Equals(item.Owner, owner, StringComparison.OrdinalIgnoreCase) &&
                    ReferenceEquals(item.Handler, handler));

                if (list.Count == 0)
                    Channels.Remove(channel);
                return removed > 0;
            }
        }

        public static int UnsubscribeAll(string owner)
        {
            lock (Sync)
            {
                int removed = 0;
                var empty = new List<string>();
                foreach (var pair in Channels)
                {
                    removed += pair.Value.RemoveAll(item =>
                        string.Equals(item.Owner, owner, StringComparison.OrdinalIgnoreCase));
                    if (pair.Value.Count == 0)
                        empty.Add(pair.Key);
                }

                foreach (string channel in empty)
                    Channels.Remove(channel);
                return removed;
            }
        }

        public static IReadOnlyList<string> ChannelsOf(string owner)
        {
            lock (Sync)
            {
                var names = new List<string>();
                foreach (var pair in Channels)
                {
                    if (pair.Value.Exists(item => string.Equals(item.Owner, owner, StringComparison.OrdinalIgnoreCase)))
                        names.Add(pair.Key);
                }
                return names;
            }
        }

        public static int Publish(string owner, string channel, object? payload)
        {
            if (string.IsNullOrWhiteSpace(channel))
                return 0;

            Subscription[] targets;
            lock (Sync)
            {
                if (!Channels.TryGetValue(channel, out List<Subscription>? list) || list.Count == 0)
                    return 0;
                targets = list.ToArray();
            }

            var message = new PluginMessage(channel, owner, payload);
            int delivered = 0;
            foreach (Subscription subscription in targets)
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                bool failed = false;
                try
                {
                    subscription.Handler(message);
                    delivered++;
                }
                catch (Exception ex)
                {
                    failed = true;
                    Log.Error("Plugins", $"Plugin '{subscription.Owner}' threw while handling message on '{channel}'", ex);
                }
                finally
                {
                    PluginProfiler.Record(subscription.Owner, PluginActivityKind.Message, channel,
                        System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, failed,
                        GC.GetAllocatedBytesForCurrentThread() - allocStart);
                }
            }
            return delivered;
        }

        /// <summary>Number of live subscriptions across all channels (diagnostics).</summary>
        public static int SubscriptionCount
        {
            get
            {
                lock (Sync)
                {
                    int total = 0;
                    foreach (var pair in Channels)
                        total += pair.Value.Count;
                    return total;
                }
            }
        }
    }

    /// <summary>Plugin-owned view of <see cref="PluginBus"/>.</summary>
    internal sealed class PluginMessaging : IPluginMessaging, IDisposable
    {
        private readonly string _owner;

        public PluginMessaging(string owner)
        {
            _owner = owner;
        }

        public int Publish(string channel, object? payload = null) =>
            PluginBus.Publish(_owner, channel, payload);

        public void Subscribe(string channel, Action<PluginMessage> handler) =>
            PluginBus.Subscribe(_owner, channel, handler);

        public void Unsubscribe(string channel, Action<PluginMessage> handler) =>
            PluginBus.Unsubscribe(_owner, channel, handler);

        public IReadOnlyList<string> Channels => PluginBus.ChannelsOf(_owner);

        public void Dispose() => PluginBus.UnsubscribeAll(_owner);
    }
}
