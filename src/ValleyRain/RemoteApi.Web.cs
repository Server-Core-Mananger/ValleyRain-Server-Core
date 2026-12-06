#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using StardewValley;

namespace ValleyRain
{
    /// <summary>
    /// WebUI half of <see cref="RemoteApi"/>: JSON endpoints under <c>/api/*</c> and static
    /// assets from the <c>webui</c> folder beside the executable. All game-state mutations are
    /// marshalled onto the authoritative simulation thread.
    /// </summary>
    internal static partial class RemoteApi
    {
        // ------------------------------------------------------------------ routing

        private static void HandleWeb(HttpListenerContext context, string path)
        {
            HttpListenerRequest request = context.Request;

            if (request.ContentLength64 > 1024 * 1024)
            {
                WriteJson(context.Response, 413, new { ok = false, error = "request body too large" });
                return;
            }

            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                if (!AuthorizeApi(request, out bool blocked))
                {
                    if (blocked)
                    {
                        WriteJson(context.Response, 429, new { ok = false, error = "too many failed attempts; try again later" });
                        return;
                    }

                    bool required = !string.IsNullOrWhiteSpace(ServerConfig.Current.Remote.Token);
                    WriteJson(context.Response, 401,
                        new { ok = false, error = "unauthorized", authRequired = required });
                    return;
                }

                RouteApi(context, path.ToLowerInvariant());
                return;
            }

            ServeStatic(context, path);
        }

        private static void RouteApi(HttpListenerContext context, string path)
        {
            switch (path)
            {
                case "/api/ping":
                    WriteJson(context.Response, 200, new
                    {
                        ok = true,
                        authRequired = !string.IsNullOrWhiteSpace(ServerConfig.Current.Remote.Token),
                        version = Banner.Version
                    });
                    return;

                case "/api/overview":
                    HandleMain(context, BuildOverview);
                    return;

                case "/api/logs":
                    HandleLogs(context);
                    return;

                case "/api/logs/files":
                    HandleLogFiles(context);
                    return;

                case "/api/logs/file":
                    HandleLogFileContent(context);
                    return;

                case "/api/logs/download":
                    HandleLogDownload(context);
                    return;

                case "/api/update":
                    if (IsPost(context.Request))
                        HandleUpdateCheck(context);
                    else
                        HandleUpdateStatus(context);
                    return;

                case "/api/saves":
                    if (IsPost(context.Request))
                        HandleSavesAction(context);
                    else
                        HandleSavesList(context);
                    return;

                case "/api/access":
                    if (IsPost(context.Request))
                        HandleAccess(context);
                    else
                        HandleMain(context, () => new { ok = true, access = SnapshotAccess() });
                    return;

                case "/api/access/mute":
                    HandleMute(context);
                    return;

                case "/api/config":
                    if (IsPost(context.Request))
                        HandleConfigSet(context);
                    else
                        HandleConfigList(context);
                    return;

                case "/api/backups":
                    HandleBackupList(context);
                    return;

                case "/api/backups/create":
                    HandleBackupCreate(context);
                    return;

                case "/api/backups/verify":
                    HandleBackupVerify(context);
                    return;

                case "/api/backups/restore":
                    HandleBackupRestore(context);
                    return;

                case "/api/backups/download":
                    HandleBackupDownload(context);
                    return;

                case "/api/frp":
                    HandleMain(context, BuildFrp);
                    return;

                case "/api/frp/config":
                    WriteJson(context.Response, 200, new { ok = true, text = FrpManager.BuildTemplate() });
                    return;

                case "/api/frp/action":
                    HandleFrpAction(context);
                    return;

                case "/api/frp/sakura":
                    HandleFrpSakura(context);
                    return;

                case "/api/frp/sakura/panel":
                    HandleSakuraPanel(context);
                    return;

                case "/api/frp/sakura/create":
                    HandleSakuraCreate(context);
                    return;

                case "/api/plugins":
                    HandlePluginsList(context);
                    return;

                case "/api/plugins/action":
                    HandlePluginsAction(context);
                    return;

                case "/api/command":
                    HandleWebCommand(context);
                    return;

                case "/api/world/action":
                    HandleWorldAction(context);
                    return;

                default:
                    WriteJson(context.Response, 404, new { ok = false, error = "unknown api" });
                    return;
            }
        }

