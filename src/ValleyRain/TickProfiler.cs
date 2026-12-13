#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ValleyRain
{
    /// <summary>
    /// Per-tick stage timing. Every slow tick logs which stages consumed the time, and five slow
    /// ticks in a row raise an alert so operators see a degrading world before players complain.
    /// </summary>
    internal static class TickProfiler
    {
        private static readonly Dictionary<string, double> StageMs = new(StringComparer.Ordinal);
        private static string? _currentStage;
        private static long _currentStart;
        private static long _lastReportMs;
        private static long _lastAlertMs;
        private static int _slowStreak;

        public static void Begin()
        {
            StageMs.Clear();
            _currentStage = null;
        }

        public static void Start(string stage)
        {
            _currentStage = stage;
            _currentStart = Stopwatch.GetTimestamp();
        }

        public static void Stop()
        {
            if (_currentStage == null)
                return;

            double ms = (Stopwatch.GetTimestamp() - _currentStart) * 1000.0 / Stopwatch.Frequency;
            StageMs[_currentStage] = StageMs.TryGetValue(_currentStage, out double accumulator) ? accumulator + ms : ms;
            _currentStage = null;
        }

        /// <summary>Slowest stages of the current tick, e.g. <c>locations 42.1ms，network 12.0ms</c>.</summary>
        public static string DescribeSlowest(int count = 3)
        {
            if (StageMs.Count == 0)
                return "（未采集）";

            return string.Join("，", StageMs
                .OrderByDescending(pair => pair.Value)
                .Take(count)
                .Select(pair => $"{pair.Key} {pair.Value:F1}ms"));
        }

        /// <summary>Called once per tick after the slow-tick log so alerts are raised only on real runs.</summary>
        public static void ReportSlowTick(double totalMs, long nowMs, int slowThresholdMs)
        {
            if (slowThresholdMs <= 0 || totalMs < slowThresholdMs)
            {
                _slowStreak = 0;
                return;
            }

            _slowStreak++;

            if (nowMs - _lastReportMs >= 10_000)
            {
                _lastReportMs = nowMs;
                Log.Warn("Diagnostics", $"慢 tick 归因（{totalMs:F1} ms）：{DescribeSlowest()}");
            }

            if (_slowStreak >= 5 && nowMs - _lastAlertMs >= 60_000)
            {
                _lastAlertMs = nowMs;
                Log.Error("Alert",
                    $"连续 {_slowStreak} 个慢 tick（最近 {totalMs:F1} ms，阈值 {slowThresholdMs} ms）；" +
                    $"最慢阶段：{DescribeSlowest()}");
            }
        }
    }
}
