#pragma warning disable SYSLIB0050

using System;

namespace ValleyRain
{
    /// <summary>Stable error categories for plugin-facing operations.</summary>
    public enum PluginErrorCode
    {
        None = 0,
        InvalidArgument,
        NotPermitted,
        NotFound,
        Conflict,
        IoError,
        NotSupported,
        RateLimited,
        Cancelled,
        Unknown
    }

    /// <summary>
    /// Lightweight operation result for APIs that prefer structured errors over strings.
    /// Existing APIs keep returning null on success and a message on failure.
    /// </summary>
    public readonly struct PluginResult
    {
        public bool Success { get; }
        public string? Error { get; }
        public PluginErrorCode Code { get; }

        private PluginResult(bool success, string? error, PluginErrorCode code)
        {
            Success = success;
            Error = error;
            Code = code;
        }

        public static PluginResult Ok() => new(true, null, PluginErrorCode.None);
        public static PluginResult Fail(string error, PluginErrorCode code = PluginErrorCode.Unknown) =>
            new(false, string.IsNullOrWhiteSpace(error) ? code.ToString() : error, code);

        public override string ToString() => Success ? "OK" : $"{Code}: {Error}";
    }

    /// <summary>Structured result with a value on success.</summary>
    public readonly struct PluginResult<T>
    {
        public bool Success { get; }
        public T? Value { get; }
        public string? Error { get; }
        public PluginErrorCode Code { get; }

        private PluginResult(bool success, T? value, string? error, PluginErrorCode code)
        {
            Success = success;
            Value = value;
            Error = error;
            Code = code;
        }

        public static PluginResult<T> Ok(T value) => new(true, value, null, PluginErrorCode.None);
        public static PluginResult<T> Fail(string error, PluginErrorCode code = PluginErrorCode.Unknown) =>
            new(false, default, string.IsNullOrWhiteSpace(error) ? code.ToString() : error, code);

        public override string ToString() => Success ? "OK" : $"{Code}: {Error}";
    }
}
