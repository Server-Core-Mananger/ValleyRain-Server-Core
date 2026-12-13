using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ValleyRain
{
    /// <summary>Outcome of one plugin self-test.</summary>
    public sealed class PluginTestResult
    {
        public string Plugin { get; init; } = "";
        public string Name { get; init; } = "";
        public bool Passed { get; init; }
        public string Message { get; init; } = "";
        public double DurationMs { get; init; }
    }

    /// <summary>Assertion helpers handed to a self-test.</summary>
    public sealed class PluginTestContext
    {
        private readonly List<string> _notes = new();

        internal PluginTestContext(string pluginName) => PluginName = pluginName;

        public string PluginName { get; }

        public void Assert(bool condition, string message = "断言失败")
        {
            if (!condition)
                throw new PluginTestFailure(message);
        }

        public void AssertEqual<T>(T expected, T actual, string? label = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new PluginTestFailure(
                    $"{label ?? "值"} 不匹配：期望 '{expected}'，实际 '{actual}'");
            }
        }

        public void AssertNotNull(object? value, string label)
        {
            if (value == null)
                throw new PluginTestFailure($"{label} 为 null");
        }

        public void Fail(string message) => throw new PluginTestFailure(message);

        /// <summary>Records an informational line shown when the test fails.</summary>
        public void Info(string message) => _notes.Add(message);

        internal string Notes => string.Join("；", _notes);
    }

    /// <summary>Thrown by assertions; the runner turns it into a failed result.</summary>
    public sealed class PluginTestFailure : Exception
    {
        public PluginTestFailure(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// In-host self-test registry. Tests run against the real plugin context (no mocked
    /// services), which keeps the harness small while still allowing assertions in CI.
    /// Run with <c>plugins selftest [插件名]</c>.
    /// </summary>
    public interface IPluginTestService
    {
        /// <summary>Registers a named test; re-registering the same name replaces it.</summary>
        void Register(string name, Action<PluginTestContext> test);

        IReadOnlyList<string> Names { get; }

        /// <summary>Runs every registered test, catching failures per test.</summary>
        IReadOnlyList<PluginTestResult> RunAll();

        IReadOnlyList<PluginTestResult> LastResults { get; }
    }

    internal sealed class PluginTestService : IPluginTestService
    {
        private readonly string _pluginName;
        private readonly List<(string Name, Action<PluginTestContext> Body)> _tests = new();
        private readonly List<PluginTestResult> _results = new();
        private readonly object _sync = new();

        public PluginTestService(string pluginName) => _pluginName = pluginName;

        public void Register(string name, Action<PluginTestContext> test)
        {
            string key = (name ?? "").Trim();
            if (key.Length == 0 || test == null)
                return;

            lock (_sync)
            {
                _tests.RemoveAll(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
                _tests.Add((key, test));
            }
        }

        public IReadOnlyList<string> Names
        {
            get
            {
                lock (_sync)
                    return _tests.Select(item => item.Name).ToArray();
            }
        }

        public IReadOnlyList<PluginTestResult> LastResults
        {
            get
            {
                lock (_sync)
                    return _results.ToArray();
            }
        }

        public IReadOnlyList<PluginTestResult> RunAll()
        {
            (string Name, Action<PluginTestContext> Body)[] snapshot;
            lock (_sync)
            {
                snapshot = _tests.ToArray();
            }

            var results = new List<PluginTestResult>(snapshot.Length);
            foreach ((string name, Action<PluginTestContext> body) in snapshot)
            {
                var context = new PluginTestContext(_pluginName);
                long start = Stopwatch.GetTimestamp();
                bool passed;
                string message;
                try
                {
                    body(context);
                    passed = true;
                    message = context.Notes;
                }
                catch (PluginTestFailure failure)
                {
                    passed = false;
                    message = failure.Message + (context.Notes.Length == 0 ? "" : $"（{context.Notes}）");
                }
                catch (Exception ex)
                {
                    passed = false;
                    message = $"{ex.GetType().Name}: {ex.Message}";
                }

                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var result = new PluginTestResult
                {
                    Plugin = _pluginName,
                    Name = name,
                    Passed = passed,
                    Message = message,
                    DurationMs = elapsed
                };
                results.Add(result);

                if (!passed)
                    Log.Warn("Plugins", $"自检失败 {_pluginName} · {name}：{message}");
            }

            lock (_sync)
            {
                _results.Clear();
                _results.AddRange(results);
            }

            return results;
        }
    }
}
