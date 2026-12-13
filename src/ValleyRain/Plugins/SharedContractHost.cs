#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace ValleyRain
{
    /// <summary>
    /// 跨插件共享契约（<c>plugins/.shared/*.dll</c>）。
    ///
    /// 每个插件包都有自己的可回收 <see cref="AssemblyLoadContext"/>，同一个契约 DLL
    /// 分别打进两个包时会出现两份类型标识，<c>is</c>/<c>as</c> 判定失败，类型化服务
    /// 就无法互通。这里把契约 DLL 统一载入一个**不可回收**的加载上下文，所有插件包
    /// 解析到同一份程序集，类型标识随之一致。
    ///
    /// 代价是契约程序集无法热替换：替换 <c>.shared</c> 里的 DLL 需要重启服务端
    /// （日志与 <c>plugins doctor</c> 都会提示），重载插件包则不受影响。
    /// </summary>
    internal static class SharedContractHost
    {
        /// <summary>与 claims / locks 共用同一个 <c>.shared</c> 目录。</summary>
        public const string FolderName = ".shared";

        private sealed class Entry
        {
            public string FileName = "";
            public string Version = "";
            public long Length;
            public DateTime LastWriteUtc;
            public bool Changed;
            public Assembly Assembly = null!;
        }

        private static readonly object Sync = new();
        private static readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private static SharedLoadContext? _context;

        /// <summary>目录的绝对路径；未配置时为空。</summary>
        public static string DirectoryPath { get; private set; } = "";

        /// <summary>
        /// 读取（或刷新）<c>&lt;插件根&gt;/.shared</c>。可重复调用：新出现的 DLL 会被载入，
        /// 已载入的 DLL 若文件已变更只记一条警告（不可回收上下文无法重新载入）。
        /// </summary>
        public static void Configure(string pluginsRoot)
        {
            string directory = Path.Combine(pluginsRoot, FolderName);
            lock (Sync)
            {
                DirectoryPath = directory;
                _context ??= new SharedLoadContext();

                string[] files;
                try
                {
                    if (!System.IO.Directory.Exists(directory))
                        return;

                    files = System.IO.Directory
                        .GetFiles(directory, "*.dll", SearchOption.TopDirectoryOnly)
                        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"无法扫描共享契约目录 {directory}：{ex.Message}");
                    return;
                }

                var bytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in files)
                {
                    try
                    {
                        bytes[Path.GetFileNameWithoutExtension(path)] = File.ReadAllBytes(path);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Plugins", $"无法读取共享契约 '{Path.GetFileName(path)}'：{ex.Message}");
                    }
                }

                _context.SetAssemblies(bytes);

                foreach (string path in files)
                {
                    string simpleName = Path.GetFileNameWithoutExtension(path);
                    string fileName = Path.GetFileName(path);
                    var info = new FileInfo(path);

                    if (_entries.TryGetValue(simpleName, out Entry? existing))
                    {
                        if (!existing.Changed &&
                            (existing.Length != info.Length || existing.LastWriteUtc != info.LastWriteTimeUtc))
                        {
                            existing.Changed = true;
                            Log.Warn("Plugins",
                                $"共享契约 '{fileName}' 已变更，但共享契约上下文不可回收，需重启服务端后生效。");
                        }
                        continue;
                    }

                    if (!bytes.TryGetValue(simpleName, out byte[]? content))
                        continue;

                    try
                    {
                        Assembly assembly = _context.LoadFromBytes(content);
                        _entries[simpleName] = new Entry
                        {
                            FileName = fileName,
                            Version = assembly.GetName().Version?.ToString() ?? "",
                            Length = info.Length,
                            LastWriteUtc = info.LastWriteTimeUtc,
                            Assembly = assembly
                        };
                        Log.Debug("Plugins", $"共享契约已载入：{fileName}");
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Plugins",
                            $"无法载入共享契约 '{fileName}'：{ex.Message}（该文件将回退到插件包内副本）");
                    }
                }
            }
        }

        /// <summary>同名契约是否已由 <c>.shared</c> 提供（插件包内的副本应被忽略）。</summary>
        public static bool Provides(string? simpleName)
        {
            if (string.IsNullOrWhiteSpace(simpleName))
                return false;
            lock (Sync)
                return _entries.ContainsKey(simpleName);
        }

        public static bool TryGetAssembly(string? simpleName, out Assembly? assembly)
        {
            assembly = null;
            if (string.IsNullOrWhiteSpace(simpleName))
                return false;

            lock (Sync)
            {
                if (!_entries.TryGetValue(simpleName, out Entry? entry))
                    return false;

                assembly = entry.Assembly;
                return true;
            }
        }

        /// <summary>供 <c>plugins doctor</c> 输出：文件名与版本，变更未生效时附提示。</summary>
        public static IReadOnlyList<string> Describe()
        {
            lock (Sync)
            {
                return _entries.Values
                    .OrderBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                    .Select(entry =>
                    {
                        string text = string.IsNullOrWhiteSpace(entry.Version)
                            ? entry.FileName
                            : $"{entry.FileName} v{entry.Version}";
                        return entry.Changed ? text + "（已变更，待重启）" : text;
                    })
                    .ToArray();
            }
        }
    }

    /// <summary>
    /// 不可回收的共享契约加载上下文。契约程序集只在这里载入一次；它们引用的宿主/BCL
    /// 程序集一律回落到默认上下文，保证与插件 API 的类型标识一致。
    /// </summary>
    internal sealed class SharedLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, byte[]> _assemblies = new(StringComparer.OrdinalIgnoreCase);

        public SharedLoadContext()
            : base("ValleyRain.Shared", isCollectible: false)
        {
        }

        public void SetAssemblies(Dictionary<string, byte[]> assemblies)
        {
            foreach (var pair in assemblies)
                _assemblies.TryAdd(pair.Key, pair.Value);
        }

        public Assembly LoadFromBytes(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            return LoadFromStream(stream);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            foreach (Assembly loaded in Default.Assemblies)
            {
                if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            }

            if (assemblyName.Name != null && _assemblies.TryGetValue(assemblyName.Name, out byte[]? bytes))
                return LoadFromBytes(bytes);

            return null;
        }
    }
}
