#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Framework;
using StardewModdingAPI.Framework.Content;
using StardewModdingAPI.Framework.ContentManagers;
using StardewModdingAPI.Framework.Events;
using StardewModdingAPI.Framework.Reflection;
using StardewModdingAPI.Toolkit.Serialization;
using StardewModdingAPI.Toolkit.Utilities.PathLookups;
using StardewValley;
using SmapiLogLevel = StardewModdingAPI.LogLevel;

namespace ValleyRain.Smapi
{
    /// <summary>
    /// Installs SMAPI's content pipeline on the server so <c>AssetRequested</c>/<c>AssetReady</c>
    /// work and mods like ContentPatcher can edit game data. Textures are served by the headless
    /// content manager, so no graphics device is required.
    /// </summary>
    internal static class SmapiContentPipeline
    {
        private static ContentCoordinator? _coordinator;
        private static EventManager? _events;
        private static ModRegistry? _registry;

        /// <summary>Per-directory content managers, so temporary packs reuse one manager instead of leaking one each.</summary>
        private static readonly Dictionary<string, ModContentManager> ModContentManagers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether the SMAPI content pipeline replaced the game's content manager.</summary>
        internal static bool IsActive => _coordinator != null;

        /// <summary>Build the pipeline and take over <see cref="Game1.content"/>.</summary>
        /// <returns>Whether the pipeline was installed.</returns>
        internal static bool Initialize(IMonitor monitor, ModRegistry registry, EventManager events, Multiplayer multiplayer, JsonHelper json)
        {
            if (_coordinator != null)
                return true;

            try
            {
                IServiceProvider services = HeadlessRuntime.ContentServiceProvider ?? new Microsoft.Xna.Framework.GameServiceContainer();
                string root = string.IsNullOrWhiteSpace(HeadlessRuntime.ContentRootDirectory)
                    ? "Content"
                    : HeadlessRuntime.ContentRootDirectory;

                var coordinator = new ContentCoordinator(
                    serviceProvider: services,
                    rootDirectory: root,
                    currentCulture: CultureInfo.CurrentUICulture,
                    monitor: monitor,
                    multiplayer: multiplayer,
                    reflection: new Reflector(),
                    jsonHelper: json,
                    onLoadingFirstAsset: () => { },
                    onAssetLoaded: (_, name) => RaiseAssetReady(name),
                    getFileLookup: path => MinimalFileLookup.GetCachedFor(path),
                    onAssetsInvalidated: names => RaiseAssetsInvalidated(names),
                    requestAssetOperations: asset => RequestAssetOperations(asset));

                _coordinator = coordinator;
                _events = events;
                _registry = registry;

                // Headless texture stand-in: dimension-correct Texture2D without a GPU.
                BaseContentManager.HeadlessTextureLoader = name => HeadlessContentManager.Instance?.GetOrCreateHeadlessTexture(name.Name);

                GameContentManager main = coordinator.MainContentManager;
                Game1.content = main;
                try
                {
                    var temporary = main.CreateTemporary();
                    typeof(Game1)
                        .GetField("_temporaryContent", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                        ?.SetValue(null, temporary);
                }
                catch (Exception ex)
                {
                    monitor.Log($"无法替换游戏临时内容管理器：{ex.Message}", SmapiLogLevel.Warn);
                }

                monitor.Log($"内容管线已接管 Game1.content（根目录 {root}，语言 {main.GetLocale()}）。", SmapiLogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                _coordinator = null;
                _events = null;
                _registry = null;
                monitor.Log($"内容管线初始化失败，继续使用无头内容管理器：{ex.Message}", SmapiLogLevel.Error);
                return false;
            }
        }

        /// <summary>Release the pipeline references on shutdown (the process is exiting; game content stays as-is).</summary>
        internal static void Reset()
        {
            ModContentManagers.Clear();
            _coordinator = null;
            _events = null;
            _registry = null;
        }

        /// <summary>
        /// Create the per-mod content manager SMAPI normally builds while loading helpers. It enables
        /// <c>helper.ModContent.GetInternalAssetName</c> and the full file-type set (.json/.png/.tmod/.tbin).
        /// </summary>
        internal static bool TryCreateModContent(IModMetadata mod, out ModContentManager? manager)
        {
            manager = null;
            if (_coordinator == null || mod.Manifest == null)
                return false;

            string directoryKey;
            try
            {
                directoryKey = System.IO.Path.GetFullPath(mod.DirectoryPath);
            }
            catch
            {
                directoryKey = mod.DirectoryPath;
            }

            if (ModContentManagers.TryGetValue(directoryKey, out ModContentManager? cached))
            {
                manager = cached;
                return true;
            }

            try
            {
                string prefix = _coordinator.GetManagedAssetPrefix(mod.Manifest.UniqueID);
                IContentManager gameContent = _coordinator.CreateGameContentManager(prefix + ".content");
                manager = _coordinator.CreateModContentManager(prefix, mod.DisplayName, mod.DirectoryPath, gameContent);
                ModContentManagers[directoryKey] = manager;
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug("SMAPI", $"为 mod '{mod.DisplayName}' 创建托管内容管理器失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>Invalidate cached assets so the next load raises <c>AssetRequested</c> again.</summary>
        internal static bool InvalidateCache(Func<IAssetInfo, bool> predicate)
        {
            return _coordinator != null && _coordinator.InvalidateCache(predicate).Count > 0;
        }

        /// <summary>Invalidate one asset by name.</summary>
        internal static bool InvalidateCache(IAssetName assetName)
        {
            return InvalidateCache(asset => asset.Name.IsEquivalentTo(assetName));
        }

        /// <summary>Invalidate every cached asset of the given type.</summary>
        internal static bool InvalidateCache(Type assetType)
        {
            return InvalidateCache(asset => assetType.IsAssignableFrom(asset.DataType));
        }

        private static AssetOperationGroup? RequestAssetOperations(IAssetInfo asset)
        {
            if (_events == null)
                return null;

            ManagedEvent<AssetRequestedEventArgs> requested = _events.AssetRequested;
            if (!requested.HasListeners)
                return null;

            var args = new AssetRequestedEventArgs(asset, GetOnBehalfOf);
            requested.Raise((mod, invoke) =>
            {
                args.SetMod(mod);
                invoke(args);
            });

            return args.LoadOperations.Count != 0 || args.EditOperations.Count != 0
                ? new AssetOperationGroup(args.LoadOperations, args.EditOperations)
                : null;
        }

        /// <summary>Resolve a content pack for <c>onBehalfOf</c> edits, so content packs can act for their owner.</summary>
        private static IModMetadata? GetOnBehalfOf(IModMetadata mod, string? id, string verb)
        {
            if (string.IsNullOrWhiteSpace(id) || _registry == null)
                return null;

            IModMetadata? pack = _registry.Get(id);
            if (pack == null || !pack.IsContentPack)
                return null;

            string? owner = pack.Manifest.ContentPackFor?.UniqueID;
            return string.Equals(owner, mod.Manifest.UniqueID, StringComparison.OrdinalIgnoreCase)
                ? pack
                : null;
        }

        private static void RaiseAssetReady(IAssetName name)
        {
            ManagedEvent<AssetReadyEventArgs>? ready = _events?.AssetReady;
            if (ready == null || !ready.HasListeners)
                return;

            try
            {
                ready.Raise(new AssetReadyEventArgs(name, name.GetBaseAssetName()));
            }
            catch (Exception ex)
            {
                Log.Debug("SMAPI", $"派发 AssetReady 失败（{name}）：{ex.Message}");
            }
        }

        private static void RaiseAssetsInvalidated(ICollection<IAssetName> names)
        {
            ManagedEvent<AssetsInvalidatedEventArgs>? invalidated = _events?.AssetsInvalidated;
            if (invalidated == null || !invalidated.HasListeners)
                return;

            try
            {
                invalidated.Raise(new AssetsInvalidatedEventArgs(names));
            }
            catch (Exception ex)
            {
                Log.Debug("SMAPI", $"派发 AssetsInvalidated 失败：{ex.Message}");
            }
        }
    }
}

