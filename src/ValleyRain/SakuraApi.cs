#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// Minimal Sakura FRP panel client: account info, nodes, tunnels and tunnel creation.
    /// Authentication is only <c>Authorization: Bearer &lt;访问密钥&gt;</c>; error codes are carried
    /// in the response body (<c>{"code":401,"msg":"..."}</c>), not the HTTP status.
    /// </summary>
    internal static class SakuraApi
    {
        private const string BaseUrl = "https://api.natfrp.com/v4";

        private static readonly HttpClient Http = CreateClient();

        internal sealed class UserInfo
        {
            public string Name { get; init; } = "";
            public string Speed { get; init; } = "";
            public int TunnelLimit { get; init; }
            public int RealName { get; init; }
            public long TrafficUsed { get; init; }
            public long TrafficRemaining { get; init; }
            public string BanReason { get; init; } = "";
        }

        internal sealed class NodeInfo
        {
            public int Id { get; init; }
            public string Name { get; init; } = "";
            public string Host { get; init; } = "";
            public string Description { get; init; } = "";
            public int Flag { get; init; }

            public bool AllowsCreate => (Flag & (1 << 2)) != 0;
            public bool AllowsUdp => (Flag & (1 << 5)) != 0;
            public bool IsOffline => (Flag & (1 << 9)) != 0;
            public bool Usable => AllowsCreate && !IsOffline;
        }

        internal sealed class TunnelInfo
        {
            public int Id { get; init; }
            public string Name { get; init; } = "";
            public string Type { get; init; } = "";
            public int NodeId { get; init; }
            public string LocalIp { get; init; } = "";
            public int LocalPort { get; init; }
            public string Remote { get; init; } = "";
            public string Export { get; init; } = "";
            public bool Online { get; init; }
            public int Status { get; init; }
            public string StatusReason { get; init; } = "";
        }

        internal sealed class Result<T>
        {
            public bool Ok { get; init; }
            public T? Value { get; init; }
            public string Error { get; init; } = "";

            public static Result<T> Fail(string error) => new() { Ok = false, Error = error };
            public static Result<T> Success(T value) => new() { Ok = true, Value = value };
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ValleyRain-SakuraFrp/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            return client;
        }

        public static Result<UserInfo> GetUser(string accessKey)
        {
            var (ok, body, error) = Send(HttpMethod.Get, "/user/info", accessKey, null);
            if (!ok || body == null)
                return Result<UserInfo>.Fail(error);

            try
            {
                JsonElement root = body.Value;
                if (root.TryGetProperty("ban", out JsonElement ban))
                {
                    string title = ReadString(ban, "title");
                    string reason = ReadString(ban, "reason");
                    string expires = ReadString(ban, "expires_text");
                    return Result<UserInfo>.Success(new UserInfo
                    {
                        Name = ReadString(root, "name"),
                        BanReason = $"账号已被冻结：{title} {reason} {expires}".Trim()
                    });
                }

                return Result<UserInfo>.Success(new UserInfo
                {
                    Name = ReadString(root, "name"),
                    Speed = ReadString(root, "speed"),
                    TunnelLimit = ReadInt(root, "tunnels"),
                    RealName = ReadInt(root, "realname"),
                    TrafficUsed = ReadTraffic(root, 0),
                    TrafficRemaining = ReadTraffic(root, 1)
                });
            }
            catch (Exception ex)
            {
                return Result<UserInfo>.Fail($"解析账号信息失败：{ex.Message}");
            }
        }

        public static Result<List<NodeInfo>> GetNodes(string accessKey)
        {
            var (ok, body, error) = Send(HttpMethod.Get, "/nodes", accessKey, null);
            if (!ok || body == null)
                return Result<List<NodeInfo>>.Fail(error);

            try
            {
                var nodes = new List<NodeInfo>();
                if (body.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty property in body.Value.EnumerateObject())
                    {
                        if (!int.TryParse(property.Name, out int id))
                            continue;
                        nodes.Add(new NodeInfo
                        {
                            Id = id,
                            Name = ReadString(property.Value, "name"),
                            Host = ReadString(property.Value, "host"),
                            Description = ReadString(property.Value, "description"),
                            Flag = ReadInt(property.Value, "flag")
                        });
                    }
                }

                return Result<List<NodeInfo>>.Success(nodes.OrderBy(node => node.Id).ToList());
            }
            catch (Exception ex)
            {
                return Result<List<NodeInfo>>.Fail($"解析节点列表失败：{ex.Message}");
            }
        }

        public static Result<List<TunnelInfo>> GetTunnels(string accessKey)
        {
            var (ok, body, error) = Send(HttpMethod.Get, "/tunnels", accessKey, null);
            if (!ok || body == null)
                return Result<List<TunnelInfo>>.Fail(error);

            try
            {
                var tunnels = new List<TunnelInfo>();
                if (body.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in body.Value.EnumerateArray())
                        tunnels.Add(ReadTunnel(item));
                }

                return Result<List<TunnelInfo>>.Success(tunnels);
            }
            catch (Exception ex)
            {
                return Result<List<TunnelInfo>>.Fail($"解析隧道列表失败：{ex.Message}");
            }
        }

        public static Result<TunnelInfo> CreateTunnel(
            string accessKey, string name, string type, int nodeId, int localPort)
        {
            type = (type ?? "").Trim().ToLowerInvariant();
            if (type != "tcp" && type != "udp")
                return Result<TunnelInfo>.Fail("隧道类型必须是 tcp 或 udp。");
            if (nodeId <= 0)
                return Result<TunnelInfo>.Fail("请选择节点。");
            if (localPort is < 1 or > 65535)
                return Result<TunnelInfo>.Fail("本地端口必须介于 1–65535。");
            if (string.IsNullOrWhiteSpace(name))
                name = $"ValleyRain-{type}-{localPort}";

            var form = new Dictionary<string, string>
            {
                ["name"] = name.Trim(),
                ["type"] = type,
                ["node"] = nodeId.ToString(),
                ["local_ip"] = "127.0.0.1",
                ["local_port"] = localPort.ToString()
            };

            var (ok, body, error) = Send(HttpMethod.Post, "/tunnels", accessKey, form);
            if (!ok || body == null)
                return Result<TunnelInfo>.Fail(error);

            try
            {
                return Result<TunnelInfo>.Success(new TunnelInfo
                {
                    Id = ReadInt(body.Value, "id"),
                    Name = ReadString(body.Value, "name"),
                    Type = type,
                    NodeId = nodeId,
                    LocalIp = "127.0.0.1",
                    LocalPort = localPort,
                    Remote = ReadString(body.Value, "remote"),
                    Export = ReadString(body.Value, "export")
                });
            }
            catch (Exception ex)
            {
                return Result<TunnelInfo>.Fail($"解析创建结果失败：{ex.Message}");
            }
        }

        /// <summary>Builds the <c>host:port</c> address teammates should join with.</summary>
        public static string BuildAddress(TunnelInfo tunnel, IReadOnlyList<NodeInfo> nodes)
        {
            string host = nodes.FirstOrDefault(node => node.Id == tunnel.NodeId)?.Host ?? "";

            if (!string.IsNullOrWhiteSpace(tunnel.Export))
            {
                string[] parts = tunnel.Export.Split('|');
                if (parts.Length >= 3 && parts[2].Length > 0)
                {
                    string ip = parts[1].Length > 0 ? parts[1] : host;
                    if (ip.Length > 0)
                        return $"{ip}:{parts[2]}";
                }
            }

            string port = tunnel.Remote.Contains(':')
                ? tunnel.Remote[(tunnel.Remote.LastIndexOf(':') + 1)..]
                : tunnel.Remote;
            return host.Length > 0 && port.Length > 0 ? $"{host}:{port}" : "";
        }

        public static string FormatTraffic(long bytes)
        {
            if (bytes <= 0)
                return "未知";

            const double giga = 1024d * 1024 * 1024;
            return bytes >= giga ? $"{bytes / giga:0.##} GB" : $"{bytes / 1024d / 1024:0.#} MB";
        }

        private static (bool Ok, JsonElement? Body, string Error) Send(
            HttpMethod method, string path, string accessKey, Dictionary<string, string>? form)
        {
            if (string.IsNullOrWhiteSpace(accessKey))
                return (false, null, "请先填写并保存樱花 FRP 访问密钥。");

            try
            {
                using var request = new HttpRequestMessage(method, BaseUrl + path);
                request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {accessKey.Trim()}");
                if (form != null)
                    request.Content = new FormUrlEncodedContent(form);

                using HttpResponseMessage response = Http.SendAsync(request).GetAwaiter().GetResult();
                string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                if (string.IsNullOrWhiteSpace(text))
                {
                    return response.IsSuccessStatusCode
                        ? (true, null, "")
                        : (false, null, $"服务端返回 HTTP {(int)response.StatusCode}");
                }

                using JsonDocument document = JsonDocument.Parse(text);
                JsonElement root = document.RootElement;

                // Authentication failures surface as HTTP 500 with a code/message body.
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("code", out JsonElement code) &&
                    code.ValueKind == JsonValueKind.Number &&
                    code.GetInt32() != 0)
                {
                    int value = code.GetInt32();
                    string message = root.TryGetProperty("msg", out JsonElement m) ? m.GetString() ?? "" : "";
                    return (false, null, DescribeError(value, message));
                }

                return (true, root.Clone(), "");
            }
            catch (TaskCanceledException)
            {
                return (false, null, "请求樱花面板超时，请检查网络后重试。");
            }
            catch (Exception ex)
            {
                return (false, null, $"请求樱花面板失败：{ex.Message}");
            }
        }

        private static string DescribeError(int code, string message) => code switch
        {
            401 => $"访问密钥无效或已过期（{message}）。请到樱花面板重新复制访问密钥。",
            403 => $"无权访问（{message}）。可能未实名认证，或该功能未对账号开放。",
            404 => $"接口不存在（{message}）。",
            _ => string.IsNullOrWhiteSpace(message) ? $"面板返回错误代码 {code}" : $"{message}（代码 {code}）"
        };

        private static TunnelInfo ReadTunnel(JsonElement item) => new()
        {
            Id = ReadInt(item, "id"),
            Name = ReadString(item, "name"),
            Type = ReadString(item, "type"),
            NodeId = ReadInt(item, "node"),
            LocalIp = ReadString(item, "local_ip"),
            LocalPort = ReadInt(item, "local_port"),
            Remote = ReadString(item, "remote"),
            Export = ReadString(item, "export"),
            Online = item.TryGetProperty("online", out JsonElement online) && online.ValueKind == JsonValueKind.True,
            Status = ReadInt(item, "status"),
            StatusReason = ReadString(item, "status_reason")
        };

        private static string ReadString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
                return "";
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number => value.ToString(),
                _ => ""
            };
        }

        private static int ReadInt(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
                return 0;
            return value.ValueKind switch
            {
                JsonValueKind.Number => value.TryGetInt32(out int number) ? number : 0,
                JsonValueKind.String => int.TryParse(value.GetString(), out int parsed) ? parsed : 0,
                _ => 0
            };
        }

        private static long ReadTraffic(JsonElement element, int index)
        {
            if (element.ValueKind != JsonValueKind.Object ||
                !element.TryGetProperty("traffic", out JsonElement traffic) ||
                traffic.ValueKind != JsonValueKind.Array ||
                traffic.GetArrayLength() <= index)
            {
                return 0;
            }

            JsonElement item = traffic[index];
            return item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out long value) ? value : 0;
        }
    }
}
