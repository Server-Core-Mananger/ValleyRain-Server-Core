using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ValleyRain
{
    /// <summary>语义色调。原版聊天没有颜色，客户端只能用前缀符号表达层级。</summary>
    public enum PluginTextTone
    {
        /// <summary>普通信息，无前缀。</summary>
        Info,

        /// <summary>成功，前缀 <c>✓</c>。</summary>
        Success,

        /// <summary>提示，前缀 <c>提示：</c>。</summary>
        Hint,

        /// <summary>警告，前缀 <c>⚠</c>。</summary>
        Warning,

        /// <summary>错误，前缀 <c>✗</c>。</summary>
        Error
    }

    /// <summary>
    /// 聊天文本排版助手。原版客户端的聊天框不解析颜色/富文本，服务端能做的是控制换行、
    /// 前缀与结构；这里统一处理中文双宽字符、超长截断和行数上限，避免不同插件各写一套。
    /// </summary>
    public interface IPluginTextService
    {
        /// <summary>
        /// 按显示宽度换行（中文/emoji 计 2 列）。保留段落内空格，去掉首尾空白；
        /// <paramref name="maxLines"/> &gt; 0 时超出部分合并到末行并以 <c>…</c> 结尾。
        /// </summary>
        IReadOnlyList<string> Wrap(string text, int width = 42, int maxLines = 0);

        /// <summary>给一行文本加语义前缀。</summary>
        string Tone(PluginTextTone tone, string text);

        /// <summary>标题行（带分隔线），可选副标题。</summary>
        IReadOnlyList<string> Header(string title, string? subtitle = null, int width = 24);

        /// <summary>项目符号列表，逐项按宽度换行。</summary>
        IReadOnlyList<string> Bullets(IEnumerable<string> items, int width = 42, int maxLines = 0);

        /// <summary>对齐的键值列表，续行缩进到值的起始列。</summary>
        IReadOnlyList<string> KeyValues(IEnumerable<KeyValuePair<string, string>> pairs, int width = 42);

        /// <summary>按显示宽度测量字符串（中文/emoji 计 2 列）。</summary>
        int Measure(string text);
    }

    internal sealed class PluginTextService : IPluginTextService
    {
        private const int MinWidth = 8;
        private const int MaxWidth = 200;

        public int Measure(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            int width = 0;
            foreach (Rune rune in text.EnumerateRunes())
                width += RuneWidth(rune);
            return width;
        }

        public IReadOnlyList<string> Wrap(string text, int width = 42, int maxLines = 0)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text))
                return lines;

            width = Math.Clamp(width, MinWidth, MaxWidth);
            foreach (string paragraph in text.Replace("\r", "").Split('\n'))
            {
                if (paragraph.Length == 0)
                    continue;

                var builder = new StringBuilder();
                int current = 0;
                int lastSpace = -1;

                foreach (Rune rune in paragraph.EnumerateRunes())
                {
                    bool isSpace = rune.Value == ' ';
                    if (isSpace && builder.Length == 0)
                        continue;

                    int runeWidth = RuneWidth(rune);
                    if (current + runeWidth > width && builder.Length > 0)
                    {
                        if (lastSpace > 0)
                        {
                            string head = builder.ToString(0, lastSpace).TrimEnd();
                            string tail = builder.ToString(lastSpace + 1, builder.Length - lastSpace - 1);
                            builder.Clear().Append(tail);
                            current = Measure(tail);
                            lastSpace = -1;
                            if (head.Length > 0)
                                lines.Add(head);
                        }
                        else
                        {
                            lines.Add(builder.ToString().TrimEnd());
                            builder.Clear();
                            current = 0;
                            lastSpace = -1;
                        }

                        // 换行点本身是空格时直接丢弃，避免下一行以空格开头。
                        if (isSpace)
                            continue;
                    }

                    int index = builder.Length;
                    builder.Append(rune);
                    current += runeWidth;
                    if (isSpace)
                        lastSpace = index;
                }

                string remaining = builder.ToString().TrimEnd();
                if (remaining.Length > 0)
                    lines.Add(remaining);
            }

            if (maxLines > 0 && lines.Count > maxLines)
            {
                string last = lines[maxLines - 1];
                lines.RemoveRange(maxLines - 1, lines.Count - (maxLines - 1));
                lines.Add(last.TrimEnd() + "…");
            }

            return lines;
        }

        public string Tone(PluginTextTone tone, string text)
        {
            string value = text ?? "";
            return tone switch
            {
                PluginTextTone.Success => "✓ " + value,
                PluginTextTone.Hint => "提示：" + value,
                PluginTextTone.Warning => "⚠ " + value,
                PluginTextTone.Error => "✗ " + value,
                _ => value
            };
        }

        public IReadOnlyList<string> Header(string title, string? subtitle = null, int width = 24)
        {
            width = Math.Clamp(width, MinWidth, MaxWidth);
            var lines = new List<string>();
            string text = (title ?? "").Trim();
            if (text.Length == 0)
                return lines;

            int inner = Math.Max(1, width - Measure(text) - 4);
            int left = inner / 2;
            int right = inner - left;
            lines.Add(new string('═', left) + " " + text + " " + new string('═', right));

            foreach (string line in Wrap(subtitle ?? "", width))
                lines.Add(line);
            return lines;
        }

        public IReadOnlyList<string> Bullets(IEnumerable<string> items, int width = 42, int maxLines = 0)
        {
            var lines = new List<string>();
            if (items == null)
                return lines;

            width = Math.Clamp(width, MinWidth, MaxWidth);
            foreach (string item in items)
            {
                if (string.IsNullOrWhiteSpace(item))
                    continue;

                IReadOnlyList<string> wrapped = Wrap("· " + item.Trim(), width);
                for (int index = 0; index < wrapped.Count; index++)
                {
                    string line = index == 0 ? wrapped[index] : "  " + wrapped[index];
                    lines.Add(line);
                    if (maxLines > 0 && lines.Count >= maxLines)
                    {
                        lines[^1] = lines[^1] + "…";
                        return lines;
                    }
                }
            }

            return lines;
        }

        public IReadOnlyList<string> KeyValues(IEnumerable<KeyValuePair<string, string>> pairs, int width = 42)
        {
            var lines = new List<string>();
            if (pairs == null)
                return lines;

            width = Math.Clamp(width, MinWidth, MaxWidth);
            List<KeyValuePair<string, string>> list = pairs
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .ToList();
            if (list.Count == 0)
                return lines;

            int keyWidth = list.Max(pair => Measure(pair.Key));
            foreach (KeyValuePair<string, string> pair in list)
            {
                string key = pair.Key;
                string value = pair.Value ?? "";
                string prefix = "· " + key + new string(' ', keyWidth - Measure(key)) + "：";
                int valueWidth = Math.Max(MinWidth, width - Measure(prefix));
                IReadOnlyList<string> wrapped = Wrap(value, valueWidth);
                if (wrapped.Count == 0)
                {
                    lines.Add(prefix.TrimEnd());
                    continue;
                }

                lines.Add(prefix + wrapped[0]);
                string indent = new string(' ', Measure(prefix));
                for (int index = 1; index < wrapped.Count; index++)
                    lines.Add(indent + wrapped[index]);
            }

            return lines;
        }

        private static int RuneWidth(Rune rune)
        {
            int value = rune.Value;
            if (value < 0x20)
                return 0;
            if (value == 0x200D || (value >= 0xFE00 && value <= 0xFE0F))
                return 0;

            return IsWide(value) ? 2 : 1;
        }

        private static bool IsWide(int value) =>
            (value >= 0x1100 && value <= 0x115F) ||
            (value >= 0x2E80 && value <= 0xA4CF) ||
            (value >= 0xAC00 && value <= 0xD7A3) ||
            (value >= 0xF900 && value <= 0xFAFF) ||
            (value >= 0xFE10 && value <= 0xFE19) ||
            (value >= 0xFE30 && value <= 0xFE6F) ||
            (value >= 0xFF00 && value <= 0xFF60) ||
            (value >= 0xFFE0 && value <= 0xFFE6) ||
            (value >= 0x1F300 && value <= 0x1FAFF) ||
            (value >= 0x20000 && value <= 0x3FFFD);
    }
}
