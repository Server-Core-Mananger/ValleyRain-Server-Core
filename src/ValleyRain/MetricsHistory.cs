#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace ValleyRain
{
    /// <summary>Rolling one-hour sample of TPS/players/memory/network for the dashboard charts.</summary>
    internal static class MetricsHistory
    {
        private const int MaxSamples = 360;
        private const long SampleIntervalMs = 10_000;

        public sealed class Sample
        {
            public long TimestampMs { get; init; }
            public int Players { get; init; }
            public double TickMs { get; init; }
            public double MemoryMb { get; init; }
            public double SentKBps { get; init; }
            public double ReceivedKBps { get; init; }
        }

        private static readonly object Sync = new();
        private static readonly List<Sample> Samples = new();
        private static long _lastSampleMs = -1;

        /// <summary>Called from the simulation thread.</summary>
        public static void Tick(long nowMs)
        {
            if (_lastSampleMs >= 0 && nowMs - _lastSampleMs < SampleIntervalMs)
                return;
            _lastSampleMs = nowMs;

            HeadlessGameServer? server = Program.ActiveServer;
            double memoryMb = 0;
            try
            {
                using Process process = Process.GetCurrentProcess();
                memoryMb = process.WorkingSet64 / 1024.0 / 1024.0;
            }
            catch
            {
            }

            var sample = new Sample
            {
                TimestampMs = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                Players = server?.ActivePeerCount ?? 0,
                TickMs = SimulationLoop.AverageTickMs,
                MemoryMb = memoryMb,
                SentKBps = server?.LastSentKBps ?? 0,
                ReceivedKBps = server?.LastReceivedKBps ?? 0
            };

            lock (Sync)
            {
                Samples.Add(sample);
                if (Samples.Count > MaxSamples)
                    Samples.RemoveRange(0, Samples.Count - MaxSamples);
            }
        }

        public static Sample[] Snapshot()
        {
            lock (Sync)
            {
                return Samples.ToArray();
            }
        }
    }
}
