#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ValleyRain
{
    /// <summary>Paper-style listener priority. Lower priorities run first; Monitor runs last.</summary>
    public enum EventPriority
    {
        Lowest = 0,
        Low = 1,
        Normal = 2,
        High = 3,
        Highest = 4,
        Monitor = 5
    }

    /// <summary>Event args that can be cancelled by a listener.</summary>
    public interface ICancellableEvent
    {
        bool Cancel { get; set; }
    }

    /// <summary>
    /// Priority-aware event bus used by plugin listeners that need ordering, cancellation
    /// awareness or a disposable subscription. The plain <see cref="IPluginEvents"/> C# events
    /// remain available for simple handlers; both receive the same server events.
    /// </summary>
    internal static class PluginEventBus
    {
        private sealed class Subscription : IDisposable
        {
            public string Owner = "";
            public Type EventType = typeof(object);
            public Delegate Handler = null!;
            public EventPriority Priority;
            public bool IgnoreCancelled;
            public bool Disposed;

            public void Dispose() => PluginEventBus.Remove(this);
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<Type, List<Subscription>> Handlers = new();

        public static IDisposable Subscribe<T>(
            string owner,
            Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false)
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            var subscription = new Subscription
            {
                Owner = owner,
                EventType = typeof(T),
                Handler = handler,
                Priority = priority,
                IgnoreCancelled = ignoreCancelled
            };

            lock (Sync)
            {
                if (!Handlers.TryGetValue(typeof(T), out List<Subscription>? list))
                {
                    list = new List<Subscription>();
                    Handlers[typeof(T)] = list;
                }
                list.Add(subscription);
            }
            return subscription;
        }

        public static void Dispatch<T>(T args)
        {
            Subscription[] targets;
            lock (Sync)
            {
                if (!Handlers.TryGetValue(typeof(T), out List<Subscription>? list) || list.Count == 0)
                    return;
                targets = list
                    .OrderBy(subscription => subscription.Priority)
                    .ToArray();
            }

            foreach (Subscription subscription in targets)
            {
                if (subscription.Disposed)
                    continue;
                if (subscription.IgnoreCancelled &&
                    args is ICancellableEvent cancellable &&
                    cancellable.Cancel)
                {
                    continue;
                }

                PluginMetrics.RecordEvent(subscription.Owner);
                long start = Stopwatch.GetTimestamp();
                try
                {
                    ((Action<T>)subscription.Handler)(args);
                }
                catch (Exception ex)
                {
                    PluginMetrics.RecordEventError(subscription.Owner, ex);
                    Log.Error("Plugins", $"'{subscription.Owner}' listener for {typeof(T).Name} threw an exception", ex);
                }
                finally
                {
                    PluginMetrics.RecordEventDuration(subscription.Owner, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }
            }
        }

        private static void Remove(Subscription subscription)
        {
            lock (Sync)
            {
                subscription.Disposed = true;
                if (Handlers.TryGetValue(subscription.EventType, out List<Subscription>? list))
                {
                    list.Remove(subscription);
                    if (list.Count == 0)
                        Handlers.Remove(subscription.EventType);
                }
            }
        }

        public static int Count
        {
            get
            {
                lock (Sync)
                    return Handlers.Values.Sum(list => list.Count);
            }
        }

        public static int CountFor(string owner)
        {
            lock (Sync)
            {
                return Handlers.Values.Sum(list =>
                    list.Count(subscription =>
                        string.Equals(subscription.Owner, owner, StringComparison.OrdinalIgnoreCase)));
            }
        }
    }
}