        private static bool IsPost(HttpListenerRequest request) =>
            string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase);

        private sealed class AuthFailureState
        {
            public int Count;
            public long FirstMs;
            public long BlockedUntilMs;
        }

        private const int AuthFailureLimit = 20;
        private const int AuthWindowMs = 5 * 60 * 1000;
        private const int AuthBlockMs = 5 * 60 * 1000;

        private static readonly object AuthSync = new();
        private static readonly Dictionary<string, AuthFailureState> AuthFailures = new(StringComparer.Ordinal);
        private static readonly Stopwatch AuthClock = Stopwatch.StartNew();

        private static bool AuthorizeApi(HttpListenerRequest request, out bool blocked)
        {
            blocked = false;
            string client = request.RemoteEndPoint?.Address?.ToString() ?? "unknown";

            lock (AuthSync)
            {
                if (AuthFailures.TryGetValue(client, out AuthFailureState? state) &&
                    state.BlockedUntilMs > AuthClock.ElapsedMilliseconds)
                {
                    blocked = true;
                    return false;
                }
            }

            string token = ServerConfig.Current.Remote.Token ?? "";
            bool ok;
            if (!string.IsNullOrWhiteSpace(token))
            {
                string? provided = request.Headers["X-Auth-Token"] ?? request.QueryString["token"];
                ok = string.Equals(provided, token, StringComparison.Ordinal);
            }
            else
            {
                // No token configured: only loopback clients may use the dashboard API.
                ok = request.RemoteEndPoint != null && IPAddress.IsLoopback(request.RemoteEndPoint.Address);
            }

            if (ok)
            {
                lock (AuthSync)
                    AuthFailures.Remove(client);
                return true;
            }

            NoteAuthFailure(client);
            return false;
        }

        private static void NoteAuthFailure(string client)
        {
            long now = AuthClock.ElapsedMilliseconds;
            lock (AuthSync)
            {
                if (!AuthFailures.TryGetValue(client, out AuthFailureState? state) || now - state.FirstMs > AuthWindowMs)
                {
                    state = new AuthFailureState { FirstMs = now };
                    AuthFailures[client] = state;
                }

                state.Count++;
                if (state.Count >= AuthFailureLimit)
                {
                    state.Count = 0;
                    state.FirstMs = now;
                    state.BlockedUntilMs = now + AuthBlockMs;
                }

                if (AuthFailures.Count > 1024)
                    AuthFailures.Clear();
            }
        }

        private static void HandleMain(HttpListenerContext context, Func<object> build)
        {
            try
            {
                object result = RunOnMainThread(build, 20000);
                WriteJson(context.Response, 200, result);
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 504, new { ok = false, error = "timeout" });
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        // ------------------------------------------------------------------ overview

        private static object BuildOverview()
        {
            HeadlessGameServer? server = Program.ActiveServer;
            var players = new List<object>();

            if (server != null)
            {
                foreach (var pair in server.ActivePeers)
                {
                    Game1.otherFarmers.TryGetValue(pair.Key, out Farmer? farmer);
                    players.Add(new
                    {
                        id = pair.Key,
                        name = farmer?.Name ?? "?",
                        location = farmer?.currentLocation?.NameOrUniqueName ?? "?",
                        tileX = (int)((farmer?.Position.X ?? 0f) / 64f),
                        tileY = (int)((farmer?.Position.Y ?? 0f) / 64f),
                        pingMs = Math.Round(server.getPingToClient(pair.Key))
                    });
                }
            }

            double workingSetMb = 0, gcHeapMb = 0;
            int threads = 0;
            try
            {
                using Process process = Process.GetCurrentProcess();
                workingSetMb = process.WorkingSet64 / 1024.0 / 1024.0;
                threads = process.Threads.Count;
                gcHeapMb = GC.GetTotalMemory(false) / 1024.0 / 1024.0;
            }
            catch
            {
            }

            return new
            {
                ok = true,
                version = Banner.Version,
                world = SaveManager.ActiveWorldFolder,
                calendar = $"{Game1.currentSeason} {Game1.dayOfMonth}, Y{Game1.year} {Game1.timeOfDay:0000}",
                year = Game1.year,
                season = Game1.currentSeason,
                day = Game1.dayOfMonth,
                timeOfDay = Game1.timeOfDay,
                playersOnline = server?.ActivePeerCount ?? 0,
                maxPlayers = ServerConfig.Current.World.MaxFarmhands,
                tickCount = SimulationLoop.TickCount,
                lastTickMs = Math.Round(SimulationLoop.LastTickMs, 2),
                averageTickMs = Math.Round(SimulationLoop.AverageTickMs, 2),
                slowTickCount = SimulationLoop.SlowTickCount,
                uptimeSeconds = UptimeSeconds(),
                net = new
                {
                    sentKBps = Math.Round(server?.LastSentKBps ?? 0, 1),
                    recvKBps = Math.Round(server?.LastReceivedKBps ?? 0, 1),
                    packetsSent = server?.PacketsSent ?? 0,
                    packetsReceived = server?.PacketsReceived ?? 0,
                    bytesSent = server?.BytesSent ?? 0,
                    bytesReceived = server?.BytesReceived ?? 0
                },
                memory = new
                {
                    workingSetMB = Math.Round(workingSetMb, 1),
                    gcHeapMB = Math.Round(gcHeapMb, 1),
                    threads
                },
                frp = new
                {
                    enabled = ServerConfig.Current.Frp.Enabled,
                    state = FrpManager.State.ToString(),
                    pid = FrpManager.ProcessId,
                    loopback = FrpManager.AllPeersLoopback(server)
                },
                players
            };
        }

        // ------------------------------------------------------------------ logs / update

        private static void HandleLogs(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            long since = ParseLong(request.QueryString["since"]);
            long limitValue = ParseLong(request.QueryString["limit"], 300);
            int limit = (int)Math.Clamp(limitValue, 1, 1000);

            LogLevel minimum = LogLevel.Trace;
            string? levelText = request.QueryString["level"];
            if (!string.IsNullOrWhiteSpace(levelText) && !Log.TryParseLevel(levelText, out minimum))
                minimum = LogLevel.Trace;

            string category = request.QueryString["category"] ?? "";
            LogRecord[] records = Log.Recent(since, limit, minimum, category);

            var items = records.Select(record => new
            {
                id = record.Id,
                time = record.Timestamp.ToString("HH:mm:ss.fff"),
                timestamp = record.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                ts = ((DateTimeOffset)record.Timestamp).ToUnixTimeMilliseconds(),
                level = record.Level.ToString(),
                category = record.Category,
                message = record.Message
            }).ToArray();

            WriteJson(context.Response, 200, new
            {
                ok = true,
                file = Log.CurrentLogFile,
                fileEnabled = Log.FileLoggingEnabled,
                nextId = Log.LastRecordId,
                items
            });
        }

        private static void HandleLogFiles(HttpListenerContext context)
        {
            var files = Log.ListLogFiles()
                .Select(file => new
                {
                    name = file.Name,
                    sizeBytes = file.SizeBytes,
                    modifiedLocal = file.ModifiedLocal.ToString("yyyy-MM-dd HH:mm:ss")
                })
                .ToArray();

            WriteJson(context.Response, 200, new
            {
                ok = true,
                directory = Log.LogDirectory,
                files
            });
        }

        private static void HandleLogFileContent(HttpListenerContext context)
        {
            string name = context.Request.QueryString["name"] ?? "";
            string? path = Log.ResolveLogFile(name);
            if (path == null)
            {
                WriteJson(context.Response, 404, new { ok = false, error = "找不到日志文件" });
                return;
            }

            (string content, bool truncated) = Log.ReadLogFileTail(path);
            WriteJson(context.Response, 200, new
            {
                ok = true,
                name = Path.GetFileName(path),
                truncated,
                content
            });
        }

        private static void HandleLogDownload(HttpListenerContext context)
        {
            string name = context.Request.QueryString["name"] ?? "";
            string? path = Log.ResolveLogFile(name);
            if (path == null)
            {
                WriteJson(context.Response, 404, new { ok = false, error = "找不到日志文件" });
                return;
            }

            try
            {
                var info = new FileInfo(path);
                string safeName = new string(info.Name.Where(ch => ch >= 32 && ch != '"' && ch != '\\').ToArray());

                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/plain; charset=utf-8";
                context.Response.AddHeader("Content-Disposition", $"attachment; filename=\"{safeName}\"");
                context.Response.ContentLength64 = info.Length;
                // The current daily log is held open by the writer; allow shared read and copy
                // exactly the length advertised so concurrent appends cannot overflow it.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    var buffer = new byte[64 * 1024];
                    long remaining = info.Length;
                    while (remaining > 0)
                    {
                        int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (read <= 0)
                            break;
                        context.Response.OutputStream.Write(buffer, 0, read);
                        remaining -= read;
                    }
                }
                context.Response.Close();
            }
            catch (Exception ex)
            {
                try { WriteJson(context.Response, 500, new { ok = false, error = ex.Message }); } catch { }
            }
        }

        private static void HandleUpdateStatus(HttpListenerContext context)
        {
            ServerConfig.UpdateSection config = ServerConfig.Current.Update;
            UpdateChecker.UpdateResult? result = UpdateChecker.LastResult;

            object? payload = null;
            if (result != null)
            {
                payload = new
                {
                    checkedNow = result.Checked,
                    updateAvailable = result.UpdateAvailable,
                    currentVersion = result.CurrentVersion,
                    latestVersion = result.LatestVersion,
                    source = result.Source,
                    url = result.Url ?? "",
                    error = result.Error ?? ""
                };
            }

            WriteJson(context.Response, 200, new
            {
                ok = true,
                checking = UpdateChecker.IsChecking,
                enabled = config.Enabled,
                repository = config.Repository,
                result = payload
            });
        }

        private static void HandleUpdateCheck(HttpListenerContext context)
        {
            ServerConfig.UpdateSection config = ServerConfig.Current.Update;
            if (!config.Enabled || string.IsNullOrWhiteSpace(config.Repository))
            {
                WriteJson(context.Response, 200, new
                {
                    ok = false,
                    error = "未启用更新检查或未配置 Update.Repository（owner/repo）。"
                });
                return;
            }

            UpdateChecker.CheckInBackground();
            WriteJson(context.Response, 200, new { ok = true, checking = true });
        }

        private static long ParseLong(string? text, long fallback = 0)
        {
            return long.TryParse(text, out long value) ? value : fallback;
        }

        // ------------------------------------------------------------------ access

        private static object SnapshotAccess()
        {
            ServerConfig.AccessSection access = ServerConfig.Current.Access;
            var banned = Game1.bannedUsers
                .Select(pair => new { ip = pair.Key, name = pair.Value })
                .ToArray();

            return new
            {
                whitelistEnabled = access.WhitelistEnabled,
                whitelist = access.Whitelist.ToArray(),
                muted = AccessControl.MutedEntries,
                banned
            };
        }

        private static void HandleAccess(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string action = GetString(body, "action").ToLowerInvariant();
            string value = GetString(body, "value");

            try
            {
                object result = RunOnMainThread(() => MutateAccess(action, value), 20000);
                WriteJson(context.Response, 200, result);
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        private static object MutateAccess(string action, string value)
        {
            ServerConfig.AccessSection access = ServerConfig.Current.Access;
            value = (value ?? "").Trim();

            switch (action)
            {
                case "on":
                    access.WhitelistEnabled = true;
                    ConfigLoader.Save();
                    return new { ok = true, message = "白名单已开启", access = SnapshotAccess() };

                case "off":
                    access.WhitelistEnabled = false;
                    ConfigLoader.Save();
                    return new { ok = true, message = "白名单已关闭", access = SnapshotAccess() };

                case "add":
                    if (value.Length == 0)
                        return new { ok = false, error = "名字或 ID 不能为空", access = SnapshotAccess() };
                    if (!access.Whitelist.Any(v => v.Equals(value, StringComparison.OrdinalIgnoreCase)))
                    {
                        access.Whitelist.Add(value);
                        ConfigLoader.Save();
                    }
                    return new { ok = true, message = $"已加入白名单：{value}", access = SnapshotAccess() };

                case "remove":
                    if (value.Length == 0)
                        return new { ok = false, error = "名字或 ID 不能为空", access = SnapshotAccess() };
                    int removed = access.Whitelist.RemoveAll(v => v.Equals(value, StringComparison.OrdinalIgnoreCase));
                    if (removed > 0)
                        ConfigLoader.Save();
                    return new
                    {
                        ok = removed > 0,
                        message = removed > 0 ? $"已移出白名单：{value}" : $"{value} 不在白名单中",
                        access = SnapshotAccess()
                    };

                case "unban":
                    if (value.Length == 0)
                        return new { ok = false, error = "IP 不能为空", access = SnapshotAccess() };
                    bool banned = Game1.bannedUsers.Remove(value);
                    return new
                    {
                        ok = banned,
                        message = banned ? $"已解除封禁：{value}" : $"未找到封禁记录：{value}",
                        access = SnapshotAccess()
                    };

                default:
                    return new { ok = false, error = "未知操作", access = SnapshotAccess() };
            }
        }

        private static void HandleMute(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string action = GetString(body, "action").ToLowerInvariant();
            string value = GetString(body, "value").Trim();

            object result = RunOnMainThread<object>(() =>
            {
                if (value.Length == 0)
                    return new { ok = false, error = "名字或 ID 不能为空", access = SnapshotAccess() };

                bool changed = action switch
                {
                    "mute" => AccessControl.Mute(value),
                    "unmute" => AccessControl.Unmute(value),
                    _ => false
                };

                string message = action switch
                {
                    "mute" => changed ? $"已禁言：{value}" : $"{value} 已在禁言名单中",
                    "unmute" => changed ? $"已解除禁言：{value}" : $"{value} 不在禁言名单中",
                    _ => "未知操作"
                };

                return new
                {
                    ok = action is "mute" or "unmute",
                    message,
                    access = SnapshotAccess()
                };
            }, 20000);

            WriteJson(context.Response, 200, result);
        }

        // ------------------------------------------------------------------ config

        private static void HandleConfigList(HttpListenerContext context)
        {
            var groups = ServerSettings.Snapshot()
                .GroupBy(setting => setting.Group)
                .Select(group => new
                {
                    group = group.Key,
                    items = group.Select(setting => new
                    {
                        key = setting.Key,
                        label = setting.Label,
                        value = setting.Value,
                        kind = setting.Kind.ToString().ToLowerInvariant(),
                        needsRestart = setting.NeedsRestart,
                        required = setting.Required,
                        hint = setting.Hint,
                        choices = setting.Choices
                    }).ToArray()
                })
                .ToArray();

            WriteJson(context.Response, 200, new { ok = true, groups });
        }

        private static void HandleConfigSet(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string key = GetString(body, "key");
            string value = GetString(body, "value");

            if (key.Length == 0)
            {
                WriteJson(context.Response, 200, new { ok = false, error = "缺少 key" });
                return;
            }

            try
            {
                object result = RunOnMainThread(() =>
                {
                    string? error = ServerSettings.Set(key, value, out bool needsRestart);
                    return new { ok = error == null, error = error ?? "", needsRestart };
                }, 20000);
                WriteJson(context.Response, 200, result);
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        // ------------------------------------------------------------------ backups

        private static void HandleBackupList(HttpListenerContext context)
        {
            var items = BackupManager.ListBackups()
                .Select(entry => new
                {
                    fileName = entry.FileName,
                    sizeBytes = entry.SizeBytes,
                    modifiedLocal = entry.ModifiedLocal.ToString("yyyy-MM-dd HH:mm:ss")
                })
                .ToArray();

            WriteJson(context.Response, 200, new
            {
                ok = true,
                root = BackupManager.ResolveBackupRoot(),
                items
            });
        }

        private static void HandleBackupCreate(HttpListenerContext context)
        {
            bool saved;
            try
            {
                saved = RunOnMainThread(() => SaveManager.WriteWorldSave(), 90000);
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 200, new { ok = false, message = "保存世界超时，未创建备份" });
                return;
            }

            if (!saved)
            {
                WriteJson(context.Response, 200, new { ok = false, message = "保存世界失败，未创建备份" });
                return;
            }

            // Zipping happens on the listener thread so the simulation loop keeps ticking.
            bool ok = BackupManager.BackupNow("WebUI");
            WriteJson(context.Response, 200, new
            {
                ok,
                message = ok ? "备份完成" : "备份失败，详情见服务端日志。"
            });
        }

        private static void HandleBackupVerify(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string name = GetString(body, "name");
            if (name.Length == 0)
            {
                WriteJson(context.Response, 200, new { ok = false, error = "缺少备份文件名" });
                return;
            }

            bool ok = BackupManager.Verify(name, out string message);
            WriteJson(context.Response, 200, new { ok, message });
        }

        private static void HandleBackupRestore(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string name = GetString(body, "name");
            if (name.Length == 0)
            {
                WriteJson(context.Response, 200, new { ok = false, error = "缺少备份文件名" });
                return;
            }

            bool online = RunOnMainThread(
                () => (Program.ActiveServer?.ActivePeerCount ?? 0) > 0, 10000);
            if (online)
            {
                WriteJson(context.Response, 200,
                    new { ok = false, error = "有玩家在线时不能恢复备份，请先让玩家离开", message = "", folder = "" });
                return;
            }

            try
            {
                // Extraction is pure file I/O and no longer blocks the simulation loop.
                string? folder = BackupManager.RestoreToNewWorld(name, out string message);
                if (folder == null)
                {
                    WriteJson(context.Response, 200, new { ok = false, error = "", message, folder = "" });
                    return;
                }

                string folderName = System.IO.Path.GetFileName(folder);
                RunOnMainThread<object?>(() =>
                {
                    ServerConfig.Current.Paths.NextWorldSave = folderName;
                    ConfigLoader.MarkEdited("Paths.NextWorldSave");
                    ConfigLoader.Save();
                    return null;
                }, 20000);

                WriteJson(context.Response, 200, new
                {
                    ok = true,
                    error = "",
                    message = $"已恢复到 {folderName}，重启后自动载入",
                    folder = folder
                });
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message, message = "", folder = "" });
            }
        }

        private static void HandleBackupDownload(HttpListenerContext context)
        {
            string name = context.Request.QueryString["name"] ?? "";
            string? path = BackupManager.ResolveBackupFile(name);
            if (path == null)
            {
                WriteJson(context.Response, 404, new { ok = false, error = "找不到备份文件" });
                return;
            }

            try
            {
                var info = new FileInfo(path);
                string safeName = new string(info.Name.Where(ch => ch >= 32 && ch != '"' && ch != '\\').ToArray());

                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/zip";
                context.Response.AddHeader("Content-Disposition", $"attachment; filename=\"{safeName}\"");
                context.Response.ContentLength64 = info.Length;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                    stream.CopyTo(context.Response.OutputStream);
                context.Response.Close();
            }
            catch (Exception ex)
            {
                try { WriteJson(context.Response, 500, new { ok = false, error = ex.Message }); } catch { }
            }
        }

        // ------------------------------------------------------------------ saves

        private static void HandleSavesList(HttpListenerContext context)
        {
            ServerConfig.PathsSection paths = ServerConfig.Current.Paths;
            string active = SaveManager.ActiveWorldFolder ?? "";
            string selected = paths.WorldSave ?? "";
            string next = paths.NextWorldSave ?? "";

            var items = SaveSelection.ListSaves()
                .Select(save => new
                {
                    folder = save.FolderName,
                    farm = save.FarmName,
                    host = save.HostName,
                    calendar = save.Calendar,
                    savedLocal = save.WrittenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                    sizeBytes = save.SizeBytes,
                    active = string.Equals(save.FolderName, active, StringComparison.OrdinalIgnoreCase),
                    selected = string.Equals(save.FolderName, selected, StringComparison.OrdinalIgnoreCase),
                    next = string.Equals(save.FolderName, next, StringComparison.OrdinalIgnoreCase)
                })
                .ToArray();

            WriteJson(context.Response, 200, new
            {
                ok = true,
                root = paths.ResolveSavesRoot(),
                active,
                selected,
                next,
                saves = items
            });
        }

        private static void HandleSavesAction(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string action = GetString(body, "action").ToLowerInvariant();
            string name = GetString(body, "name").Trim();
            bool confirm = GetBool(body, "confirm");

            if (name.Length == 0 && !action.Equals("clear", StringComparison.OrdinalIgnoreCase))
            {
                WriteJson(context.Response, 200, new { ok = false, error = "缺少世界名" });
                return;
            }

            try
            {
                switch (action)
                {
                    case "clear":
                    {
                        object cleared = RunOnMainThread(() =>
                        {
                            ServerConfig.Current.Paths.NextWorldSave = "";
                            ConfigLoader.MarkEdited("Paths.NextWorldSave");
                            bool saved = ConfigLoader.Save();
                            return saved
                                ? new { ok = true, error = "", message = "已取消下次启动排队" }
                                : new { ok = false, error = "写入配置失败，详见日志", message = "" };
                        }, 20000);
                        WriteJson(context.Response, 200, cleared);
                        return;
                    }

                    case "use":
                    {
                        object result = RunOnMainThread(() =>
                        {
                            SaveSelection.SaveInfo? match = SaveSelection.ListSaves()
                                .FirstOrDefault(save => string.Equals(save.FolderName, name, StringComparison.OrdinalIgnoreCase));
                            if (match == null)
                                return new { ok = false, error = $"找不到世界 '{name}'", message = "" };

                            if (string.Equals(match.FolderName, SaveManager.ActiveWorldFolder, StringComparison.OrdinalIgnoreCase))
                                return new { ok = false, error = "该世界正在运行，无需切换", message = "" };

                            ServerConfig.Current.Paths.NextWorldSave = match.FolderName;
                            ConfigLoader.MarkEdited("Paths.NextWorldSave");
                            bool saved = ConfigLoader.Save();
                            return saved
                                ? new { ok = true, error = "", message = $"已设为下次启动：{match.FolderName}" }
                                : new { ok = false, error = "写入配置失败，详见日志", message = "" };
                        }, 20000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    case "delete":
                    {
                        if (!confirm)
                        {
                            WriteJson(context.Response, 200,
                                new { ok = false, error = "删除会永久移除存档，请再次确认", message = "" });
                            return;
                        }

                        object result = RunOnMainThread(() =>
                        {
                            SaveSelection.SaveInfo? save = SaveSelection.ListSaves()
                                .FirstOrDefault(candidate => string.Equals(candidate.FolderName, name, StringComparison.OrdinalIgnoreCase));
                            if (save == null)
                                return new { ok = false, error = $"找不到世界 '{name}'", message = "" };

                            if (string.Equals(save.FolderName, SaveManager.ActiveWorldFolder, StringComparison.OrdinalIgnoreCase))
                                return new { ok = false, error = "当前正在运行的世界不能删除", message = "" };

                            string root = Path.GetFullPath(ServerConfig.Current.Paths.ResolveSavesRoot());
                            string directory = Path.GetFullPath(Path.Combine(root, save.FolderName));
                            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                                + Path.DirectorySeparatorChar;
                            if (!directory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                                return new { ok = false, error = "世界路径无效", message = "" };

                            try
                            {
                                Directory.Delete(directory, recursive: true);
                                if (string.Equals(ServerConfig.Current.Paths.NextWorldSave, save.FolderName, StringComparison.OrdinalIgnoreCase))
                                {
                                    ServerConfig.Current.Paths.NextWorldSave = "";
                                    ConfigLoader.MarkEdited("Paths.NextWorldSave");
                                    ConfigLoader.Save();
                                }
                                return new { ok = true, error = "", message = $"已删除世界 '{save.FolderName}'" };
                            }
                            catch (Exception ex)
                            {
                                return new { ok = false, error = $"删除失败：{ex.Message}", message = "" };
                            }
                        }, 60000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    default:
                        WriteJson(context.Response, 200, new { ok = false, error = "未知操作" });
                        return;
                }
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 504, new { ok = false, error = "操作超时" });
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        // ------------------------------------------------------------------ frp

        private static object BuildFrp()
        {
            ServerConfig.FrpSection config = ServerConfig.Current.Frp;
            string executable = FrpManager.ResolveExecutable();
            string configPath = FrpManager.ResolveConfigPath();
            int localPort = config.LocalPort > 0 ? config.LocalPort : ServerConfig.Current.Network.Port;

            return new
            {
                ok = true,
                enabled = config.Enabled,
                state = FrpManager.State.ToString(),
                pid = FrpManager.ProcessId,
                lastError = FrpManager.LastError,
                executablePath = executable,
                configPath,
                executableExists = executable.Length > 0 && File.Exists(executable),
                configExists = File.Exists(configPath),
                localAddress = config.LocalAddress,
                localPort,
                remotePort = config.RemotePort > 0 ? config.RemotePort : localPort,
                nodeHost = config.NodeHost,
                nodePort = config.NodePort,
                tunnelType = config.TunnelType,
                autoStart = config.AutoStart,
                restartOnExit = config.RestartOnExit,
                detectLoopback = config.DetectLoopback,
                loopback = FrpManager.AllPeersLoopback(Program.ActiveServer),
                sakuraMode = FrpManager.IsSakuraMode,
                sakuraAccessKeySet = FrpManager.SakuraAccessKeySet,
                sakuraTunnelId = config.SakuraTunnelId,
                sakuraAddress = FrpManager.SakuraAddress,
                domainAddress = FrpManager.DomainAddress,
                recentOutput = FrpManager.RecentOutput,
                statusText = FrpManager.StatusText(Program.ActiveServer),
                doctorText = FrpManager.DoctorText(Program.ActiveServer)
            };
        }

        private static void HandleFrpSakura(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            bool hasKey = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("accessKey", out _);
            string accessKey = GetString(body, "accessKey");
            bool hasTunnel = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("tunnelId", out _);
            int tunnelId = GetInt(body, "tunnelId");
            bool clearKey = GetBool(body, "clearKey");

            var result = RunOnMainThread(() =>
            {
                ServerConfig.FrpSection config = ServerConfig.Current.Frp;

                bool keyEdited = false;
                if (clearKey)
                {
                    config.SakuraAccessKey = "";
                    keyEdited = true;
                }
                else if (hasKey && accessKey.Trim().Length > 0)
                {
                    config.SakuraAccessKey = accessKey.Trim();
                    keyEdited = true;
                }

                if (hasTunnel)
                    config.SakuraTunnelId = Math.Max(0, tunnelId);

                if (FrpManager.IsSakuraMode)
                    config.Enabled = true;

                if (keyEdited)
                    ConfigLoader.MarkEdited("Frp.SakuraAccessKey");
                ConfigLoader.Save();
                return new
                {
                    ok = true,
                    message = "樱花直连设置已保存",
                    sakuraMode = FrpManager.IsSakuraMode,
                    sakuraAccessKeySet = FrpManager.SakuraAccessKeySet,
                    sakuraTunnelId = config.SakuraTunnelId
                };
            }, 20000);

            WriteJson(context.Response, 200, result);
        }

        private static void HandleFrpAction(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string action = GetString(body, "action").ToLowerInvariant();
            bool force = GetBool(body, "force");

            try
            {
                switch (action)
                {
                    case "start":
                        WriteJson(context.Response, 200, new { ok = FrpManager.Start(out string startMessage), message = startMessage });
                        return;

                    case "stop":
                        WriteJson(context.Response, 200, new { ok = FrpManager.Stop(out string stopMessage), message = stopMessage });
                        return;

                    case "restart":
                        WriteJson(context.Response, 200, new { ok = FrpManager.Restart(out string restartMessage), message = restartMessage });
                        return;

                    case "download":
                    {
                        string? path = FrpDownloader.Download(force, out string downloadMessage);
                        WriteJson(context.Response, 200, new { ok = path != null, message = downloadMessage });
                        return;
                    }

                    case "configsave":
                    {
                        string configPath = FrpManager.ResolveConfigPath();
                        string? directory = Path.GetDirectoryName(configPath);
                        if (!string.IsNullOrEmpty(directory))
                            Directory.CreateDirectory(directory);
                        if (File.Exists(configPath))
                        {
                            WriteJson(context.Response, 200, new { ok = false, error = $"配置文件已存在：{configPath}" });
                            return;
                        }
                        File.WriteAllText(configPath, FrpManager.BuildTemplate());
                        WriteJson(context.Response, 200, new { ok = true, message = $"已生成模板：{configPath}" });
                        return;
                    }

                    case "doctor":
                        WriteJson(context.Response, 200, new
                        {
                            ok = true,
                            text = FrpManager.DoctorText(Program.ActiveServer)
                        });
                        return;

                    default:
                        WriteJson(context.Response, 200, new { ok = false, error = "未知操作" });
                        return;
                }
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        // ------------------------------------------------------------------ sakura panel

        private static void HandleSakuraPanel(HttpListenerContext context)
        {
            ServerConfig.FrpSection config = ServerConfig.Current.Frp;
            string key = config.SakuraAccessKey ?? "";
            if (string.IsNullOrWhiteSpace(key))
            {
                WriteJson(context.Response, 200,
                    new { ok = false, error = "请先在上方填写并保存访问密钥。" });
                return;
            }

            // Fetch account, nodes and tunnels in parallel; each request has a 15s timeout.
            Task<SakuraApi.Result<SakuraApi.UserInfo>> userTask =
                Task.Run(() => SakuraApi.GetUser(key));
            Task<SakuraApi.Result<List<SakuraApi.NodeInfo>>> nodesTask =
                Task.Run(() => SakuraApi.GetNodes(key));
            Task<SakuraApi.Result<List<SakuraApi.TunnelInfo>>> tunnelsTask =
                Task.Run(() => SakuraApi.GetTunnels(key));
            Task.WaitAll(userTask, nodesTask, tunnelsTask);

            SakuraApi.Result<SakuraApi.UserInfo> user = userTask.Result;
            if (!user.Ok)
            {
                WriteJson(context.Response, 200, new { ok = false, error = user.Error });
                return;
            }

            SakuraApi.Result<List<SakuraApi.NodeInfo>> nodes = nodesTask.Result;
            SakuraApi.Result<List<SakuraApi.TunnelInfo>> tunnels = tunnelsTask.Result;

            List<SakuraApi.NodeInfo> nodeList = nodes.Ok ? nodes.Value! : new List<SakuraApi.NodeInfo>();

            var nodeItems = new List<object>();
            foreach (SakuraApi.NodeInfo node in nodeList)
            {
                nodeItems.Add(new
                {
                    id = node.Id,
                    name = node.Name,
                    host = node.Host,
                    description = node.Description,
                    allowsCreate = node.AllowsCreate,
                    allowsUdp = node.AllowsUdp,
                    offline = node.IsOffline,
                    usable = node.Usable
                });
            }

            var tunnelItems = new List<object>();
            if (tunnels.Ok)
            {
                foreach (SakuraApi.TunnelInfo tunnel in tunnels.Value!)
                {
                    tunnelItems.Add(new
                    {
                        id = tunnel.Id,
                        name = tunnel.Name,
                        type = tunnel.Type,
                        nodeId = tunnel.NodeId,
                        localIp = tunnel.LocalIp,
                        localPort = tunnel.LocalPort,
                        remote = tunnel.Remote,
                        online = tunnel.Online,
                        status = tunnel.Status,
                        statusReason = tunnel.StatusReason,
                        address = SakuraApi.BuildAddress(tunnel, nodeList)
                    });
                }
            }

            SakuraApi.UserInfo info = user.Value!;
            WriteJson(context.Response, 200, new
            {
                ok = true,
                user = new
                {
                    name = info.Name,
                    speed = info.Speed,
                    tunnelLimit = info.TunnelLimit,
                    realName = info.RealName,
                    banReason = info.BanReason
                },
                traffic = new
                {
                    used = info.TrafficUsed,
                    usedText = SakuraApi.FormatTraffic(info.TrafficUsed),
                    remaining = info.TrafficRemaining,
                    remainingText = SakuraApi.FormatTraffic(info.TrafficRemaining)
                },
                nodesError = nodes.Ok ? "" : nodes.Error,
                tunnelsError = tunnels.Ok ? "" : tunnels.Error,
                nodes = nodeItems,
                tunnels = tunnelItems,
                localPortDefault = config.LocalPort > 0 ? config.LocalPort : ServerConfig.Current.Network.Port,
                sakuraTunnelId = config.SakuraTunnelId
            });
        }

        private static void HandleSakuraCreate(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string name = GetString(body, "name").Trim();
            string type = GetString(body, "type").Trim();
            int nodeId = GetInt(body, "node");
            int localPort = GetInt(body, "localPort");
            if (localPort <= 0)
                localPort = ServerConfig.Current.Network.Port;

            string key = ServerConfig.Current.Frp.SakuraAccessKey ?? "";
            SakuraApi.Result<SakuraApi.TunnelInfo> result =
                SakuraApi.CreateTunnel(key, name, type, nodeId, localPort);

            object? tunnelPayload = null;
            if (result.Ok)
            {
                SakuraApi.TunnelInfo tunnel = result.Value!;
                tunnelPayload = new
                {
                    id = tunnel.Id,
                    name = tunnel.Name,
                    type = tunnel.Type,
                    nodeId = tunnel.NodeId,
                    localPort = tunnel.LocalPort,
                    remote = tunnel.Remote
                };
            }

            WriteJson(context.Response, 200, new
            {
                ok = result.Ok,
                error = result.Error,
                message = result.Ok ? "隧道已创建，可在下方列表中点击「使用」" : "",
                tunnel = tunnelPayload
            });
        }

        // ------------------------------------------------------------------ plugins

        private static void HandlePluginsList(HttpListenerContext context)
        {
            var plugins = PluginHost.Discovered
                .Select(item => new
                {
                    name = item.Name,
                    version = item.Version,
                    package = item.PackageName,
                    author = item.Manifest?.Author ?? "",
                    sourcePath = item.SourcePath,
                    dataPath = item.DataPath,
                    status = item.Status.ToString(),
                    error = item.Error ?? "",
                    isBundle = item.IsBundle,
                    permissions = item.Permissions,
                    updateUrl = item.UpdateUrl ?? ""
                })
                .ToArray();

            var totals = new
            {
                total = plugins.Length,
                loaded = plugins.Count(item => item.status == "Loaded"),
                disabled = plugins.Count(item => item.status == "Disabled"),
                failed = plugins.Count(item => item.status == "Failed")
            };

            WriteJson(context.Response, 200, new
            {
                ok = true,
                root = PluginHost.RootDirectory,
                totals,
                plugins
            });
        }

        private static void HandlePluginsAction(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string action = GetString(body, "action").ToLowerInvariant();
            string name = GetString(body, "name").Trim();
            string value = GetString(body, "value").Trim();

            try
            {
                switch (action)
                {
                    case "reload":
                    {
                        object result = RunOnMainThread(() =>
                        {
                            if (name.Length == 0 || name.Equals("all", StringComparison.OrdinalIgnoreCase))
                            {
                                string message = PluginHost.ReloadAll(ServerConfig.Current);
                                return new { ok = true, message };
                            }

                            string? error = PluginHost.Reload(ServerConfig.Current, name);
                            return new { ok = error == null, message = error ?? $"已重载插件 '{name}'" };
                        }, 60000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    case "enable":
                    case "disable":
                    {
                        bool enable = action == "enable";
                        object result = RunOnMainThread(() =>
                        {
                            string? error = PluginHost.SetEnabled(ServerConfig.Current, name, enable);
                            return new
                            {
                                ok = error == null,
                                message = error ?? $"已{(enable ? "启用" : "禁用")}插件 '{name}'"
                            };
                        }, 30000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    case "delete":
                    {
                        object result = RunOnMainThread(() =>
                        {
                            string? error = PluginHost.Delete(ServerConfig.Current, name);
                            return new
                            {
                                ok = error == null,
                                message = error ?? $"已删除插件包 '{name}'（数据目录保留）"
                            };
                        }, 30000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    case "install":
                        RunPluginCommand(context, $"plugins install \"{value}\"");
                        return;

                    case "update":
                        RunPluginCommand(context, name.Length == 0 || name.Equals("all", StringComparison.OrdinalIgnoreCase)
                            ? "plugins update all"
                            : $"plugins update \"{name}\"");
                        return;

                    case "check-updates":
                        RunPluginCommand(context, "plugins check-updates");
                        return;

                    case "info":
                        RunPluginCommand(context, $"plugins info \"{name}\"");
                        return;

                    case "stats":
                        RunPluginCommand(context, name.Length > 0 ? $"plugins stats \"{name}\"" : "plugins stats");
                        return;

                    case "config":
                        RunPluginCommand(context, $"plugins config \"{name}\"");
                        return;

                    default:
                        WriteJson(context.Response, 200, new { ok = false, error = "未知操作" });
                        return;
                }
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 504, new { ok = false, error = "操作超时" });
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        private static void RunPluginCommand(HttpListenerContext context, string command)
        {
            var output = new BufferingOutput();
            try
            {
                RunOnMainThread<object?>(() =>
                {
                    Program.ExecuteCommand(command, CommandSource.Console, "WebUI", 0, output);
                    return null;
                }, 60000);
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 504, new { ok = false, error = "命令执行超时" });
                return;
            }

            IReadOnlyList<string> lines = output.Lines;
            bool ok = !lines.Any(line => line.StartsWith("✗"));
            WriteJson(context.Response, 200, new { ok, command, output = lines });
        }

        // ------------------------------------------------------------------ command / world

        private static void HandleWebCommand(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string command = GetString(body, "command").Trim();
            if (command.Length == 0)
            {
                WriteJson(context.Response, 200, new { ok = false, error = "命令不能为空" });
                return;
            }

            var output = new BufferingOutput();
            try
            {
                RunOnMainThread<object?>(() =>
                {
                    Program.ExecuteCommand(command, CommandSource.Console, "WebUI", 0, output);
                    return null;
                }, 30000);
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 504, new { ok = false, error = "命令执行超时" });
                return;
            }

            WriteJson(context.Response, 200, new { ok = true, command, output = output.Lines });
        }

        private static void HandleWorldAction(HttpListenerContext context)
        {
            JsonElement body = ReadJsonBody(context.Request);
            string action = GetString(body, "action").ToLowerInvariant();

            try
            {
                switch (action)
                {
                    case "save":
                    {
                        var result = RunOnMainThread(() =>
                        {
                            bool ok = ServerConfig.Current.Simulation.AsyncSave
                                ? SaveManager.WriteWorldSaveAsync()
                                : SaveManager.WriteWorldSave();
                            return new
                            {
                                ok,
                                message = ok
                                    ? (ServerConfig.Current.Simulation.AsyncSave ? "已生成存档快照，正在后台写入" : "世界已保存")
                                    : "保存失败，详见日志"
                            };
                        }, 60000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    case "resync":
                    {
                        var result = RunOnMainThread(() =>
                        {
                            Program.ActiveServer?.ResyncAlwaysActiveLocationsToAllPeers("WebUI");
                            return new { ok = true, message = "已重新同步 AlwaysActive 地图" };
                        }, 20000);
                        WriteJson(context.Response, 200, result);
                        return;
                    }

                    case "sleep":
                        Program.RunOnMainThread(() =>
                        {
                            try
                            {
                                if (Program.ActiveServer != null)
                                    OvernightCoordinator.ForceSleep(Program.ActiveServer, "WebUI");
                            }
                            catch (Exception ex)
                            {
                                Log.Warn("WebUI", $"强制进入下一天失败：{ex.Message}");
                            }
                        });
                        WriteJson(context.Response, 200, new { ok = true, message = "已请求进入下一天，请稍候" });
                        return;

                    default:
                        WriteJson(context.Response, 200, new { ok = false, error = "未知操作" });
                        return;
                }
            }
            catch (TimeoutException)
            {
                WriteJson(context.Response, 504, new { ok = false, error = "操作超时" });
            }
            catch (Exception ex)
            {
                WriteJson(context.Response, 500, new { ok = false, error = ex.Message });
            }
        }

        // ------------------------------------------------------------------ static assets

        private static string ResolveWebRoot() =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "webui");

        private static void ServeStatic(HttpListenerContext context, string path)
        {
            if (!string.Equals(context.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(context.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
            {
                WriteJson(context.Response, 405, new { ok = false, error = "method not allowed" });
                return;
            }

            string root = ResolveWebRoot();
            if (!Directory.Exists(root))
            {
                WriteText(context.Response, 404, "WebUI 未安装：缺少 webui 目录");
                return;
            }

            string requested = Uri.UnescapeDataString(path);
            if (requested.Length == 0 || requested == "/")
                requested = "/index.html";

            string relative = requested.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string rootFull = Path.GetFullPath(root);
            string full = Path.GetFullPath(Path.Combine(rootFull, relative));

            if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase))
            {
                WriteJson(context.Response, 403, new { ok = false, error = "forbidden" });
                return;
            }

            if (Directory.Exists(full))
                full = Path.Combine(full, "index.html");

            if (!File.Exists(full))
            {
                WriteText(context.Response, 404, "not found");
                return;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(full);
            }
            catch (Exception ex)
            {
                WriteText(context.Response, 500, ex.Message);
                return;
            }

            context.Response.StatusCode = 200;
            context.Response.ContentType = ContentTypeFor(full);
            context.Response.ContentLength64 = bytes.Length;
            context.Response.Headers["Cache-Control"] = "no-cache";
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        private static string ContentTypeFor(string file)
        {
            string extension = Path.GetExtension(file).ToLowerInvariant();
            return extension switch
            {
                ".html" => "text/html; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".js" or ".mjs" => "text/javascript; charset=utf-8",
                ".json" => "application/json; charset=utf-8",
                ".svg" => "image/svg+xml",
                ".woff2" => "font/woff2",
                ".woff" => "font/woff",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".ico" => "image/x-icon",
                ".webp" => "image/webp",
                ".txt" => "text/plain; charset=utf-8",
                _ => "application/octet-stream"
            };
        }

        // ------------------------------------------------------------------ json helpers

        private static JsonElement ReadJsonBody(HttpListenerRequest request)
        {
            string text;
            try
            {
                text = ReadBodyLimited(request, 1024 * 1024);
            }
            catch (InvalidOperationException)
            {
                return default;
            }

            if (string.IsNullOrWhiteSpace(text))
                return default;

            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
            catch
            {
                return default;
            }
        }

        private static string GetString(JsonElement body, string name)
        {
            if (body.ValueKind == JsonValueKind.Object &&
                body.TryGetProperty(name, out JsonElement element))
            {
                if (element.ValueKind == JsonValueKind.String)
                    return element.GetString() ?? "";
                if (element.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    return element.ToString();
            }
            return "";
        }

        private static int GetInt(JsonElement body, string name)
        {
            if (body.ValueKind == JsonValueKind.Object &&
                body.TryGetProperty(name, out JsonElement element))
            {
                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int number))
                    return number;
                if (element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), out int parsed))
                    return parsed;
            }
            return 0;
        }

        private static bool GetBool(JsonElement body, string name)
        {
            if (body.ValueKind == JsonValueKind.Object &&
                body.TryGetProperty(name, out JsonElement element))
            {
                return element.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String => bool.TryParse(element.GetString(), out bool parsed) && parsed,
                    _ => false
                };
            }
            return false;
        }
    }
}
