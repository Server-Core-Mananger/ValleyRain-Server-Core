#pragma warning disable SYSLIB0050

using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;

namespace ValleyRain
{
    /// <summary>
    /// Notify-only update check against GitHub or Gitee releases. It never downloads or replaces
    /// files; it only reports that a newer version exists.
    /// </summary>
    internal static class UpdateChecker
    {
        public sealed class UpdateResult
        {
            public bool Checked { get; init; }
            public bool UpdateAvailable { get; init; }
            public string CurrentVersion { get; init; } = "";
            public string LatestVersion { get; init; } = "";
            public string Source { get; init; } = "";
            public string? Url { get; init; }
            public string? Error { get; init; }
        }

        private static readonly HttpClient Http = CreateClient();
        private static int _checking;
        private static UpdateResult? _lastResult;

        /// <summary>Result of the most recent completed check, or null before the first one.</summary>
        public static UpdateResult? LastResult => Volatile.Read(ref _lastResult);

        public static bool IsChecking => Volatile.Read(ref _checking) == 1;

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ValleyRain-UpdateChecker/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return client;
        }

        /// <summary>Runs the startup check on a background thread (no-op when disabled).</summary>
        public static void CheckOnStartupAsync()
        {
            ServerConfig.UpdateSection config = ServerConfig.Current.Update;
            if (!config.Enabled || !config.CheckOnStartup || string.IsNullOrWhiteSpace(config.Repository))
                return;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                UpdateResult result = Check();
                if (result.UpdateAvailable)
                {
                    Log.Info("Update",
                        $"发现新版本 {result.LatestVersion}（当前 {result.CurrentVersion}，来源 {result.Source}）：{result.Url}");
                    Log.Info("Update", "仅为提示：不会自动下载或替换文件。");
                }
                else if (result.Error != null)
                {
                    Log.Debug("Update", $"更新检查失败：{result.Error}");
                }
                else if (result.Checked)
                {
                    Log.Info("Update", $"已是最新版本 {result.CurrentVersion}。");
                }
            });
        }

        public static UpdateResult Check()
        {
            if (Interlocked.Exchange(ref _checking, 1) == 1)
                return new UpdateResult { Checked = false, Error = "已有一个更新检查正在进行。" };

            UpdateResult result;
            try
            {
                result = CheckCore();
            }
            finally
            {
                Interlocked.Exchange(ref _checking, 0);
            }

            Volatile.Write(ref _lastResult, result);
            return result;
        }

        /// <summary>Queues a check on the thread pool; use <see cref="LastResult"/> to observe it.</summary>
        public static void CheckInBackground()
        {
            ThreadPool.QueueUserWorkItem(_ => Check());
        }

        private static UpdateResult CheckCore()
        {
            ServerConfig.UpdateSection config = ServerConfig.Current.Update;
            string repository = (config.Repository ?? "").Trim().Trim('/');
            string current = Banner.Version;

            if (repository.Length == 0)
                return new UpdateResult { Checked = false, CurrentVersion = current, Error = "未配置 Update.Repository（owner/repo）。" };

            string[] sources = config.Source switch
            {
                "github" => new[] { "github" },
                "gitee" => new[] { "gitee" },
                _ => new[] { "github", "gitee" }
            };

            string? lastError = null;
            foreach (string source in sources)
            {
                try
                {
                    (string tag, string? url)? release = FetchLatest(source, repository);
                    if (release == null)
                    {
                        lastError = $"{source} 未返回发布版本。";
                        continue;
                    }

                    bool newer = IsNewer(current, release.Value.tag);
                    return new UpdateResult
                    {
                        Checked = true,
                        UpdateAvailable = newer,
                        CurrentVersion = current,
                        LatestVersion = release.Value.tag,
                        Source = source,
                        Url = release.Value.url
                    };
                }
                catch (Exception ex)
                {
                    lastError = $"{source}: {ex.Message}";
                }
            }

            return new UpdateResult { Checked = false, CurrentVersion = current, Error = lastError ?? "无法获取版本信息。" };
        }

        private static (string tag, string? url)? FetchLatest(string source, string repository)
        {
            string endpoint = source == "gitee"
                ? $"https://gitee.com/api/v5/repos/{repository}/releases/latest"
                : $"https://api.github.com/repos/{repository}/releases/latest";

            using HttpResponseMessage response = Http.GetAsync(endpoint).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                return null;

            string json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            string? tag = root.TryGetProperty("tag_name", out JsonElement tagElement) ? tagElement.GetString() : null;
            string? url = root.TryGetProperty("html_url", out JsonElement urlElement) ? urlElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            return (tag!.Trim(), url);
        }

        /// <summary>SemVer-ish comparison; returns true when <paramref name="latest"/> is newer than <paramref name="current"/>.</summary>
        public static bool IsNewer(string current, string latest)
        {
            if (!TryParse(current, out int[] currentParts, out bool currentPre) ||
                !TryParse(latest, out int[] latestParts, out bool latestPre))
            {
                // Unparseable versions: only treat a clearly different tag as an update signal.
                return !string.Equals(current, latest, StringComparison.OrdinalIgnoreCase);
            }

            int length = Math.Max(currentParts.Length, latestParts.Length);
            for (int i = 0; i < length; i++)
            {
                int a = i < currentParts.Length ? currentParts[i] : 0;
                int b = i < latestParts.Length ? latestParts[i] : 0;
                if (b != a)
                    return b > a;
            }

            // Same core version: a release outranks its prerelease.
            if (currentPre && !latestPre)
                return true;
            return false;
        }

        private static bool TryParse(string text, out int[] parts, out bool prerelease)
        {
            parts = Array.Empty<int>();
            prerelease = false;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string value = text.Trim().TrimStart('v', 'V');
            int dash = value.IndexOf('-');
            prerelease = dash >= 0;
            string core = dash >= 0 ? value[..dash] : value;
            if (core.Length == 0)
                return false;

            string[] segments = core.Split('.');
            var parsed = new int[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                if (!int.TryParse(segments[i], out parsed[i]))
                    return false;
            }

            parts = parsed;
            return true;
        }
    }
}
