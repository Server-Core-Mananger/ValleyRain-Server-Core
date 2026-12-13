#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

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
            public Delegate? Filter;
            public EventPriority Priority;
            public bool IgnoreCancelled;
            public bool Once;
            public bool Async;
            public bool Disposed;

            private int _slowStreak;

            public void Dispose() => PluginEventBus.Remove(this);

            /// <summary>
            /// Circuit breaker: warns on slow callbacks and disables the listener after repeated
            /// overruns so one plugin can never keep dragging the simulation tick.
            /// </summary>
            public void ObserveDuration(double elapsedMs, string eventName)
            {
                if (Disposed)
                    return;

                int warnMs = ServerConfig.Current?.Diagnostics?.PluginHandlerWarnMs ?? 0;
                if (warnMs <= 0)
                    return;

                if (elapsedMs < warnMs)
                {
                    Interlocked.Exchange(ref _slowStreak, 0);
                    return;
                }

                int streak = Interlocked.Increment(ref _slowStreak);
                if (streak == 1 || streak % 10 == 0)
                {
                    Log.Warn("Plugins",
                        $"'{Owner}' 的 {eventName} 监听器耗时 {elapsedMs:F0} ms（阈值 {warnMs} ms，连续 {streak} 次）。");
                }

                int tripCount = ServerConfig.Current?.Diagnostics?.PluginHandlerTripCount ?? 0;
                if (tripCount > 0 && streak >= tripCount)
                {
                    Log.Error("Alert",
                        $"'{Owner}' 的 {eventName} 监听器连续 {streak} 次超过 {warnMs} ms，已自动停用该监听器。");
                    Dispose();
                }
            }
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<Type, List<Subscription>> Handlers = new();
        private static readonly Dictionary<Type, Subscription[]> SortedCache = new();

        public static IDisposable Subscribe<T>(
            string owner,
            Action<T> handler,
            EventPriority priority = EventPriority.Normal,
            bool ignoreCancelled = false,
            bool once = false,
            Func<T, bool>? filter = null,
            bool async = false)
        {
            if (handler == null)
                throw new ArgumentNullException(nameof(handler));

            var subscription = new Subscription
            {
                Owner = owner,
                EventType = typeof(T),
                Handler = handler,
                Filter = filter,
                Priority = priority,
                IgnoreCancelled = ignoreCancelled,
                Once = once,
                Async = async
            };

            lock (Sync)
            {
                if (!Handlers.TryGetValue(typeof(T), out List<Subscription>? list))
                {
                    list = new List<Subscription>();
                    Handlers[typeof(T)] = list;
                }
                list.Add(subscription);
                SortedCache.Remove(typeof(T));
            }
            return subscription;
        }

        public static void Dispatch<T>(T args) => DispatchInternal(args, asyncOnly: false);

        /// <summary>
        /// Runs <paramref name="args"/> against async subscribers on the thread pool. Synchronous
        /// subscribers are skipped; async handlers must not touch <c>Game1</c>/<c>Farmer</c>
        /// directly and should queue work back through the scheduler.
        /// </summary>
        public static Task DispatchAsync<T>(T args) => Task.Run(() => DispatchInternal(args, asyncOnly: true));

        private static void DispatchInternal<T>(T args, bool asyncOnly)
        {
            Subscription[] targets;
            lock (Sync)
            {
                if (!Handlers.TryGetValue(typeof(T), out List<Subscription>? list) || list.Count == 0)
                    return;

                if (!SortedCache.TryGetValue(typeof(T), out Subscription[]? cached))
                {
                    cached = list
                        .OrderBy(subscription => subscription.Priority)
                        .ToArray();
                    SortedCache[typeof(T)] = cached;
                }
                targets = cached;
            }

            foreach (Subscription subscription in targets)
            {
                if (subscription.Disposed || subscription.Async != asyncOnly)
                    continue;
                if (subscription.IgnoreCancelled &&
                    args is ICancellableEvent cancellable &&
                    cancellable.Cancel)
                {
                    continue;
                }

                if (subscription.Filter != null)
                {
                    bool accepted;
                    try
                    {
                        accepted = ((Func<T, bool>)subscription.Filter)(args);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Plugins",
                            $"'{subscription.Owner}' 的 {typeof(T).Name} 过滤器抛异常，已跳过该监听器：{ex.Message}");
                        continue;
                    }
                    if (!accepted)
                        continue;
                }

                PluginMetrics.RecordEvent(subscription.Owner);
                long start = Stopwatch.GetTimestamp();
                long allocStart = GC.GetAllocatedBytesForCurrentThread();
                bool failed = false;
                try
                {
                    ((Action<T>)subscription.Handler)(args);
                }
                catch (Exception ex)
                {
                    failed = true;
                    PluginMetrics.RecordEventError(subscription.Owner, ex);
                    Log.Error("Plugins", $"'{subscription.Owner}' listener for {typeof(T).Name} threw an exception", ex);
                }
                finally
                {
                    double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - allocStart;
                    PluginMetrics.RecordEventDuration(subscription.Owner, elapsed);
                    PluginProfiler.Record(subscription.Owner, PluginActivityKind.Event, typeof(T).Name, elapsed, failed, allocated);
                    subscription.ObserveDuration(elapsed, typeof(T).Name);
                    if (subscription.Once)
                        subscription.Dispose();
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
                    SortedCache.Remove(subscription.EventType);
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

    /// <summary>Ready-made filters for the common "only this player / location" cases.</summary>
    public static class EventFilters
    {
        public static Func<PlayerEventArgs, bool> Player(string name) =>
            args => string.Equals(args.PlayerName, name, StringComparison.OrdinalIgnoreCase);

        public static Func<ChatMessageEventArgs, bool> ChatFrom(string name) =>
            args => string.Equals(args.PlayerName, name, StringComparison.OrdinalIgnoreCase);

        /// <summary>Matches events whose destination location equals <paramref name="location"/>.</summary>
        public static Func<PlayerLocationChangedEventArgs, bool> Location(string location) =>
            args => string.Equals(args.ToLocation, location, StringComparison.OrdinalIgnoreCase);

        public static Func<PlayerWarpedEventArgs, bool> WarpTo(string location) =>
            args => string.Equals(args.ToLocation, location, StringComparison.OrdinalIgnoreCase);
    }
}
