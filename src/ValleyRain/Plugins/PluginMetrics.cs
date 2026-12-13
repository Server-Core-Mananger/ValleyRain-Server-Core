#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;

namespace ValleyRain
{
    /// <summary>
    /// Cross-plugin service registry. A plugin registers an object under a well-known name
    /// (or under a contract type); other plugins resolve it with <see cref="Get{T}(string)"/>
    /// or <see cref="Get{T}()"/>. Unloading a plugin removes every service it registered so
    /// hot reload never leaves stale instances behind.
    /// </summary>
    public interface IPluginServiceRegistry
    {
        /// <summary>Registers a service; returns false when the name is already taken.</summary>
        bool Register(string name, object service);

        /// <summary>
        /// 按契约类型注册服务（内部键为 <c>contract:接口全名</c>）。
        /// 双方必须引用同一份 <c>plugins/.shared</c> 契约程序集，类型标识才一致。
        /// </summary>
        bool Register<T>(T service) where T : class;

        object? Get(string name);
        T? Get<T>(string name) where T : class;

        /// <summary>按契约类型取服务；null 表示没有提供者，或双方类型标识不一致。</summary>
        T? Get<T>() where T : class;

        bool TryGet<T>(string name, out T? service) where T : class;
        bool TryGet<T>(out T? service) where T : class;
        bool Remove(string name);
        bool Remove<T>() where T : class;

        /// <summary>Names of every registered service (sorted).</summary>
        IReadOnlyList<string> Names { get; }
    }

    /// <summary>Read-only runtime counters for one plugin.</summary>
    public interface IPluginMetrics
    {
        string PluginName { get; }
        double LoadMilliseconds { get; }
        DateTime LoadedAt { get; }

        long EventCount { get; }
        long EventErrors { get; }
        double EventMilliseconds { get; }

        long CommandCount { get; }
        long CommandErrors { get; }
        double CommandMilliseconds { get; }

        long TaskRuns { get; }
        long TaskErrors { get; }
        double TaskMilliseconds { get; }

        string? LastError { get; }
        DateTime? LastErrorAt { get; }
    }

    internal sealed class PluginServices : IPluginServiceRegistry, IDisposable
    {
        private sealed class Entry
        {
            public string Owner = "";
            public object Service = null!;
        }

        private static readonly Dictionary<string, Entry> Shared = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new();

        /// <summary>类型化服务的键前缀，后接契约接口的 <see cref="Type.FullName"/>。</summary>
        internal const string TypedPrefix = "contract:";

        private readonly string _plugin;

        public PluginServices(string pluginName)
        {
            _plugin = pluginName;
        }

        public bool Register(string name, object service)
        {
            if (string.IsNullOrWhiteSpace(name) || service == null)
                return false;

            return RegisterCore(name, service);
        }

        public bool Register<T>(T service) where T : class
        {
            if (service == null)
                return false;

            return RegisterCore(TypedKey(typeof(T)), service);
        }

        private bool RegisterCore(string key, object service)
        {
            lock (Sync)
            {
                if (Shared.TryGetValue(key, out Entry? existing))
                {
                    if (!string.Equals(existing.Owner, _plugin, StringComparison.OrdinalIgnoreCase))
                        return false;
                    existing.Service = service;
                    return true;
                }

                Shared[key] = new Entry { Owner = _plugin, Service = service };
                return true;
            }
        }

        private static string TypedKey(Type contract) => TypedPrefix + contract.FullName;

        public object? Get(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            lock (Sync)
                return Shared.TryGetValue(name, out Entry? entry) ? entry.Service : null;
        }

        public T? Get<T>(string name) where T : class => Get(name) as T;

        public T? Get<T>() where T : class => Get(TypedKey(typeof(T))) as T;

        public bool TryGet<T>(string name, out T? service) where T : class
        {
            service = Get(name) as T;
            return service != null;
        }

        public bool TryGet<T>(out T? service) where T : class
        {
            service = Get<T>();
            return service != null;
        }

