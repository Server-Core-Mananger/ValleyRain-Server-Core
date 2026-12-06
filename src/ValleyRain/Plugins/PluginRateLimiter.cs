#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;

namespace ValleyRain
{
    /// <summary>
    /// Optional per-plugin sliding-window limits for command execution and chat output.
    /// A limit of 0 in <c>config.json</c> disables the check.
    /// </summary>
    internal static class PluginRateLimiter
    {
        private const long WindowMs = 60_000;
        private static readonly object Sync = new();
        private static readonly Dictionary<string, Queue<long>> Windows =
            new(StringComparer.OrdinalIgnoreCase);

        public static bool Allow(string plugin, string kind, int perMinute)
        {
            if (perMinute <= 0 || string.IsNullOrWhiteSpace(plugin))
                return true;

            long now = Environment.TickCount64;
            long cutoff = now - WindowMs;
            string key = plugin + "|" + kind;

            lock (Sync)
            {
                if (!Windows.TryGetValue(key, out Queue<long>? window))
                {
                    window = new Queue<long>();
                    Windows[key] = window;
                }

                while (window.Count > 0 && window.Peek() < cutoff)
                    window.Dequeue();

                if (window.Count >= perMinute)
                    return false;

                window.Enqueue(now);
                return true;
            }
        }

        public static void Forget(string plugin)
        {
            if (string.IsNullOrWhiteSpace(plugin))
                return;

            lock (Sync)
            {
                foreach (string key in new List<string>(Windows.Keys))
                {
                    if (key.StartsWith(plugin + "|", StringComparison.OrdinalIgnoreCase))
                        Windows.Remove(key);
                }
            }
        }
    }
}
