using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ValleyRain
{
    /// <summary>
    /// Fills keys missing from a plugin config file with the defaults produced by a fresh
    /// instance of the config type.
    ///
    /// The merge is textual: existing text (including <c>//</c> / <c>/* */</c> comments,
    /// indentation and key order) is never rewritten, missing members are inserted right
    /// after the last member of the object that needs them. Arrays are left untouched.
    /// </summary>
    internal static class PluginConfigMerger
    {
        private static readonly JsonDocumentOptions DefaultsOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonReaderOptions ReaderOptions = new()
        {
            CommentHandling = JsonCommentHandling.Allow,
            AllowTrailingCommas = true
        };

        private sealed class Insertion
        {
            public int Offset;
            public string Text = "";
        }

        private sealed class Frame
        {
            public bool IsObject;
            public JsonElement Defaults;
            public int StartOffset;
            public int Depth;
            public bool HasProperty;
            public int LastValueEnd;
            public readonly HashSet<string> Seen = new(StringComparer.Ordinal);
        }

        public static string Merge(string currentJson, string defaultsJson, out bool changed)
        {
            changed = false;
            if (string.IsNullOrWhiteSpace(currentJson) || string.IsNullOrWhiteSpace(defaultsJson))
                return currentJson;

            string prefix = "";
            string body = currentJson;
            if (body.Length > 0 && body[0] == '\uFEFF')
            {
                prefix = "\uFEFF";
                body = body[1..];
            }

            List<Insertion> insertions;
            try
            {
                using JsonDocument defaults = JsonDocument.Parse(defaultsJson, DefaultsOptions);
                if (defaults.RootElement.ValueKind != JsonValueKind.Object)
                    return currentJson;

                insertions = Plan(body, defaults.RootElement);
            }
            catch (JsonException)
            {
                return currentJson;
            }

            if (insertions.Count == 0)
                return currentJson;

            changed = true;
            return prefix + Apply(body, insertions);
        }

        /// <summary>Walks the existing JSON and records where missing defaults must be inserted.</summary>
        private static List<Insertion> Plan(string json, JsonElement defaultsRoot)
        {
            var insertions = new List<Insertion>();
            var stack = new Stack<Frame>();

            byte[] bytes = Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(bytes, ReaderOptions);
            JsonElement? pendingDefaults = defaultsRoot;

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.Comment:
                        continue;

                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                    {
                        bool isObject = reader.TokenType == JsonTokenType.StartObject;
                        JsonElement childDefaults = default;
                        if (isObject && pendingDefaults.HasValue &&
                            pendingDefaults.Value.ValueKind == JsonValueKind.Object)
                            childDefaults = pendingDefaults.Value;

                        stack.Push(new Frame
                        {
                            IsObject = isObject,
                            Defaults = childDefaults,
                            StartOffset = CharIndex(bytes, (int)reader.BytesConsumed - 1),
                            Depth = reader.CurrentDepth
                        });
                        pendingDefaults = null;
                        break;
                    }

                    case JsonTokenType.PropertyName:
                    {
                        if (stack.Count == 0)
                            break;

                        Frame frame = stack.Peek();
                        string key = reader.GetString() ?? "";
                        frame.Seen.Add(key);
                        frame.HasProperty = true;
                        pendingDefaults = frame.Defaults.ValueKind == JsonValueKind.Object &&
                                          frame.Defaults.TryGetProperty(key, out JsonElement child)
                            ? child
                            : null;
                        break;
                    }

                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                    {
                        if (stack.Count == 0)
                            break;

                        Frame frame = stack.Pop();
                        int end = CharIndex(bytes, (int)reader.BytesConsumed);
                        if (frame.IsObject)
                            PlanMissing(insertions, frame, json, end - 1);

                        pendingDefaults = null;
                        if (stack.Count > 0 && stack.Peek().IsObject)
                            stack.Peek().LastValueEnd = end;
                        break;
                    }

                    case JsonTokenType.Number:
                    case JsonTokenType.String:
                    case JsonTokenType.True:
                    case JsonTokenType.False:
                    case JsonTokenType.Null:
                        if (stack.Count > 0 && stack.Peek().IsObject)
                            stack.Peek().LastValueEnd = CharIndex(bytes, (int)reader.BytesConsumed);
                        pendingDefaults = null;
                        break;
                }
            }

            return insertions;
        }

        /// <summary>
        /// <see cref="Utf8JsonReader"/> reports byte offsets while the merge edits the UTF-8
        /// decoded string; convert at token boundaries so multi-byte comments cannot shift
        /// insertion points.
        /// </summary>
        private static int CharIndex(byte[] bytes, int byteOffset)
        {
            byteOffset = Math.Clamp(byteOffset, 0, bytes.Length);
            return Encoding.UTF8.GetCharCount(bytes, 0, byteOffset);
        }

        private static void PlanMissing(List<Insertion> insertions, Frame frame, string json, int closeOffset)
        {
            if (frame.Defaults.ValueKind != JsonValueKind.Object)
                return;

            var missing = new List<(string Key, string Value)>();
            foreach (JsonProperty property in frame.Defaults.EnumerateObject())
            {
                if (frame.Seen.Contains(property.Name))
                    continue;
                missing.Add((property.Name, property.Value.GetRawText()));
            }

            if (missing.Count == 0)
                return;

            string indent = new string(' ', (frame.Depth + 1) * 2);
            var builder = new StringBuilder();

            if (!frame.HasProperty)
            {
                // Empty object: open a new block before the closing brace.
                foreach ((string key, string value) in missing)
                {
                    if (builder.Length > 0)
                        builder.Append(',');
                    builder.Append('\n').Append(indent)
                        .Append(Encode(key)).Append(": ").Append(value);
                }
                builder.Append('\n').Append(new string(' ', frame.Depth * 2));

                insertions.Add(new Insertion
                {
                    Offset = frame.StartOffset + 1,
                    Text = builder.ToString()
                });
                return;
            }

            for (int index = 0; index < missing.Count; index++)
            {
                if (index > 0)
                    builder.Append(',');
                builder.Append('\n').Append(indent)
                    .Append(Encode(missing[index].Key)).Append(": ").Append(missing[index].Value);
            }

            (bool comma, int commaEnd, int commentEnd) = ScanTrailing(json, frame.LastValueEnd, closeOffset);

            if (!comma)
            {
                // The comma has to sit right after the value, before any trailing comment.
                insertions.Add(new Insertion { Offset = frame.LastValueEnd, Text = "," });
            }

            int textOffset = Math.Max(comma ? commaEnd : frame.LastValueEnd, commentEnd);

            insertions.Add(new Insertion
            {
                Offset = textOffset,
                Text = builder.ToString()
            });
        }

        /// <summary>
        /// Skips whitespace and comments between the last member value and the closing brace,
        /// reporting whether a trailing comma exists and where the last comment ends.
        /// </summary>
        private static (bool Comma, int CommaEnd, int CommentEnd) ScanTrailing(string json, int from, int to)
        {
            bool comma = false;
            int commaEnd = 0;
            int commentEnd = 0;
            int index = Math.Max(0, from);

            while (index < to)
            {
                char current = json[index];
                if (char.IsWhiteSpace(current))
                {
                    index++;
                    continue;
                }

                if (current == '/' && index + 1 < to && json[index + 1] == '/')
                {
                    index += 2;
                    while (index < to && json[index] != '\n' && json[index] != '\r')
                        index++;
                    commentEnd = index;
                    continue;
                }

                if (current == '/' && index + 1 < to && json[index + 1] == '*')
                {
                    index += 2;
                    while (index + 1 < to && !(json[index] == '*' && json[index + 1] == '/'))
                        index++;
                    index = Math.Min(to, index + 2);
                    commentEnd = index;
                    continue;
                }

                if (current == ',' && !comma)
                {
                    comma = true;
                    commaEnd = index + 1;
                    index++;
                    continue;
                }

                break;
            }

            return (comma, commaEnd, commentEnd);
        }

        /// <summary>Applies insertions in ascending offset order without moving earlier positions.</summary>
        private static string Apply(string json, List<Insertion> insertions)
        {
            var builder = new StringBuilder(json.Length + insertions.Sum(item => item.Text.Length));
            int position = 0;
            foreach (Insertion insertion in insertions.OrderBy(item => item.Offset))
            {
                int offset = Math.Clamp(insertion.Offset, position, json.Length);
                builder.Append(json, position, offset - position);
                builder.Append(insertion.Text);
                position = offset;
            }

            builder.Append(json, position, json.Length - position);
            return builder.ToString();
        }

        private static string Encode(string value) =>
            "\"" + JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";
    }
}
