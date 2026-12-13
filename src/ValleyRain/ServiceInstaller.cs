#pragma warning disable SYSLIB0050

using System;
using System.IO;
using System.Text;

namespace ValleyRain
{
    /// <summary>
    /// Generates a runner script for keeping the server alive across reboots using a
    /// Windows Scheduled Task. The server never installs it itself, so the operator can
    /// review the generated file before running it as administrator.
    /// </summary>
    internal static class ServiceInstaller
    {
        public const string ServiceName = "ValleyRain";

        public static string ServiceDirectory =>
            Path.Combine(AppContext.BaseDirectory, "service");

        public static bool Install(out string message)
        {
            try
            {
                if (!OperatingSystem.IsWindows())
                {
                    message = "服务安装仅支持 Windows（Server Core 或普通版）。";
                    return false;
                }

                Directory.CreateDirectory(ServiceDirectory);
                string exe = Environment.ProcessPath ?? "";
                if (string.IsNullOrEmpty(exe))
                {
                    message = "无法确定服务端可执行文件路径。";
                    return false;
                }

                string install = Path.Combine(ServiceDirectory, "install-task.ps1");
                string uninstall = Path.Combine(ServiceDirectory, "uninstall-task.ps1");
                File.WriteAllText(install, BuildWindowsInstall(exe), new UTF8Encoding(true));
                File.WriteAllText(uninstall,
                    $"$ErrorActionPreference = 'Stop'{Environment.NewLine}" +
                    $"Unregister-ScheduledTask -TaskName '{ServiceName}' -Confirm:$false -ErrorAction SilentlyContinue{Environment.NewLine}",
                    new UTF8Encoding(true));
                message = $"已生成计划任务脚本：{install}（以管理员 PowerShell 运行即可开机自启）。";
                return true;
            }
            catch (Exception ex)
            {
                message = $"生成服务脚本失败：{ex.Message}";
                return false;
            }
        }

        public static string StatusText()
        {
            var builder = new StringBuilder();
            builder.AppendLine($"服务目录：{ServiceDirectory}");
            if (!Directory.Exists(ServiceDirectory))
            {
                builder.AppendLine("尚未生成任何服务脚本。使用 service install 生成。");
                return builder.ToString().TrimEnd();
            }

            foreach (string file in Directory.GetFiles(ServiceDirectory))
                builder.AppendLine($"  {Path.GetFileName(file)}");

            if (OperatingSystem.IsWindows())
                builder.AppendLine("Windows：管理员运行 install-task.ps1；卸载运行 uninstall-task.ps1。");
            else
                builder.AppendLine("服务安装仅支持 Windows（Server Core 或普通版）。");
            return builder.ToString().TrimEnd();
        }

        private static string BuildWindowsInstall(string exe)
        {
            string work = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            return $@"# ValleyRain scheduled task (runs at startup, restarts on failure).
$ErrorActionPreference = 'Stop'
$action = New-ScheduledTaskAction -Execute '{EscapeSingleQuotes(exe)}' -Argument '--no-tui --non-interactive' -WorkingDirectory '{EscapeSingleQuotes(work)}'
$trigger = New-ScheduledTaskTrigger -AtStartup
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
    -ExecutionTimeLimit (New-TimeSpan -Days 3650) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName '{ServiceName}' -Action $action -Trigger $trigger -Settings $settings -RunLevel Highest -Force
Start-ScheduledTask -TaskName '{ServiceName}'
Write-Host 'ValleyRain scheduled task installed and started.'
";
        }

        private static string EscapeSingleQuotes(string value) => value.Replace("'", "''");
    }
}