        public bool Remove(string name)
        {
            lock (Sync)
            {
                if (!Shared.TryGetValue(name, out Entry? entry))
                    return false;
                if (!string.Equals(entry.Owner, _plugin, StringComparison.OrdinalIgnoreCase))
                    return false;
                return Shared.Remove(name);
            }
        }

        public bool Remove<T>() where T : class => Remove(TypedKey(typeof(T)));

        /// <summary>供 <c>plugins doctor</c> 输出：已注册的类型化服务（契约全名 ← 提供者）。</summary>
        internal static IReadOnlyList<string> DescribeTypedServices()
        {
            lock (Sync)
            {
                return Shared
                    .Where(pair => pair.Key.StartsWith(TypedPrefix, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => $"{pair.Key.Substring(TypedPrefix.Length)} ← {pair.Value.Owner}")
                    .ToArray();
            }
        }

        public IReadOnlyList<string> Names
        {
            get
            {
                lock (Sync)
                    return Shared.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        /// <summary>供内置「插件服务」面板使用：只返回当前插件自己注册的服务键（含类型化键）。</summary>
        internal IReadOnlyList<string> OwnedNames()
        {
            lock (Sync)
            {
                return Shared
                    .Where(pair => string.Equals(pair.Value.Owner, _plugin, StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        /// <summary>Drops every service owned by this plugin (called on unload).</summary>
        public void Dispose()
        {
            lock (Sync)
            {
                foreach (string name in Shared
                             .Where(pair => string.Equals(pair.Value.Owner, _plugin, StringComparison.OrdinalIgnoreCase))
                             .Select(pair => pair.Key)
                             .ToArray())
                {
                    Shared.Remove(name);
                }
            }
        }
    }

    /// <summary>Per-plugin counters feeding <c>plugins stats</c>, <c>plugins info</c> and the TUI.</summary>
    internal static class PluginMetrics
    {
        private sealed class Counters : IPluginMetrics
        {
            public string PluginName { get; init; } = "";
            public double LoadMilliseconds { get; set; }
            public DateTime LoadedAt { get; set; } = DateTime.Now;
            public long EventCount { get; set; }
            public long EventErrors { get; set; }
            public double EventMilliseconds { get; set; }
            public long CommandCount { get; set; }
            public long CommandErrors { get; set; }
            public double CommandMilliseconds { get; set; }
            public long TaskRuns { get; set; }
            public long TaskErrors { get; set; }
            public double TaskMilliseconds { get; set; }
            public string? LastError { get; set; }
            public DateTime? LastErrorAt { get; set; }
            public Queue<DateTime> ErrorWindow { get; } = new();
            public bool AutoDisabled { get; set; }
        }

        private static readonly Dictionary<string, Counters> All = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Sync = new();
        private static Action<string, string>? _autoDisableHandler;

        /// <summary>Called once when a plugin crosses the error threshold (on the calling thread).</summary>
        public static void SetAutoDisableHandler(Action<string, string>? handler)
        {
            lock (Sync)
                _autoDisableHandler = handler;
        }

        public static void Register(string plugin)
        {
            lock (Sync)
                All[plugin] = new Counters { PluginName = plugin };
        }

        public static void RecordLoad(string plugin, double milliseconds)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.LoadMilliseconds = milliseconds;
        }

        public static void RecordLoadError(string plugin, double milliseconds, Exception exception)
        {
            lock (Sync)
            {
                if (!All.TryGetValue(plugin, out Counters? counters))
                    return;
                counters.LoadMilliseconds = milliseconds;
                counters.LastError = exception.Message;
                counters.LastErrorAt = DateTime.Now;
            }
        }

        public static void RecordEvent(string plugin)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.EventCount++;
        }

        public static void RecordEventError(string plugin, Exception exception) =>
            RecordError(plugin, exception, counters => counters.EventErrors++);

        public static void RecordEventDuration(string plugin, double milliseconds)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.EventMilliseconds += milliseconds;
        }

        public static void RecordCommand(string plugin)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.CommandCount++;
        }

        public static void RecordCommandError(string plugin, Exception exception) =>
            RecordError(plugin, exception, counters => counters.CommandErrors++);

        public static void RecordCommandDuration(string plugin, double milliseconds)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.CommandMilliseconds += milliseconds;
        }

        public static void RecordTask(string plugin)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.TaskRuns++;
        }

        public static void RecordTaskError(string plugin, Exception exception) =>
            RecordError(plugin, exception, counters => counters.TaskErrors++);

        public static void RecordTaskDuration(string plugin, double milliseconds)
        {
            lock (Sync)
                if (All.TryGetValue(plugin, out Counters? counters))
                    counters.TaskMilliseconds += milliseconds;
        }

        private static void RecordError(string plugin, Exception exception, Action<Counters> bump)
        {
            string? autoDisableReason = null;
            lock (Sync)
            {
                if (!All.TryGetValue(plugin, out Counters? counters))
                    return;
                bump(counters);
                counters.LastError = exception.Message;
                counters.LastErrorAt = DateTime.Now;

                ServerConfig.PluginSection config = ServerConfig.Current.Plugins;
                if (config.AutoDisableOnError && config.ErrorThreshold > 0)
                {
                    DateTime now = DateTime.UtcNow;
                    DateTime cutoff = now.AddSeconds(-Math.Max(1, config.ErrorWindowSeconds));
                    while (counters.ErrorWindow.Count > 0 && counters.ErrorWindow.Peek() < cutoff)
                        counters.ErrorWindow.Dequeue();
                    counters.ErrorWindow.Enqueue(now);

                    if (counters.ErrorWindow.Count >= config.ErrorThreshold && !counters.AutoDisabled)
                    {
                        counters.AutoDisabled = true;
                        autoDisableReason =
                            $"{config.ErrorWindowSeconds}s 内累计 {counters.ErrorWindow.Count} 个错误；最后错误：{exception.Message}";
                    }
                }
            }

            if (autoDisableReason != null)
                _autoDisableHandler?.Invoke(plugin, autoDisableReason);
        }

        public static void Forget(string plugin)
        {
            lock (Sync)
                All.Remove(plugin);
        }

        public static IPluginMetrics? Get(string plugin)
        {
            lock (Sync)
                return All.TryGetValue(plugin, out Counters? counters) ? counters : null;
        }

        public static IPluginMetrics SnapshotOrEmpty(string plugin) =>
            Get(plugin) ?? new Counters { PluginName = plugin };

        public static IReadOnlyList<IPluginMetrics> AllSnapshots()
        {
            lock (Sync)
                return All.Values.OrderBy(counters => counters.PluginName, StringComparer.OrdinalIgnoreCase).Cast<IPluginMetrics>().ToArray();
        }

        public static string Describe(IPluginMetrics metrics)
        {
            string timing = metrics.EventMilliseconds + metrics.CommandMilliseconds + metrics.TaskMilliseconds > 0
                ? $" · 耗时 {(metrics.EventMilliseconds + metrics.CommandMilliseconds + metrics.TaskMilliseconds):0}ms"
                : "";
            if (metrics.LoadMilliseconds > 0)
                return $"加载 {metrics.LoadMilliseconds:0}ms · 事件 {metrics.EventCount}（错误 {metrics.EventErrors}）" +
                       $" · 命令 {metrics.CommandCount}（错误 {metrics.CommandErrors}）" +
                       $" · 任务 {metrics.TaskRuns}（错误 {metrics.TaskErrors}）{timing}";
            return $"事件 {metrics.EventCount}（错误 {metrics.EventErrors}）" +
                   $" · 命令 {metrics.CommandCount}（错误 {metrics.CommandErrors}）" +
                   $" · 任务 {metrics.TaskRuns}（错误 {metrics.TaskErrors}）{timing}";
        }
    }
}
