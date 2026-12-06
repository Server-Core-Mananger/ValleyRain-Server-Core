#pragma warning disable SYSLIB0050

using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// Downloads the official Sakura FRP client (<c>frpc</c>) from Sakura's public client endpoint
    /// (<c>https://api.natfrp.com/v4/system/clients</c>), verifying the published MD5.
    ///
    /// A verified copy is bundled under <c>frp/</c> beside the server, so downloads are only needed
    /// to repair or update that copy.
    /// </summary>
    internal static class FrpDownloader
    {
        private const string ClientsUrl = "https://api.natfrp.com/v4/system/clients";

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ValleyRain-FrpDownloader/1.0");
            return client;
        }

        public static string? Download(bool force, out string message)
        {
            try
            {
                string target = ResolveTargetPath();

                if (File.Exists(target) && !force)
                {
                    message = $"frpc 已存在：{target}（使用 frp download --force 重新下载）。";
                    return target;
                }

                (string url, string hash, long size, string version)? client = ResolveClient();
                if (client == null)
                {
                    message = "未能从樱花 FRP 客户端接口取到当前平台的 frpc 下载地址。";
                    return null;
                }

                var info = client.Value;
                message = $"正在下载樱花 frpc {info.version}（约 {info.size / 1024 / 1024.0:F1} MB）…";
                Log.Info("Frp", message);

                byte[] bytes = Http.GetByteArrayAsync(info.url).GetAwaiter().GetResult();
                if (bytes.Length == 0)
                {
                    message = "下载到的 frpc 是空文件。";
                    return null;
                }

                if (!string.IsNullOrWhiteSpace(info.hash))
                {
                    string actual = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
                    if (!string.Equals(actual, info.hash, StringComparison.OrdinalIgnoreCase))
                    {
                        message = $"frpc 校验失败：官方 MD5 为 {info.hash}，实际为 {actual}。已放弃本次下载。";
                        Log.Warn("Frp", message);
                        return null;
                    }
                }

                string? directory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string temp = target + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, target, overwrite: true);

                if (!OperatingSystem.IsWindows())
                {
                    try
                    {
                        File.SetUnixFileMode(target,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                    catch
                    {
                    }
                }

                message = $"樱花 frpc {info.version} 已就绪（MD5 校验通过）：{target}";
                Log.Info("Frp", message);
                return target;
            }
            catch (Exception ex)
            {
                message = $"下载樱花 frpc 失败：{ex.Message}";
                Log.Warn("Frp", message);
                return null;
            }
        }

        private static string ResolveTargetPath()
        {
            ServerConfig.FrpSection config = ServerConfig.Current.Frp;
            string path = !string.IsNullOrWhiteSpace(config.ExecutablePath)
                ? config.ExecutablePath
                : Path.Combine("frp", OperatingSystem.IsWindows() ? "frpc.exe" : "frpc");

            return Path.IsPathRooted(path)
                ? Path.GetFullPath(path)
                : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path));
        }

        private static (string url, string hash, long size, string version)? ResolveClient()
        {
            string json = Http.GetStringAsync(ClientsUrl).GetAwaiter().GetResult();
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("frpc", out JsonElement frpc) ||
                !frpc.TryGetProperty("archs", out JsonElement archs))
            {
                return null;
            }

            string arch = ResolveArchKey();
            if (!archs.TryGetProperty(arch, out JsonElement entry))
            {
                // Fall back to the first usable string URL entry.
                foreach (JsonProperty property in archs.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object &&
                        ReadString(property.Value, "url").Length > 0)
                    {
                        entry = property.Value;
                        break;
                    }
                }

                if (entry.ValueKind != JsonValueKind.Object)
                    return null;
            }

            string url = ReadString(entry, "url");
            if (url.Length == 0)
                return null;

            string version = frpc.TryGetProperty("ver", out JsonElement ver) && ver.ValueKind == JsonValueKind.String
                ? ver.GetString() ?? ""
                : "";

            return (url, ReadString(entry, "hash"), ReadLong(entry, "size"), version);
        }

        private static string ResolveArchKey()
        {
            Architecture arch = RuntimeInformation.ProcessArchitecture;
            if (OperatingSystem.IsWindows())
            {
                return arch == Architecture.Arm64 ? "windows_arm64"
                    : arch == Architecture.X86 ? "windows_386"
                    : "windows_amd64";
            }

            return arch == Architecture.Arm64 ? "linux_arm64"
                : arch == Architecture.X86 ? "linux_386"
                : "linux_amd64";
        }

        private static string ReadString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return "";
            if (!element.TryGetProperty(name, out JsonElement value))
                return "";
            return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        }

        private static long ReadLong(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object)
                return 0;
            if (!element.TryGetProperty(name, out JsonElement value))
                return 0;
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : 0;
        }
    }
}
