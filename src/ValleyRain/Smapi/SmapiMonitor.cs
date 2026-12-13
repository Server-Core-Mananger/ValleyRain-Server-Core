using System;
using System.Collections.Generic;
using StardewModdingAPI;
using StardewModdingAPI.Framework.Logging;
using ServerLog = ValleyRain.Cli.Log;
using ServerLogLevel = ValleyRain.Cli.LogLevel;
using SmapiLogLevel = StardewModdingAPI.LogLevel;

namespace ValleyRain.Smapi
{
    /// <summary>
    /// Routes one SMAPI mod's <see cref="IMonitor"/> output into the server log under
    /// the <c>SMAPI:&lt;UniqueID&gt;</c> category, so mod messages stay attributable and
    /// respect the server's own log level.
    /// </summary>
    internal sealed class SmapiMonitor : IMonitor
    {
        private readonly string _category;
        private readonly HashSet<string> _loggedOnce = new(StringComparer.Ordinal);
        private bool _texturePropagationReported;

        public SmapiMonitor(string? uniqueId, string? displayName)
        {
            string id = string.IsNullOrWhiteSpace(uniqueId) ? "unknown" : uniqueId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? id : displayName.Trim();
            _category = "SMAPI:" + id;
        }

        /// <summary>The mod name used in host-side messages.</summary>
        public string DisplayName { get; }

        /// <inheritdoc />
        public bool IsVerbose => ServerLog.MinimumLevel <= ServerLogLevel.Debug;

        /// <inheritdoc />
        public void Log(string message, SmapiLogLevel level = SmapiLogLevel.Trace)
        {
            Write(message, level);
        }

        /// <inheritdoc />
        public void LogOnce(string message, SmapiLogLevel level = SmapiLogLevel.Trace)
        {
            lock (_loggedOnce)
            {
                if (_loggedOnce.Count > 1000)
                    _loggedOnce.Clear();

                if (!_loggedOnce.Add((int)level + "\u0000" + message))
                    return;
            }

            Write(message, level);
        }

        /// <inheritdoc />
        public void VerboseLog(string message)
        {
            if (IsVerbose)
                ServerLog.Debug(_category, message);
        }

        /// <inheritdoc />
        public void VerboseLog(ref VerboseLogStringHandler message)
        {
            if (!IsVerbose)
                return;

            ServerLog.Debug(_category, message.ToString());
        }

        private void Write(string message, SmapiLogLevel level)
        {
            // Headless textures are metadata-only stubs (width/height, no pixels), so SMAPI's in-place
            // texture propagation can never copy data. Report it once at Debug instead of an ERROR per asset.
            if (level == SmapiLogLevel.Error &&
                message.Contains("propagating changes to asset", StringComparison.Ordinal))
            {
                if (!_texturePropagationReported)
                {
                    _texturePropagationReported = true;
                    ServerLog.Debug(_category, "无头环境跳过贴图热替换：服务端不渲染，贴图只保留尺寸元数据。");
                }
                return;
            }

            switch (level)
            {
                case SmapiLogLevel.Error:
                    ServerLog.Error(_category, message);
                    break;

                case SmapiLogLevel.Alert:
                case SmapiLogLevel.Warn:
                    ServerLog.Warn(_category, message);
                    break;

                case SmapiLogLevel.Info:
                    ServerLog.Info(_category, message);
                    break;

                case SmapiLogLevel.Debug:
                    ServerLog.Debug(_category, message);
                    break;

                default:
                    ServerLog.Trace(_category, message);
                    break;
            }
        }
    }
}

