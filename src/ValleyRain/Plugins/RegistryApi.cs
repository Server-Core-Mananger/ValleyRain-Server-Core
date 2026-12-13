#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Linq;

namespace ValleyRain
{
    /// <summary>Read-only information about a loaded plugin, exposed to other plugins.</summary>
    public interface IModInfo
    {
        string Name { get; }
        string Version { get; }
        string Author { get; }
        string Description { get; }
        string Directory { get; }
        string SourcePath { get; }
        bool IsBundle { get; }
        PluginManifest Manifest { get; }
        IReadOnlyList<string> Permissions { get; }
        IReadOnlyList<string> Commands { get; }
    }

    /// <summary>Optional interface: expose a typed API object to other plugins.</summary>
    public interface IPluginApiProvider
    {
        object? GetApi();
    }

    /// <summary>SMAPI-style mod registry: enumerate loaded plugins and resolve their APIs.</summary>
    public interface IModRegistry
    {
        IReadOnlyList<IModInfo> All { get; }
        IModInfo? Get(string name);
        bool IsLoaded(string name);
        T? GetApi<T>(string name) where T : class;
    }

    internal sealed class PluginModInfo : IModInfo
    {
        public PluginModInfo(LoadedPlugin plugin)
        {
            Name = plugin.Name;
            Version = plugin.Version;
            Author = plugin.Author;
            Description = plugin.Manifest.Description;
            Directory = plugin.FolderPath;
            SourcePath = plugin.SourcePath;
            IsBundle = plugin.IsBundle;
            Manifest = plugin.Manifest;
            Permissions = plugin.Access?.Granted.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray()
                          ?? Array.Empty<string>();
            Commands = plugin.Commands.Select(command => command.Name).ToArray();
        }

        public string Name { get; }
        public string Version { get; }
        public string Author { get; }
        public string Description { get; }
        public string Directory { get; }
        public string SourcePath { get; }
        public bool IsBundle { get; }
        public PluginManifest Manifest { get; }
        public IReadOnlyList<string> Permissions { get; }
        public IReadOnlyList<string> Commands { get; }
    }

    internal sealed class PluginModRegistry : IModRegistry
    {
        public IReadOnlyList<IModInfo> All =>
            PluginHost.Loaded.Select(plugin => (IModInfo)new PluginModInfo(plugin)).ToArray();

        public IModInfo? Get(string name) =>
            PluginHost.Loaded
                .Where(plugin => string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase))
                .Select(plugin => (IModInfo)new PluginModInfo(plugin))
                .FirstOrDefault();

        public bool IsLoaded(string name) =>
            PluginHost.Loaded.Any(plugin => string.Equals(plugin.Name, name, StringComparison.OrdinalIgnoreCase));

        public T? GetApi<T>(string name) where T : class
        {
            LoadedPlugin? plugin = PluginHost.FindLoaded(name);
            return plugin?.Instance is IPluginApiProvider provider ? provider.GetApi() as T : null;
        }
    }
}
