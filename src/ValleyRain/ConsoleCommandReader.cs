#pragma warning disable SYSLIB0050

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ValleyRain
{
    /// <summary>
    /// Reads operator commands from standard input on a background thread and queues
    /// them for the main loop to execute. Queueing, rather than executing inline, keeps
    /// every command handler on the single thread that owns game and network state.
    ///
    /// On a capable terminal the reader shows a live <c>vrs&gt;</c> prompt pinned to the
    /// bottom line: log output scrolls above it without breaking what the operator is
    /// typing, and it supports history (Up/Down), Tab completion, Esc / Ctrl+U to clear.
    /// Otherwise it falls back to plain line reading.
    ///
    /// The reader disables itself when standard input ends or is unusable, so a server
    /// started without a console (service manager, detached container, piped build
    /// step) still runs normally.
    /// </summary>
    public static class ConsoleCommandReader
    {
        private const int MaxHistory = 100;

        private static readonly ConcurrentQueue<string> pendingLines = new ConcurrentQueue<string>();
        private static readonly List<string> history = new List<string>();
        private static readonly object startSync = new object();
        private static Thread? readerThread;
        private static volatile bool isActive;
        private static int tuiStartRequested;
        private static int stopRequested;
        private static volatile uint osThreadId;
        private static Func<IEnumerable<string>> completionSource = Enumerable.Empty<string>;

        /// <summary>True while the reader thread is able to accept input.</summary>
        public static bool IsActive => isActive;

        /// <summary>Starts the reader thread once. Safe to call again after it has ended.</summary>
        /// <param name="completions">Supplies command names for Tab completion.</param>
        public static void Start(Func<IEnumerable<string>>? completions = null)
        {
            lock (startSync)
            {
                if (readerThread is { IsAlive: true })
                {
                    return;
                }

                if (completions != null)
                    completionSource = completions;

                Interlocked.Exchange(ref stopRequested, 0);
                bool interactive = Terminal.SupportsLivePrompt;
                readerThread = new Thread(() =>
                {
                    osThreadId = GetCurrentThreadId();
                    if (interactive)
                        InteractiveLoop();
                    else
                        PlainLoop();
                })
                {
                    IsBackground = true,
                    Name = "ConsoleCommands"
                };
                readerThread.Start();
            }
        }

        /// <summary>F6 or a mode change: ask the simulation loop to start the dashboard.</summary>
        public static void RequestTuiStart() => Interlocked.Exchange(ref tuiStartRequested, 1);

        /// <summary>
        /// Stops the reader thread and releases the console, e.g. before the dashboard takes it.
        /// The pending blocking read is cancelled so this thread cannot swallow the next key.
        /// </summary>
        public static void Stop()
        {
            Interlocked.Exchange(ref stopRequested, 1);
            isActive = false;
            Terminal.HidePrompt();

            if (OperatingSystem.IsWindows() && osThreadId != 0)
            {
                IntPtr handle = IntPtr.Zero;
                try
                {
                    handle = OpenThread(ThreadTerminateAccess, false, osThreadId);
                    if (handle != IntPtr.Zero)
                        CancelSynchronousIo(handle);
                }
                catch
                {
                }
                finally
                {
                    if (handle != IntPtr.Zero)
                        CloseHandle(handle);
                }
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelSynchronousIo(IntPtr hThread);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenThread(uint dwDesiredAccess, bool bInheritHandle, uint dwThreadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>THREAD_TERMINATE: required by <see cref="CancelSynchronousIo"/>.</summary>
        private const uint ThreadTerminateAccess = 0x0001;

        /// <summary>
        /// True once after F6 was pressed on the live prompt. The simulation loop starts the
        /// dashboard when it sees this, so the handover happens outside the reader thread.
        /// </summary>
        public static bool TryTakeTuiStartRequest() => Interlocked.Exchange(ref tuiStartRequested, 0) == 1;

        private static string PromptLabel => Style.Paint("vrs", Style.Bold, Style.Green) + Style.Paint("> ", Style.Gray);

        // ---------------------------------------------------------------- plain mode

        private static void PlainLoop()
        {
            try
            {
                isActive = true;
                while (true)
                {
                    string? line = Console.ReadLine();
                    if (line == null)
                    {
                        // End of input: no interactive console is attached.
                        isActive = false;
                        Log.Info("Commands", "Standard input closed; console commands are unavailable.");
                        return;
                    }

                    if (line.Length > 0)
                    {
                        pendingLines.Enqueue(line);
                    }
                }
            }
            catch (Exception ex)
            {
                isActive = false;
                if (Volatile.Read(ref stopRequested) == 0)
                    Log.Warn("Commands", $"Console input unavailable: {ex.Message}");
            }
        }

        // ---------------------------------------------------------------- live prompt mode

        private static void InteractiveLoop()
        {
            int historyIndex = 0;
            string draft = "";

            try
            {
                isActive = true;
                Terminal.ShowPrompt(PromptLabel);

                while (true)
                {
                    ConsoleKeyInfo key = Console.ReadKey(intercept: true);

                    switch (key.Key)
                    {
                        case ConsoleKey.F6:
                            // Hand the console back to the dashboard. The loop below starts it,
                            // because the reader thread must stop touching stdin first. Queueing
                            // the mode change keeps config.json in sync for the next start.
                            isActive = false;
                            pendingLines.Enqueue("config set Console.Tui TUI");
                            RequestTuiStart();
                            Terminal.ResetPrompt();
                            Terminal.HidePrompt();
                            return;

                        case ConsoleKey.Enter:
                        {
                            string line = Terminal.SubmitPrompt();
                            if (line.Trim().Length > 0)
                            {
                                if (history.Count == 0 || history[^1] != line)
                                {
                                    history.Add(line);
                                    if (history.Count > MaxHistory)
                                        history.RemoveAt(0);
                                }
                                pendingLines.Enqueue(line);
                            }
                            historyIndex = history.Count;
                            draft = "";
                            continue;
                        }

                        case ConsoleKey.Backspace:
                            Terminal.EditPrompt(b => { if (b.Length > 0) b.Length--; });
                            continue;

                        case ConsoleKey.Escape:
                            Terminal.EditPrompt(b => b.Clear());
                            historyIndex = history.Count;
                            continue;

                        case ConsoleKey.UpArrow:
                            if (history.Count == 0 || historyIndex == 0)
                                continue;
                            Terminal.EditPrompt(b =>
                            {
                                if (historyIndex == history.Count)
                                    draft = b.ToString();
                                historyIndex--;
                                b.Clear().Append(history[historyIndex]);
                            });
                            continue;

                        case ConsoleKey.DownArrow:
                            if (historyIndex >= history.Count)
                                continue;
                            Terminal.EditPrompt(b =>
                            {
                                historyIndex++;
                                b.Clear().Append(historyIndex == history.Count ? draft : history[historyIndex]);
                            });
                            continue;

                        case ConsoleKey.Tab:
                            Terminal.EditPrompt(b => Complete(b));
                            continue;
                    }

                    if ((key.Modifiers & ConsoleModifiers.Control) != 0)
                    {
                        if (key.Key == ConsoleKey.U)
                            Terminal.EditPrompt(b => b.Clear());
                        else if (key.Key == ConsoleKey.W)
                            Terminal.EditPrompt(DeleteLastWord);
                        continue;
                    }

                    if (!char.IsControl(key.KeyChar))
                    {
                        char c = key.KeyChar;
                        Terminal.EditPrompt(b => b.Append(c));
                    }
                }
            }
            catch (Exception ex)
            {
                isActive = false;
                Terminal.HidePrompt();
                if (Volatile.Read(ref stopRequested) == 0)
                    Log.Warn("Commands", $"Console input unavailable: {ex.Message}");
            }
        }

        /// <summary>Completes the first word against registered command names.</summary>
        private static void Complete(System.Text.StringBuilder buffer)
        {
            string text = buffer.ToString();
            if (text.Contains(' '))
                return;

            List<string> matches = completionSource()
                .Where(n => n.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (matches.Count == 1)
            {
                buffer.Clear().Append(matches[0]).Append(' ');
                return;
            }

            if (matches.Count > 1)
            {
                // Extend to the longest common prefix.
                string prefix = matches[0];
                foreach (string m in matches.Skip(1))
                {
                    int i = 0;
                    while (i < prefix.Length && i < m.Length && char.ToLowerInvariant(prefix[i]) == char.ToLowerInvariant(m[i]))
                        i++;
                    prefix = prefix[..i];
                }
                if (prefix.Length > text.Length)
                    buffer.Clear().Append(prefix);
            }
        }

        private static void DeleteLastWord(System.Text.StringBuilder buffer)
        {
            int end = buffer.Length;
            while (end > 0 && buffer[end - 1] == ' ')
                end--;
            while (end > 0 && buffer[end - 1] != ' ')
                end--;
            buffer.Length = end;
        }

        /// <summary>Hands every queued line to <paramref name="execute"/> and clears the queue.
        /// Call from the main loop only.</summary>
        public static void Drain(Action<string> execute)
        {
            while (pendingLines.TryDequeue(out string? line))
            {
                execute(line);
            }
        }

        /// <summary>
        /// Queues a line produced by another input front-end (the full-screen TUI).
        /// Execution still happens on the simulation thread through <see cref="Drain"/>.
        /// </summary>
        public static void Enqueue(string line)
        {
            if (!string.IsNullOrWhiteSpace(line))
                pendingLines.Enqueue(line);
        }
    }
}
