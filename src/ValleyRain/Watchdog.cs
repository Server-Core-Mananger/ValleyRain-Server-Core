#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace ValleyRain
{
    /// <summary>
    /// Optional supervisor process. Enabled with <c>--watchdog</c>: the server runs as a child
    /// process and is restarted automatically when it exits abnormally. A normal shutdown
    /// (exit code 0) ends the supervisor.
    /// </summary>
    internal static class Watchdog
    {
        public static bool IsRequested(string[] args) =>
            Array.Exists(args, argument => string.Equals(argument, "--watchdog", StringComparison.OrdinalIgnoreCase));

        public static int Run(string[] args)
        {
            string processPath = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(processPath))
            {
                Console.WriteLine("[Watchdog] 无法确定可执行文件路径，守护无法启动。");
                return 1;
            }

            string[] original = Environment.GetCommandLineArgs();
            var childArguments = new List<string>();

            // When hosted by "dotnet ValleyRain.dll", the child must receive the dll path first.
            bool viaDotnet = string.Equals(
                Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);
            if (viaDotnet && original.Length > 0)
                childArguments.Add(original[0]);

            for (int i = 1; i < original.Length; i++)
            {
                if (string.Equals(original[i], "--watchdog", StringComparison.OrdinalIgnoreCase))
                    continue;
                childArguments.Add(original[i]);
            }

            int delay = ParseDelay(args);
            int maxDelay = ParseInt(args, "--watchdog-max-delay", Math.Max(60, delay));
            int maxRestarts = ParseInt(args, "--watchdog-max-restarts", 0);
            bool stop = false;
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                stop = true;
            };

            Console.WriteLine($"[Watchdog] 守护模式启动：服务端异常退出后将等待 {delay} 秒自动重启" +
                              $"（最大退避 {maxDelay} 秒{(maxRestarts > 0 ? $"，最多 {maxRestarts} 次" : "")}）。按 Ctrl+C 退出。");

            int restarts = 0;
            int rapidCrashes = 0;
            while (!stop)
            {
                DateTime startedAt = DateTime.UtcNow;
                var startInfo = new ProcessStartInfo
                {
                    FileName = processPath,
                    UseShellExecute = false
                };
                startInfo.Environment["VALLEY_WATCHDOG"] = "1";
                foreach (string argument in childArguments)
                    startInfo.ArgumentList.Add(argument);

                Process? process;
                try
                {
                    process = Process.Start(startInfo);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Watchdog] 无法启动服务端：{ex.Message}");
                    return 1;
                }

                if (process == null)
                {
                    Console.WriteLine("[Watchdog] 无法启动服务端。");
                    return 1;
                }

                using (process)
                {
                    process.WaitForExit();

                    if (stop)
                        break;

                    if (process.ExitCode == 0)
                    {
                        Console.WriteLine("[Watchdog] 服务端正常退出，停止守护。");
                        return 0;
                    }

                    TimeSpan ran = DateTime.UtcNow - startedAt;
                    bool requestedRestart = process.ExitCode == Relauncher.WatchdogRestartExitCode;
                    restarts++;
                    rapidCrashes = requestedRestart || ran.TotalSeconds >= 300 ? 0 : rapidCrashes + 1;
                    if (requestedRestart)
                        restarts = 0;

                    if (maxRestarts > 0 && restarts > maxRestarts)
                    {
                        Console.WriteLine($"[Watchdog] 已连续重启 {restarts} 次，达到上限，退出守护。");
                        return 1;
                    }

                    int wait = delay;
                    if (!requestedRestart && rapidCrashes > 0)
                    {
                        int grown = delay <= 0 ? 1 : delay * (int)Math.Pow(2, Math.Min(rapidCrashes, 6));
                        wait = Math.Min(maxDelay, Math.Max(delay, grown));
                    }

                    Console.WriteLine(requestedRestart
                        ? $"[Watchdog] 服务端请求重启，{wait} 秒后重新拉起。"
                        : $"[Watchdog] 服务端异常退出（退出码 {process.ExitCode}），{wait} 秒后重启（第 {restarts} 次）。");
                    for (int waited = 0; waited < wait * 10 && !stop; waited++)
                        Thread.Sleep(100);
                }
            }

            return 0;
        }

        private static int ParseInt(string[] args, string name, int fallback)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) || i + 1 >= args.Length)
                    continue;
                return int.TryParse(args[i + 1], out int value) && value >= 0 ? value : fallback;
            }
            return fallback;
        }

        private static int ParseDelay(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--watchdog-restart-delay", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (int.TryParse(args[i + 1], out int value) && value is >= 0 and <= 3600)
                        return value;
                }
            }
            return 5;
        }
    }
}
