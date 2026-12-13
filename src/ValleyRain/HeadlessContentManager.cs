#pragma warning disable SYSLIB0050

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace ValleyRain
{
    public class HeadlessContentManager : LocalizedContentManager
    {
        private static readonly FieldInfo TextureWidthField =
            typeof(Texture2D).GetField("width", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Texture2D).FullName, "width");

        private static readonly FieldInfo TextureHeightField =
            typeof(Texture2D).GetField("height", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(typeof(Texture2D).FullName, "height");

        private static readonly Type? LzxDecoderStreamType =
            typeof(ContentManager).Assembly.GetType("MonoGame.Framework.Utilities.LzxDecoderStream");

        private static readonly Type? Lz4DecoderStreamType =
            typeof(ContentManager).Assembly.GetType("MonoGame.Framework.Utilities.Lz4DecoderStream");

        private static readonly ConcurrentDictionary<string, Point> DimensionCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, Texture2D> TextureCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, (int Width, int Height, Color[] Pixels)> PixelCache =
            new(StringComparer.OrdinalIgnoreCase);

        private static bool _loggedResolvedPath;

        public static string ResolvedContentRoot { get; private set; } = "";

        /// <summary>The content manager created for the server (kept for headless texture stand-ins).</summary>
        internal static HeadlessContentManager? Instance { get; private set; }

        public HeadlessContentManager(IServiceProvider serviceProvider, string rootDirectory)
            : base(serviceProvider, rootDirectory)
        {
            Instance = this;
            // Content is not part of the repository. Resolve it from the configured path
            // first, then from the published directory and the common Steam locations.
            // ConfigLoader has already merged the VALLEY_CONTENT_PATH environment
            // variable over config.json, so the configured value is authoritative here.
            string? configuredPath = ServerConfig.Current.Paths.ContentPath;
            if (!string.IsNullOrWhiteSpace(configuredPath))
            {
                // Relative values are resolved beside the executable, not against the shell's
                // working directory, so `"ContentPath": "Content"` behaves as expected.
                string candidate = Path.IsPathRooted(configuredPath)
                    ? configuredPath
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configuredPath);

                if (IsContentRoot(candidate))
                {
                    configuredPath = candidate;
                }
                else
                {
                    Log.Warn("Content", $"配置的 ContentPath '{configuredPath}' 不可用（缺少 Data\\Objects.xnb），已忽略并回退自动探测。");
                    configuredPath = null;
                }
            }

            foreach (string? path in BuildCandidatePaths(configuredPath))
            {
                if (IsContentRoot(path))
                {
                    _CachedContentRoot = Path.GetFullPath(path!);
                    ResolvedContentRoot = _CachedContentRoot;
                    break;
                }
            }

            if (string.IsNullOrEmpty(_CachedContentRoot))
            {
                // Keep the conventional path so the eventual load error names the expected
                // location, but report the actionable configuration knob to the operator.
                _CachedContentRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content"));
                ResolvedContentRoot = _CachedContentRoot;
            }

            if (!_loggedResolvedPath)
            {
                _loggedResolvedPath = true;
                if (string.IsNullOrEmpty(_CachedContentRoot) || !IsContentRoot(_CachedContentRoot))
                    Log.Error("Content", "Content not found. Set Paths.ContentPath in config.json (or VALLEY_CONTENT_PATH), or install Content beside the server.");
                Log.Info("Content", $"Content path resolved to: {_CachedContentRoot}");
            }
        }

        /// <summary>A usable Content root is one that actually contains the game data catalogs.</summary>
        private static bool IsContentRoot(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                return File.Exists(Path.Combine(path!, "Data", "Objects.xnb"));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Every place the game's Content folder is commonly found: beside/above the server,
        /// the configured path, and the Steam install (registry, libraryfolders.vdf and the
        /// usual library folders on each fixed drive). Libraries on other drives are common,
        /// so checking only Program Files would miss most installs.
        /// </summary>
        private static IEnumerable<string> BuildCandidatePaths(string? configuredPath)
        {
            var candidates = new List<string>();
            void Add(string? path)
            {
                if (!string.IsNullOrWhiteSpace(path))
                    candidates.Add(path!);
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string? parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
            string? grandParent = parent == null ? null : Directory.GetParent(parent)?.FullName;

            Add(configuredPath);
            Add(Path.Combine(baseDir, "Content"));
            Add(Path.Combine(Environment.CurrentDirectory, "Content"));
            Add(parent == null ? null : Path.Combine(parent, "Content"));
            Add(parent == null ? null : Path.Combine(parent, "Stardew Valley", "Content"));
            Add(grandParent == null ? null : Path.Combine(grandParent, "Stardew Valley", "Content"));
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Stardew Valley", "Content"));
            Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "StardewValley", "Content"));

            foreach (string steamRoot in SteamRoots())
            {
                Add(Path.Combine(steamRoot, "steamapps", "common", "Stardew Valley", "Content"));
                foreach (string library in SteamLibraries(steamRoot))
                    Add(Path.Combine(library, "steamapps", "common", "Stardew Valley", "Content"));
            }

            foreach (string drive in FixedDrives())
            {
                Add(Path.Combine(drive, "SteamLibrary", "steamapps", "common", "Stardew Valley", "Content"));
                Add(Path.Combine(drive, "Steam", "steamapps", "common", "Stardew Valley", "Content"));
                Add(Path.Combine(drive, "Games", "Stardew Valley", "Content"));
                Add(Path.Combine(drive, "Program Files (x86)", "Steam", "steamapps", "common", "Stardew Valley", "Content"));
                Add(Path.Combine(drive, "Program Files", "Steam", "steamapps", "common", "Stardew Valley", "Content"));

                // One level down covers custom installs such as D:\SVE\Stardew Valley.
                try
                {
                    foreach (string folder in Directory.EnumerateDirectories(drive))
                        Add(Path.Combine(folder, "Stardew Valley", "Content"));
                }
                catch
                {
                }
            }

            return candidates.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<string> SteamRoots()
        {
            var roots = new List<string>();

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    using Microsoft.Win32.RegistryKey? hkcu = Microsoft.Win32.Registry.CurrentUser
                        .OpenSubKey(@"Software\Valve\Steam");
                    string? steamPath = hkcu?.GetValue("SteamPath") as string;
                    if (!string.IsNullOrWhiteSpace(steamPath))
                        roots.Add(steamPath!);

                    using Microsoft.Win32.RegistryKey? hklm = Microsoft.Win32.Registry.LocalMachine
                        .OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                    string? installPath = hklm?.GetValue("InstallPath") as string;
                    if (!string.IsNullOrWhiteSpace(installPath))
                        roots.Add(installPath!);
                }
                catch
                {
                }
            }

            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            return roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Extra Steam library folders declared in <c>steamapps\libraryfolders.vdf</c>.</summary>
        private static IEnumerable<string> SteamLibraries(string steamRoot)
        {
            var libraries = new List<string>();
            string vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
                return libraries;

            try
            {
                foreach (System.Text.RegularExpressions.Match match in
                         System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string path = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(path))
                        libraries.Add(path);
                }
            }
            catch
            {
            }

            return libraries;
        }

        private static IEnumerable<string> FixedDrives()
        {
            DriveInfo[] drives;
            try
            {
                drives = DriveInfo.GetDrives();
            }
            catch
            {
                return Array.Empty<string>();
            }

            return drives
                .Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady)
                .Select(drive => drive.RootDirectory.FullName);
        }

        public override LocalizedContentManager CreateTemporary()
        {
            return new HeadlessContentManager(base.ServiceProvider, base.RootDirectory);
        }

        private string ResolveAssetPath(string assetName)
        {
            string suffix = assetName;
            if (suffix.StartsWith("Content/", StringComparison.OrdinalIgnoreCase) ||
                suffix.StartsWith("Content\\", StringComparison.OrdinalIgnoreCase))
            {
                suffix = suffix.Substring(8);
            }

            // Game asset names use Windows-style separators; normalise them before combining
            // so "Data\\Objects" resolves to "Data/Objects.xnb" on disk.
            suffix = suffix.Replace('\\', Path.DirectorySeparatorChar)
                           .Replace('/', Path.DirectorySeparatorChar)
                           .TrimStart(Path.DirectorySeparatorChar);

            string path = Path.GetFullPath(Path.Combine(_CachedContentRoot, suffix));
            string root = Path.GetFullPath(_CachedContentRoot)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new ContentLoadException($"Asset path escapes the Content directory: '{assetName}'.");
            }

            if (!File.Exists(path) && File.Exists(path + ".xnb"))
            {
                path += ".xnb";
            }

            return path;
        }

        protected override Stream OpenStream(string assetName)
        {
            return File.OpenRead(ResolveAssetPath(assetName));
        }

        internal Texture2D GetOrCreateHeadlessTexture(string? assetName)
        {
            string normalizedKey = string.IsNullOrWhiteSpace(assetName) ? "__null__" : NormalizeAssetKey(assetName);
            if (TextureCache.TryGetValue(normalizedKey, out Texture2D? cached))
                return cached;

            Point dims = string.IsNullOrWhiteSpace(assetName)
                ? new Point(1280, 1280)
                : DimensionCache.GetOrAdd(normalizedKey, _ => ReadXnbTextureDimensions(assetName));
            var texture = (Texture2D)FormatterServices.GetUninitializedObject(typeof(Texture2D));
            TextureWidthField.SetValue(texture, dims.X);
            TextureHeightField.SetValue(texture, dims.Y);
            texture.Name = assetName ?? "";
            return TextureCache.GetOrAdd(normalizedKey, texture);
        }

        /// <summary>
        /// Create a <see cref="SpriteFont"/> stand-in with empty glyph maps and a usable line spacing.
        /// Headless layout code only reads <c>LineSpacing</c> (drawing and measuring never happen).
        /// </summary>
        internal static SpriteFont CreateHeadlessSpriteFont(string name, float lineSpacing = 16f)
        {
            var font = (SpriteFont)FormatterServices.GetUninitializedObject(typeof(SpriteFont));
            FieldInfo[] fields = typeof(SpriteFont).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            int floatIndex = 0;

            foreach (FieldInfo field in fields)
            {
                try
                {
                    Type type = field.FieldType;
                    if (type == typeof(Texture2D))
                    {
                        var texture = (Texture2D)FormatterServices.GetUninitializedObject(typeof(Texture2D));
                        TextureWidthField.SetValue(texture, 1);
                        TextureHeightField.SetValue(texture, 1);
                        texture.Name = name;
                        field.SetValue(font, texture);
                    }
                    else if (type.IsGenericType &&
                             (type.GetGenericTypeDefinition() == typeof(Dictionary<,>) || type.GetGenericTypeDefinition() == typeof(List<>)))
                    {
                        field.SetValue(font, Activator.CreateInstance(type));
                    }
                    else if (type == typeof(int) && field.Name.Contains("line", StringComparison.OrdinalIgnoreCase))
                    {
                        // MonoGame stores line spacing as an int.
                        field.SetValue(font, (int)Math.Round(lineSpacing));
                    }
                    else if (type == typeof(float))
                    {
                        float value = field.Name.Contains("line", StringComparison.OrdinalIgnoreCase)
                            ? lineSpacing
                            : field.Name.Contains("spacing", StringComparison.OrdinalIgnoreCase)
                                ? 0f
                                : floatIndex == 0 ? lineSpacing : 0f;
                        field.SetValue(font, value);
                        floatIndex++;
                    }
                }
                catch
                {
                    // A stand-in only needs the common fields; ignore anything that can't be set.
                }
            }

            return font;
        }

        /// <summary>
        /// Reads the exact pixel <c>(Width, Height)</c> from a MonoGame XNB <c>Texture2D</c> header
        /// without touching a GPU <see cref="GraphicsDevice"/> or decoding megabytes of pixel data.
        /// Crucial because Stardew Valley computes <c>Furniture.sourceRect</c> and tilesheet grids
        /// on the server using <c>spriteIndex * 16 % texture.Width</c> and syncs those rectangles
        /// over <c>Netcode</c> to all clients!
        /// </summary>
        private Point ReadXnbTextureDimensions(string assetName)
        {
            try
            {
                string fullPath = ResolveAssetPath(assetName);
                if (!File.Exists(fullPath))
                    return new Point(1280, 1280);

                using var fs = File.OpenRead(fullPath);
                using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

                // XNB magic ('X', 'N', 'B'), target platform, format version (5), flags, fileSize
                if (fs.Length < 14 ||
                    br.ReadByte() != 'X' ||
                    br.ReadByte() != 'N' ||
                    br.ReadByte() != 'B')
                {
                    return new Point(1280, 1280);
                }

                _ = br.ReadByte(); // platform
                _ = br.ReadByte(); // version
                byte flags = br.ReadByte();
                int fileSize = br.ReadInt32();

                Stream payloadStream = fs;
                bool ownsPayloadStream = false;
                if ((flags & 0x80) != 0 && LzxDecoderStreamType != null)
                {
                    int decompressedSize = br.ReadInt32();
                    int compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        LzxDecoderStreamType,
                        new object[] { fs, decompressedSize, compressedSize })!;
                    ownsPayloadStream = true;
                }
                else if ((flags & 0x40) != 0 && Lz4DecoderStreamType != null)
                {
                    _ = br.ReadInt32(); // decompressedSize
                    long compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        Lz4DecoderStreamType,
                        new object[] { fs, compressedSize })!;
                    ownsPayloadStream = true;
                }

                try
                {
                    using var pr = new BinaryReader(payloadStream, Encoding.UTF8, leaveOpen: true);
                    int readerCount = pr.Read7BitEncodedInt();
                    var readerNames = new string[readerCount];
                    for (int i = 0; i < readerCount; i++)
                    {
                        readerNames[i] = pr.ReadString();
                        _ = pr.ReadInt32(); // reader version
                    }

                    _ = pr.Read7BitEncodedInt(); // sharedResourceCount
                    int primaryTypeIndex = pr.Read7BitEncodedInt();
                    if (primaryTypeIndex >= 1 &&
                        primaryTypeIndex <= readerCount &&
                        readerNames[primaryTypeIndex - 1].Contains("Texture2DReader", StringComparison.Ordinal))
                    {
                        _ = pr.ReadInt32(); // SurfaceFormat
                        int width = pr.ReadInt32();
                        int height = pr.ReadInt32();
                        if (width > 0 && height > 0)
                            return new Point(width, height);
                    }
                }
                finally
                {
                    if (ownsPayloadStream)
                        payloadStream.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Content", $"Failed to read XNB dimensions for '{assetName}': {ex.Message}");
            }

            return new Point(1280, 1280);
        }

        private static string NormalizeAssetKey(string assetName) =>
            assetName.Replace('\\', '/').TrimStart('/');

        /// <summary>
        /// Decodes and caches the level-0 <see cref="SurfaceFormat.Color"/> RGBA8888 pixels of a MonoGame XNB
        /// <see cref="Texture2D"/> purely on CPU (no <see cref="GraphicsDevice"/>). Used by headless
        /// <c>VolcanoDungeon</c> generation to read <c>VolcanoLayouts\Layouts.xnb</c> without crashing
        /// in <c>Texture2D.GetData</c>.
        /// </summary>
        public bool TryReadXnbTexturePixels(string assetName, out int width, out int height, out Color[] pixels)
        {
            width = 0;
            height = 0;
            pixels = Array.Empty<Color>();
            if (string.IsNullOrWhiteSpace(assetName))
                return false;

            string key = NormalizeAssetKey(assetName);
            if (PixelCache.TryGetValue(key, out var cached))
            {
                width = cached.Width;
                height = cached.Height;
                pixels = cached.Pixels;
                return true;
            }

            try
            {
                string fullPath = ResolveAssetPath(assetName);
                if (!File.Exists(fullPath))
                    return false;

                using var fs = File.OpenRead(fullPath);
                using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
                if (fs.Length < 14 ||
                    br.ReadByte() != 'X' ||
                    br.ReadByte() != 'N' ||
                    br.ReadByte() != 'B')
                {
                    return false;
                }

                _ = br.ReadByte(); // platform
                _ = br.ReadByte(); // version
                byte flags = br.ReadByte();
                int fileSize = br.ReadInt32();

                Stream payloadStream = fs;
                bool ownsPayloadStream = false;
                if ((flags & 0x80) != 0 && LzxDecoderStreamType != null)
                {
                    int decompressedSize = br.ReadInt32();
                    int compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        LzxDecoderStreamType,
                        new object[] { fs, decompressedSize, compressedSize })!;
                    ownsPayloadStream = true;
                }
                else if ((flags & 0x40) != 0 && Lz4DecoderStreamType != null)
                {
                    _ = br.ReadInt32(); // decompressedSize
                    long compressedSize = Math.Max(0, fileSize - 14);
                    payloadStream = (Stream)Activator.CreateInstance(
                        Lz4DecoderStreamType,
                        new object[] { fs, compressedSize })!;
                    ownsPayloadStream = true;
                }

                try
                {
                    using var pr = new BinaryReader(payloadStream, Encoding.UTF8, leaveOpen: true);
                    int readerCount = pr.Read7BitEncodedInt();
                    var readerNames = new string[readerCount];
                    for (int i = 0; i < readerCount; i++)
                    {
                        readerNames[i] = pr.ReadString();
                        _ = pr.ReadInt32();
                    }

                    _ = pr.Read7BitEncodedInt(); // sharedResourceCount
                    int primaryTypeIndex = pr.Read7BitEncodedInt();
                    if (primaryTypeIndex < 1 ||
                        primaryTypeIndex > readerCount ||
                        !readerNames[primaryTypeIndex - 1].Contains("Texture2DReader", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    int surfaceFormat = pr.ReadInt32();
                    int w = pr.ReadInt32();
                    int h = pr.ReadInt32();
                    int mipCount = pr.ReadInt32();
                    if (surfaceFormat != 0 || w <= 0 || h <= 0 || mipCount < 1)
                        return false;

                    int dataSize = pr.ReadInt32();
                    int expectedBytes = w * h * 4;
                    if (dataSize < expectedBytes)
                        return false;

                    byte[] raw = pr.ReadBytes(expectedBytes);
                    if (raw.Length < expectedBytes)
                        return false;

                    var decoded = new Color[w * h];
                    for (int i = 0, p = 0; i < decoded.Length; i++, p += 4)
                    {
                        decoded[i] = new Color(raw[p], raw[p + 1], raw[p + 2], raw[p + 3]);
                    }

                    PixelCache[key] = (w, h, decoded);
                    width = w;
                    height = h;
                    pixels = decoded;
                    return true;
                }
                finally
                {
                    if (ownsPayloadStream)
                        payloadStream.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Content", $"Failed to decode XNB pixels for '{assetName}': {ex.Message}");
                return false;
            }
        }

        public override T Load<T>(string assetName)
        {
            if (typeof(T) == typeof(Texture2D))
            {
                return (T)(object)GetOrCreateHeadlessTexture(assetName);
            }
            if (typeof(T) == typeof(SpriteFont))
            {
                return (T)(object)CreateHeadlessSpriteFont(assetName);
            }
            return base.Load<T>(assetName);
        }

        public override T Load<T>(string assetName, LanguageCode language)
        {
            if (typeof(T) == typeof(Texture2D))
            {
                return (T)(object)GetOrCreateHeadlessTexture(assetName);
            }
            if (typeof(T) == typeof(SpriteFont))
            {
                return (T)(object)CreateHeadlessSpriteFont(assetName);
            }
            return base.Load<T>(assetName, language);
        }

        public override T LoadImpl<T>(string baseAssetName, string localizedAssetName, LanguageCode languageCode)
        {
            if (typeof(T) == typeof(Texture2D))
            {
                string target = !string.IsNullOrWhiteSpace(localizedAssetName) && File.Exists(ResolveAssetPath(localizedAssetName))
                    ? localizedAssetName
                    : baseAssetName;
                return (T)(object)GetOrCreateHeadlessTexture(target);
            }
            if (typeof(T) == typeof(SpriteFont))
            {
                string fontName = string.IsNullOrWhiteSpace(localizedAssetName) ? baseAssetName : localizedAssetName;
                return (T)(object)CreateHeadlessSpriteFont(fontName);
            }
            return base.LoadImpl<T>(baseAssetName, localizedAssetName, languageCode);
        }

        public override bool DoesAssetExist<T>(string assetName)
        {
            if (string.IsNullOrWhiteSpace(assetName))
                return false;

            try
            {
                if (base.DoesAssetExist<T>(assetName))
                {
                    return true;
                }
            }
            catch (Exception)
            {
            }

            try
            {
                return File.Exists(ResolveAssetPath(assetName));
            }
            catch
            {
                return false;
            }
        }
    }
}
