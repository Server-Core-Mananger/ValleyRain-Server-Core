#pragma warning disable SYSLIB0050

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// Optional SHA-256 allowlist for .vsp packages. The hash list comes from
    /// <c>Plugins.TrustedSha256</c> and, when present, <c>plugins/trusted-sha256.json</c>
    /// (a JSON string array). Dashes and colons are ignored; comparison is case-insensitive.
    /// </summary>
    internal static class PluginTrust
    {
        public static bool IsTrusted(string packagePath, out string sha256, out string? error)
        {
            sha256 = "";
            error = null;

            try
            {
                using FileStream stream = File.OpenRead(packagePath);
                using var hasher = SHA256.Create();
                sha256 = Convert.ToHexString(hasher.ComputeHash(stream));
            }
            catch (Exception ex)
            {
                error = $"无法计算插件包哈希：{ex.Message}";
                return false;
            }

            ServerConfig.PluginSection config = ServerConfig.Current.Plugins;

            if (config.RequireSignedPackages && !VerifySignature(packagePath, config, out error))
                return false;

            if (!config.RequireTrustedPackage)
                return true;

            if (Contains(config.TrustedSha256, sha256))
                return true;

            string root = PluginHost.RootDirectory.Length > 0
                ? PluginHost.RootDirectory
                : config.ResolvePluginsRoot();
            string trustedFile = Path.Combine(root, "trusted-sha256.json");
            if (File.Exists(trustedFile))
            {
                try
                {
                    List<string>? hashes = JsonSerializer.Deserialize<List<string>>(
                        File.ReadAllText(trustedFile),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (Contains(hashes, sha256))
                        return true;
                }
                catch (Exception ex)
                {
                    Log.Warn("Plugins", $"Could not read {trustedFile}: {ex.Message}");
                }
            }

            error = $"插件包 '{Path.GetFileName(packagePath)}' 的 SHA-256 不在可信列表中（{sha256}）。" +
                    "请在 Plugins.TrustedSha256 或 plugins/trusted-sha256.json 中添加该哈希。";
            return false;
        }

        /// <summary>
        /// Verifies <c>&lt;包&gt;.vsp.sig</c> (base64 RSA/SHA-256 PKCS#1) against the configured
        /// public key. Missing key/signature or a mismatch is a hard failure.
        /// </summary>
        private static bool VerifySignature(string packagePath, ServerConfig.PluginSection config, out string? error)
        {
            error = null;
            string name = Path.GetFileName(packagePath);
            if (string.IsNullOrWhiteSpace(config.SigningPublicKey))
            {
                error = $"插件包 '{name}' 需要签名校验，但 Plugins.SigningPublicKey 未配置。";
                return false;
            }

            string keyPath = Path.IsPathRooted(config.SigningPublicKey)
                ? config.SigningPublicKey
                : Path.Combine(AppContext.BaseDirectory, config.SigningPublicKey);
            string signaturePath = packagePath + ".sig";

            if (!File.Exists(keyPath))
            {
                error = $"签名公钥不存在：{keyPath}";
                return false;
            }
            if (!File.Exists(signaturePath))
            {
                error = $"插件包 '{name}' 缺少签名文件 {Path.GetFileName(signaturePath)}。";
                return false;
            }

            try
            {
                byte[] signature = Convert.FromBase64String(File.ReadAllText(signaturePath).Trim());
                byte[] payload = File.ReadAllBytes(packagePath);
                using var rsa = RSA.Create();
                rsa.FromXmlString(File.ReadAllText(keyPath));
                bool valid = rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                if (!valid)
                    error = $"插件包 '{name}' 的签名校验失败（包内容与签名不匹配）。";
                return valid;
            }
            catch (Exception ex)
            {
                error = $"插件包 '{name}' 的签名校验出错：{ex.Message}";
                return false;
            }
        }

        private static bool Contains(IEnumerable<string>? hashes, string sha256)        {
            if (hashes == null)
                return false;

            string wanted = Normalize(sha256);
            return hashes
                .Where(hash => !string.IsNullOrWhiteSpace(hash))
                .Select(Normalize)
                .Any(hash => string.Equals(hash, wanted, StringComparison.OrdinalIgnoreCase));
        }

        private static string Normalize(string value) =>
            new(value.Where(char.IsLetterOrDigit).ToArray());
    }
}
