#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Framework;
using StardewModdingAPI.Framework.Content;
using StardewModdingAPI.Framework.ContentManagers;
using StardewModdingAPI.Framework.Reflection;
using StardewModdingAPI.Toolkit.Serialization;
using StardewValley;
using xTile;
using xTile.Format;
using SmapiLogLevel = StardewModdingAPI.LogLevel;

namespace ValleyRain.Smapi
{
    /// <summary>
    /// Shared plumbing for the headless content helpers: mod identity, locale parsing and
    /// the explicit rejection of anything that needs a graphics device.
    /// </summary>
    internal abstract class SmapiContentHelperBase : IModLinked
    {
        private static readonly Reflector SharedReflector = new();
        private static readonly Dictionary<string, LocalizedContentManager.LanguageCode?> LocaleCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly FieldInfo TextureWidthField =
            typeof(Texture2D).GetField("width", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Texture2D).FullName, "width");
        private static readonly FieldInfo TextureHeightField =
            typeof(Texture2D).GetField("height", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Texture2D).FullName, "height");

        protected SmapiContentHelperBase(IModMetadata mod, IMonitor monitor, JsonHelper json)
        {
            ModID = mod.Manifest.UniqueID?.Trim() ?? "";
            Monitor = monitor;
            Json = json;
        }

        /// <inheritdoc />
        public string ModID { get; }

        protected IMonitor Monitor { get; }

        protected JsonHelper Json { get; }

        /// <summary>The game's current locale code (like <c>en</c> or <c>zh</c>).</summary>
        protected static string CurrentLocaleCode => LocalizedContentManager.CurrentLanguageCode.ToString();

        /// <summary>Parse a locale suffix like <c>zh</c> into the game's language enum, if it is a known code.</summary>
        protected static LocalizedContentManager.LanguageCode? ParseLocaleCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return null;

            lock (LocaleCache)
            {
                if (LocaleCache.TryGetValue(code, out LocalizedContentManager.LanguageCode? cached))
                    return cached;

                LocalizedContentManager.LanguageCode? parsed = null;
                if (Enum.TryParse(code.Trim(), ignoreCase: true, out LocalizedContentManager.LanguageCode value)
                    && Enum.IsDefined(typeof(LocalizedContentManager.LanguageCode), value))
                {
                    parsed = value;
                }

                LocaleCache[code] = parsed;
                return parsed;
            }
        }

        /// <summary>Parse an asset name the same way SMAPI does, without a content coordinator.</summary>
        protected static IAssetName ParseAssetNameCore(string rawName)
        {
            return AssetName.Parse(rawName, ParseLocaleCode);
        }

        /// <summary>Reject asset types that can't exist without a graphics device.</summary>
        /// <param name="assetName">The asset being loaded, for the error message.</param>
        /// <param name="allowTexture">Whether <see cref="Texture2D"/> gets a headless stand-in instead of an error.</param>
        protected static void EnsureHeadlessLoadable<T>(string assetName, bool allowTexture = true)
            where T : notnull
        {
            Type type = typeof(T);
            if (type == typeof(Texture2D))
            {
                if (allowTexture)
                    return;

                throw new NotSupportedException(
                    $"服务端不加载贴图资源（'{assetName}'）：该 mod 文件的贴图只能由客户端内容管线加载。");
            }

            if (type == typeof(SpriteFont))
                return;

            if (type == typeof(IRawTextureData) || type == typeof(Effect))
            {
                throw new NotSupportedException(
                    $"服务端不加载原始像素/着色器资源（'{assetName}' 的类型是 {type.Name}）。");
            }
        }

        /// <summary>Whether the type can be loaded without a graphics device (textures/fonts get stand-ins).</summary>
        protected static bool IsHeadlessLoadable<T>()
        {
            Type type = typeof(T);
            return type != typeof(IRawTextureData) && type != typeof(Effect);
        }

        /// <summary>
        /// Create a <see cref="Texture2D"/> with only dimensions set. Mods can read <c>Width</c>/<c>Height</c>
        /// (which server logic needs for sprite grids) without a GPU; drawing and pixel reads are meaningless here.
        /// </summary>
        protected static Texture2D CreateHeadlessTexture(string name, int width, int height)
        {
            var texture = (Texture2D)FormatterServices.GetUninitializedObject(typeof(Texture2D));
            TextureWidthField.SetValue(texture, Math.Max(1, width));
            TextureHeightField.SetValue(texture, Math.Max(1, height));
            texture.Name = name;
            return texture;
        }

        /// <summary>Read the pixel size from a PNG header (IHDR), without decoding pixels.</summary>
        protected static Point ReadPngSize(string path)
        {
            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) < 24)
                return new Point(16, 16);

            bool isPng = header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;
            if (!isPng)
                return new Point(16, 16);

            int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            return new Point(width <= 0 ? 16 : width, height <= 0 ? 16 : height);
        }

        /// <summary>
        /// Create a <see cref="SpriteFont"/> stand-in with empty glyph maps and the real line spacing.
        /// Layout code runs without a GPU (<c>MeasureString</c> returns zero); drawing never happens.
        /// </summary>
        protected static SpriteFont CreateHeadlessFont(string name, float lineSpacing)
        {
            return HeadlessContentManager.CreateHeadlessSpriteFont(name, lineSpacing);
        }

        /// <summary>Read the BMFont line height from a <c>.fnt</c> file's <c>common</c> line.</summary>
        protected static float ReadFntLineSpacing(string path)
        {
            try
            {
                foreach (string line in File.ReadLines(path))
                {
                    if (!line.StartsWith("common", StringComparison.OrdinalIgnoreCase))
                        continue;

                    Match match = Regex.Match(line, @"lineHeight=(\d+(?:\.\d+)?)");
                    if (match.Success &&
                        float.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float height) &&
                        height > 0)
                    {
                        return height;
                    }
                }
            }
            catch
            {
                // fall back to the default spacing
            }

            return 16f;
        }

        /// <summary>Build the patch helper for arbitrary data (no content coordinator involved).</summary>
        protected IAssetData CreatePatchHelper<T>(T data, string? assetName)
            where T : notnull
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data), "Can't get a patch helper for a null value.");

            IAssetName name = ParseAssetNameCore(string.IsNullOrWhiteSpace(assetName) ? $"temp/{Guid.NewGuid():N}" : assetName);
            return new AssetDataForObject(
                locale: CurrentLocaleCode,
                assetName: name,
                data: data,
                getNormalizedPath: key => ParseAssetNameCore(key).Name,
                reflection: SharedReflector);
        }
    }

    /// <summary>
    /// <see cref="IGameContentHelper"/> backed by the server's own <c>Game1.content</c>.
    /// Cache invalidation and asset editing (P2) are not wired to the content pipeline yet.
    /// </summary>
    internal sealed class SmapiGameContentHelper : SmapiContentHelperBase, IGameContentHelper
    {
        public SmapiGameContentHelper(IModMetadata mod, IMonitor monitor, JsonHelper json)
            : base(mod, monitor, json)
        {
        }

        /// <inheritdoc />
        public string CurrentLocale => CurrentLocaleCode;

        /// <inheritdoc />
        public LocalizedContentManager.LanguageCode CurrentLocaleConstant => LocalizedContentManager.CurrentLanguageCode;

        /// <inheritdoc />
        public IAssetName ParseAssetName(string rawName) => ParseAssetNameCore(rawName);

        /// <inheritdoc />
        public bool DoesAssetExist<T>(IAssetName assetName)
            where T : notnull
        {
            if (!IsHeadlessLoadable<T>())
                return false;

            return Game1.content.DoesAssetExist<T>(assetName.Name);
        }

        /// <inheritdoc />
        public T Load<T>(string assetName)
            where T : notnull
        {
            return Load<T>(ParseAssetName(assetName));
        }

        /// <inheritdoc />
        public T Load<T>(IAssetName assetName)
            where T : notnull
        {
            // Fonts need a graphics device to build glyph atlases, so hand out a stand-in instead.
            if (typeof(T) == typeof(SpriteFont))
            {
                bool exists;
                try
                {
                    exists = Game1.content.DoesAssetExist<SpriteFont>(assetName.Name);
                }
                catch
                {
                    exists = true;
                }

                if (!exists)
                    throw new ContentLoadException($"游戏资源 '{assetName.Name}' 不存在或不是字体。");

                return (T)(object)CreateHeadlessFont(assetName.Name, 16f);
            }

            EnsureHeadlessLoadable<T>(assetName.Name);

            try
            {
                return Game1.content.Load<T>(assetName.Name);
            }
            catch (ContentLoadException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ContentLoadException($"加载游戏资源 '{assetName.Name}' 失败：{ex.Message}", ex);
            }
        }

        /// <inheritdoc />
        public bool InvalidateCache(string assetName) => InvalidateCache(ParseAssetName(assetName));

        /// <inheritdoc />
        public bool InvalidateCache(IAssetName assetName)
        {
            if (SmapiContentPipeline.IsActive)
                return SmapiContentPipeline.InvalidateCache(assetName);

            Monitor.LogOnce($"服务端暂不支持资源缓存失效（'{assetName.Name}'），该请求被忽略。", SmapiLogLevel.Trace);
            return false;
        }

        /// <inheritdoc />
        public bool InvalidateCache<T>()
            where T : notnull
        {
            if (SmapiContentPipeline.IsActive)
                return SmapiContentPipeline.InvalidateCache(typeof(T));

            Monitor.LogOnce($"服务端暂不支持按类型失效资源缓存（{typeof(T).Name}），该请求被忽略。", SmapiLogLevel.Trace);
            return false;
        }

        /// <inheritdoc />
        public bool InvalidateCache(Func<IAssetInfo, bool> predicate)
        {
            if (SmapiContentPipeline.IsActive)
                return SmapiContentPipeline.InvalidateCache(predicate);

            Monitor.LogOnce("服务端暂不支持按条件失效资源缓存，该请求被忽略。", SmapiLogLevel.Trace);
            return false;
        }

        /// <inheritdoc />
        public IAssetData GetPatchHelper<T>(T data, string? assetName = null)
            where T : notnull
        {
            return CreatePatchHelper(data, assetName);
        }
    }

    /// <summary>
    /// <see cref="IModContentHelper"/> that reads data files (JSON) from the mod's own folder and
    /// returns dimension-only texture stand-ins for images. Internal asset names still require
    /// the client content pipeline and are rejected.
    /// </summary>
    internal sealed class SmapiModContentHelper : SmapiContentHelperBase, IModContentHelper
    {
        private readonly string _modDirectory;
        private ModContentManager? _pipeline;

        public SmapiModContentHelper(IModMetadata mod, IMonitor monitor, JsonHelper json)
            : base(mod, monitor, json)
        {
            _modDirectory = Path.GetFullPath(mod.DirectoryPath);
        }

        /// <summary>Attach the SMAPI pipeline manager once it exists (mods load before the pipeline is installed).</summary>
        internal void AttachPipeline(ModContentManager manager)
        {
            _pipeline = manager;
        }

        /// <inheritdoc />
        public bool DoesAssetExist<T>(string relativePath)
            where T : notnull
        {
            ValidatePath(relativePath);

            if (_pipeline != null)
            {
                try
                {
                    return _pipeline.DoesAssetExist<T>(ParseAssetNameCore(relativePath));
                }
                catch
                {
                    // fall through to the headless checks below
                }
            }

            return IsHeadlessLoadable<T>() && File.Exists(ResolvePath(relativePath));
        }

        /// <inheritdoc />
        public T Load<T>(string relativePath)
            where T : notnull
        {
            ValidatePath(relativePath);

            // Raw pixel data is decoded by the pipeline (SkiaSharp) without a graphics device.
            if (typeof(T) == typeof(IRawTextureData) && _pipeline != null)
            {
                try
                {
                    return _pipeline.LoadExact<T>(ParseAssetNameCore(relativePath), useCache: false);
                }
                catch (Exception ex) when (ex is not ContentLoadException)
                {
                    throw new ContentLoadException($"读取 mod 原始像素 '{relativePath}' 失败（需要 SkiaSharp 运行库）：{ex.Message}", ex);
                }
            }

            EnsureHeadlessLoadable<T>(relativePath);

            // Font stand-in: real line spacing from the .fnt header, no glyph atlas.
            if (typeof(T) == typeof(SpriteFont))
            {
                string fontPath = ResolvePath(relativePath);
                if (!File.Exists(fontPath))
                    throw new ContentLoadException($"mod 目录中不存在文件 '{relativePath}'。");

                float spacing = string.Equals(Path.GetExtension(fontPath), ".fnt", StringComparison.OrdinalIgnoreCase)
                    ? ReadFntLineSpacing(fontPath)
                    : 16f;
                return (T)(object)CreateHeadlessFont(relativePath, spacing);
            }

            // Textures keep the dimension-only stand-in: the pipeline would need a graphics device.
            if (typeof(T) == typeof(Texture2D))
            {
                string texturePath = ResolvePath(relativePath);
                if (!File.Exists(texturePath))
                    throw new ContentLoadException($"mod 目录中不存在文件 '{relativePath}'。");

                Point textureSize = ReadPngSize(texturePath);
                return (T)(object)CreateHeadlessTexture(relativePath, textureSize.X, textureSize.Y);
            }

            // Prefer the real pipeline manager: it handles .json/.png/.tmod/.tbin/.xnb/.fnt.
            if (_pipeline != null)
            {
                try
                {
                    return _pipeline.LoadExact<T>(ParseAssetNameCore(relativePath), useCache: false);
                }
                catch (Exception)
                {
                    // fall back to the simplified headless readers below
                }
            }

            return LoadFallback<T>(relativePath);
        }

        /// <inheritdoc />
        public IAssetName GetInternalAssetName(string relativePath)
        {
            ValidatePath(relativePath);

            if (_pipeline == null)
            {
                throw new NotSupportedException(
                    "服务端内容管线未启用（Smapi.ContentPipeline=false），无法把 mod 文件映射成游戏内部资源名；" +
                    "开启内容管线后即可使用 GetInternalAssetName。");
            }

            return _pipeline.GetInternalAssetKey(relativePath);
        }

        /// <inheritdoc />
        public IAssetData GetPatchHelper<T>(T data, string? relativePath = null)
            where T : notnull
        {
            return CreatePatchHelper(data, relativePath);
        }

        /// <summary>Simple headless readers used when the pipeline is unavailable or rejected the file.</summary>
        private T LoadFallback<T>(string relativePath)
            where T : notnull
        {
            string path = ResolvePath(relativePath);
            if (!File.Exists(path))
                throw new ContentLoadException($"mod 目录中不存在文件 '{relativePath}'。");

            // Plain text files (mods ship .json/.txt/.csv and read them as strings).
            if (typeof(T) == typeof(string))
                return (T)(object)File.ReadAllText(path);

            string extension = Path.GetExtension(path);

            // xTile maps: .tmod parses without a graphics device.
            if (typeof(T) == typeof(Map))
            {
                if (string.Equals(extension, ".tmod", StringComparison.OrdinalIgnoreCase))
                    return (T)(object)FormatManager.Instance.LoadMap(path);

                throw new ContentLoadException(
                    $"服务端只能解析 .tmod 地图，'{relativePath}' 需要客户端内容管线（.xnb 地图仅客户端可用）。");
            }

            if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (Json.ReadJsonFileIfExists<T>(path, out T? value) && value != null)
                        return value;
                }
                catch (Exception ex)
                {
                    throw new ContentLoadException($"解析 mod 文件 '{relativePath}' 失败：{ex.Message}", ex);
                }

                throw new ContentLoadException($"mod 文件 '{relativePath}' 为空或无法反序列化为 {typeof(T).Name}。");
            }

            throw new ContentLoadException(
                $"服务端无法读取 '{relativePath}'（类型 {typeof(T).Name}），该文件类型需要客户端内容管线。");
        }

        private static void ValidatePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("The relative path can't be null or empty.", nameof(relativePath));
        }

        private string ResolvePath(string relativePath)
        {
            string fullPath = Path.GetFullPath(Path.Combine(_modDirectory, relativePath));
            string prefix = _modDirectory.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? _modDirectory
                : _modDirectory + Path.DirectorySeparatorChar;

            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"路径 '{relativePath}' 超出了 mod 目录范围。", nameof(relativePath));

            return fullPath;
        }
    }
}
