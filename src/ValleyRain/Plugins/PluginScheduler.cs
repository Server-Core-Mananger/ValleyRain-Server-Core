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
            public bool Cancelled;
            public Action Action = () => { };
        }

        private sealed class DailyJob
        {
            public Guid Id;
            public string Plugin = "";
            public Action Action = () => { };
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<Guid, Job> _jobs = new();
        private static readonly PriorityQueue<Job, long> _queue = new();
        private static readonly List<DailyJob> _daily = new();
        private static bool _hooked;

        public static int CountFor(string plugin)
        {
            lock (Sync)
            {
                return _jobs.Values.Count(job =>
                           string.Equals(job.Plugin, plugin, StringComparison.OrdinalIgnoreCase)) +
                       _daily.Count(job =>
                           string.Equals(job.Plugin, plugin, StringComparison.OrdinalIgnoreCase));
            }
        }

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
            lock (Sync)
            {
                _jobs[job.Id] = job;
                _queue.Enqueue(job, job.NextRunMs);
            }
            return job.Id;
        }

        public static Guid ScheduleDaily(string plugin, Action action)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));

            lock (Sync)
            {
                HookDayStarted();
                var job = new DailyJob { Id = Guid.NewGuid(), Plugin = plugin, Action = action };
                _daily.Add(job);
                return job.Id;
            }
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
            lock (Sync)
            {
                _jobs[job.Id] = job;
                _queue.Enqueue(job, job.NextRunMs);
            }
            return job.Id;
        }

        public static bool Cancel(string plugin, Guid id)
        {
            lock (Sync)
            {
                if (!_jobs.TryGetValue(id, out Job? job) ||
                    !string.Equals(job.Plugin, plugin, StringComparison.OrdinalIgnoreCase))
                {
                    return _daily.RemoveAll(item =>
                        item.Id == id && string.Equals(item.Plugin, plugin, StringComparison.OrdinalIgnoreCase)) > 0;
                }

                job.Cancelled = true;
                _jobs.Remove(id);
                return true;
            }
        }

        public static void CancelAll(string plugin)
        {
            lock (Sync)
            {
                bool removed = false;
                foreach (Guid id in _jobs.Values
                             .Where(job => string.Equals(job.Plugin, plugin, StringComparison.OrdinalIgnoreCase))
                             .Select(job => job.Id)
                             .ToArray())
                {
                    if (_jobs.Remove(id, out Job? job))
                    {
                        job.Cancelled = true;
                        removed = true;
                    }
                }
                _daily.RemoveAll(job => string.Equals(job.Plugin, plugin, StringComparison.OrdinalIgnoreCase));

                // PriorityQueue cannot remove an item in place. Rebuild it so a cancelled job
                // does not keep its Action (and the plugin's load context) alive until its
                // original due time — a 5 minute interval would otherwise pin the plugin.
                if (removed && _queue.Count > 0)
                {
                    (Job Element, long Priority)[] remaining = _queue.UnorderedItems
                        .Where(item => !string.Equals(item.Element.Plugin, plugin, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    _queue.Clear();
                    foreach ((Job job, long priority) in remaining)
                        _queue.Enqueue(job, priority);
                }
            }
        }

        /// <summary>Runs due interval jobs; called once per simulation tick.</summary>
        public static void Tick()
        {
            var dueJobs = new List<Job>();
            lock (Sync)
            {
                if (_queue.Count == 0)
                    return;

                long now = Environment.TickCount64;
                while (_queue.TryPeek(out Job? job, out long due) && due <= now)
                {
                    _queue.Dequeue();
                    if (job.Cancelled)
                        continue;

                    if (!_jobs.TryGetValue(job.Id, out Job? current) || !ReferenceEquals(current, job))
                        continue;

                    if (job.RunOnce)
                    {
                        _jobs.Remove(job.Id);
                    }
                    else
                    {
                        job.NextRunMs = now + job.IntervalMs;
                        _queue.Enqueue(job, job.NextRunMs);
                    }

                    dueJobs.Add(job);
                }
            }

            // Run actions outside the lock: a plugin may schedule/cancel jobs from its callback.
            foreach (Job job in dueJobs)
            {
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
            DailyJob[] jobs;
            lock (Sync)
            {
                jobs = _daily.ToArray();
            }

            foreach (DailyJob job in jobs)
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
