#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;

namespace ValleyRain
{
    /// <summary>
    /// Per-plugin timers. Interval jobs run on the simulation thread from
    /// <see cref="Tick"/>; daily jobs run when the server rolls into a new day.
    /// All jobs of a plugin are cancelled when it unloads.
    /// </summary>
    internal static class PluginScheduler
    {
        private sealed class Job
        {
            public Guid Id;
            public string Plugin = "";
            public long IntervalMs;
            public long NextRunMs;
            public bool RunOnce;
            public Action Action = () => { };
        }

        private sealed class DailyJob
        {
            public Guid Id;
            public string Plugin = "";
            public Action Action = () => { };
        }

        private static readonly List<Job> _jobs = new();
        private static readonly List<DailyJob> _daily = new();
        private static bool _hooked;

        public static int CountFor(string plugin) =>
            _jobs.Count(job => job.Plugin == plugin) + _daily.Count(job => job.Plugin == plugin);

        public static Guid Schedule(string plugin, TimeSpan interval, Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            long ms = Math.Max(50, (long)interval.TotalMilliseconds);
            var job = new Job
            {
                Id = Guid.NewGuid(),
                Plugin = plugin,
                IntervalMs = ms,
                NextRunMs = Environment.TickCount64 + ms,
                Action = action
            };
            _jobs.Add(job);
            return job.Id;
        }

        public static Guid ScheduleDaily(string plugin, Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            HookDayStarted();
            var job = new DailyJob { Id = Guid.NewGuid(), Plugin = plugin, Action = action };
            _daily.Add(job);
            return job.Id;
        }

        /// <summary>Schedules an action that runs once after the given delay.</summary>
        public static Guid ScheduleOnce(string plugin, TimeSpan delay, Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            long ms = Math.Max(50, (long)delay.TotalMilliseconds);
            var job = new Job
            {
                Id = Guid.NewGuid(),
                Plugin = plugin,
                IntervalMs = ms,
                NextRunMs = Environment.TickCount64 + ms,
                RunOnce = true,
                Action = action
            };
            _jobs.Add(job);
            return job.Id;
        }

        public static bool Cancel(string plugin, Guid id)
        {
            int removed = _jobs.RemoveAll(job => job.Id == id && job.Plugin == plugin);
            removed += _daily.RemoveAll(job => job.Id == id && job.Plugin == plugin);
            return removed > 0;
        }

        public static void CancelAll(string plugin)
        {
            _jobs.RemoveAll(job => job.Plugin == plugin);
            _daily.RemoveAll(job => job.Plugin == plugin);
        }

        /// <summary>Runs due interval jobs; called once per simulation tick.</summary>
        public static void Tick()
        {
            if (_jobs.Count == 0)
                return;

            long now = Environment.TickCount64;
            foreach (Job job in _jobs.ToArray())
            {
                if (now < job.NextRunMs)
                    continue;

                if (job.RunOnce)
                {
                    _jobs.Remove(job);
                }
                else
                {
                    job.NextRunMs = now + job.IntervalMs;
                }

                try
                {
                    job.Action();
                }
                catch (Exception ex)
                {
                    Log.Error("Plugins", $"Scheduled task of '{job.Plugin}' threw an exception", ex);
                }
            }
        }

        private static void HookDayStarted()
        {
            if (_hooked)
                return;
            _hooked = true;
            ServerEvents.DayStarted += _ => RunDaily();
        }

        private static void RunDaily()
        {
            foreach (DailyJob job in _daily.ToArray())
            {
                try
                {
                    job.Action();
                }
                catch (Exception ex)
                {
                    Log.Error("Plugins", $"Daily task of '{job.Plugin}' threw an exception", ex);
                }
            }
        }
    }
}
