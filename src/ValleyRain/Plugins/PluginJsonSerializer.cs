#pragma warning disable SYSLIB0050

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ValleyRain
{
    /// <summary>
    /// Reflection JSON mapper for <b>plugin-owned types</b>.
    ///
    /// <see cref="System.Text.Json"/> keeps process-wide reflection / reflection-emit caches
    /// (for example <c>ReflectionEmitCachingMemberAccessor</c>) that hold <see cref="Type"/>
    /// and <see cref="MemberInfo"/> instances after serialization. Types from a collectible
    /// <see cref="System.Runtime.Loader.AssemblyLoadContext"/> therefore pin that context and
    /// break hot reload. This mapper reads/writes JSON without touching those caches, so a
    /// reloaded plugin can actually unload.
    ///
    /// It covers the shapes used by plugin configuration and storage: primitives, strings,
    /// enums, common BCL value types, arrays, common generic collections, string-keyed
    /// dictionaries and public read/write properties (honouring <c>JsonIgnore</c> and
    /// <c>JsonPropertyName</c>).
    /// </summary>
    internal sealed class PluginJsonSerializer
    {
        private static readonly JsonDocumentOptions DocumentOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private readonly ConcurrentDictionary<Type, PropertyInfo[]> _properties = new();

        public string Serialize(object? value, bool indented = true)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented }))
            {
                WriteValue(writer, value, value?.GetType());
                writer.Flush();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public T? Deserialize<T>(string json) => (T?)Deserialize(json, typeof(T));

        public object? Deserialize(string json, Type type)
        {
            using JsonDocument document = JsonDocument.Parse(json, DocumentOptions);
            return ReadValue(document.RootElement, type);
        }

        // ------------------------------------------------------------------ write

        private void WriteValue(Utf8JsonWriter writer, object? value, Type? declaredType)
        {
            if (value == null)
            {
                writer.WriteNullValue();
                return;
            }

            Type type = value.GetType();
            type = Nullable.GetUnderlyingType(type) ?? type;

            if (value is JsonElement element)
            {
                element.WriteTo(writer);
                return;
            }

            if (value is JsonDocument document)
            {
                document.RootElement.WriteTo(writer);
                return;
            }

            if (type == typeof(string) || type == typeof(char))
            {
                writer.WriteStringValue(value.ToString());
                return;
            }

            if (type == typeof(bool))
            {
                writer.WriteBooleanValue((bool)value);
                return;
            }

            if (type.IsEnum)
            {
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                return;
            }

            switch (value)
            {
                case byte b: writer.WriteNumberValue(b); return;
                case sbyte sb: writer.WriteNumberValue(sb); return;
                case short s: writer.WriteNumberValue(s); return;
                case ushort us: writer.WriteNumberValue(us); return;
                case int i: writer.WriteNumberValue(i); return;
                case uint ui: writer.WriteNumberValue(ui); return;
                case long l: writer.WriteNumberValue(l); return;
                case ulong ul: writer.WriteNumberValue(ul); return;
                case float f: writer.WriteNumberValue(f); return;
                case double d: writer.WriteNumberValue(d); return;
                case decimal m: writer.WriteNumberValue(m); return;
            }

            if (type == typeof(DateTime))
            {
                writer.WriteStringValue(((DateTime)value).ToString("O", CultureInfo.InvariantCulture));
                return;
            }

            if (type == typeof(DateTimeOffset))
            {
                writer.WriteStringValue(((DateTimeOffset)value).ToString("O", CultureInfo.InvariantCulture));
                return;
            }

            if (type == typeof(TimeSpan))
            {
                writer.WriteStringValue(((TimeSpan)value).ToString("c", CultureInfo.InvariantCulture));
                return;
            }

            if (type == typeof(Guid))
            {
                writer.WriteStringValue((Guid)value);
                return;
            }

            if (type == typeof(Uri))
            {
                writer.WriteStringValue(value.ToString());
                return;
            }

            if (value is byte[] bytes)
            {
                writer.WriteBase64StringValue(bytes);
                return;
            }

            if (TryGetDictionaryTypes(type, out Type? keyType, out Type? valueType))
            {
                if (keyType != typeof(string) || value is not IDictionary dictionary)
                {
                    writer.WriteStartArray();
                    writer.WriteEndArray();
                    return;
                }

                writer.WriteStartObject();
                foreach (DictionaryEntry entry in dictionary)
                {
                    writer.WritePropertyName(entry.Key?.ToString() ?? "");
                    WriteValue(writer, entry.Value, valueType);
                }
                writer.WriteEndObject();
                return;
            }

            if (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string))
            {
                Type? elementType = GetElementType(type);
                writer.WriteStartArray();
                foreach (object? item in (IEnumerable)value)
                    WriteValue(writer, item, elementType);
                writer.WriteEndArray();
                return;
            }

            writer.WriteStartObject();
            foreach (PropertyInfo property in GetWritableProperties(type))
            {
                string name = GetJsonName(property);
                writer.WritePropertyName(name);
                WriteValue(writer, property.GetValue(value), property.PropertyType);
            }
            writer.WriteEndObject();
        }

        // ------------------------------------------------------------------ read

        private object? ReadValue(JsonElement element, Type type)
        {
            if (type == typeof(JsonElement))
                return element.Clone();

            if (type == typeof(JsonDocument))
                return JsonDocument.Parse(element.GetRawText());

            if (type == typeof(object))
                return ReadUntyped(element);

            Type underlying = Nullable.GetUnderlyingType(type) ?? type;
            if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
                return type.IsValueType && Nullable.GetUnderlyingType(type) == null
                    ? Activator.CreateInstance(type)
                    : null;

            if (underlying == typeof(string))
                return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();

            if (underlying == typeof(char))
                return element.GetString()?.FirstOrDefault() ?? '\0';

            if (underlying == typeof(bool))
                return element.ValueKind == JsonValueKind.True ||
                       (element.ValueKind == JsonValueKind.String &&
                        bool.TryParse(element.GetString(), out bool parsedBool) && parsedBool);

            if (underlying.IsEnum)
            {
                if (element.ValueKind == JsonValueKind.String)
                {
                    string text = element.GetString() ?? "";
                    return Enum.TryParse(underlying, text, ignoreCase: true, out object? parsedEnum)
                        ? parsedEnum
                        : Activator.CreateInstance(underlying);
                }
                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long enumValue))
                    return Enum.ToObject(underlying, enumValue);
                return Activator.CreateInstance(underlying);
            }

            if (underlying == typeof(byte)) return element.GetByte();
            if (underlying == typeof(sbyte)) return element.GetSByte();
            if (underlying == typeof(short)) return element.GetInt16();
            if (underlying == typeof(ushort)) return element.GetUInt16();
            if (underlying == typeof(int)) return element.GetInt32();
            if (underlying == typeof(uint)) return element.GetUInt32();
            if (underlying == typeof(long)) return element.GetInt64();
            if (underlying == typeof(ulong)) return element.GetUInt64();
            if (underlying == typeof(float)) return element.GetSingle();
            if (underlying == typeof(double)) return element.GetDouble();
            if (underlying == typeof(decimal)) return element.GetDecimal();

            if (underlying == typeof(DateTime)) return element.GetDateTime();
            if (underlying == typeof(DateTimeOffset)) return element.GetDateTimeOffset();
            if (underlying == typeof(Guid)) return element.GetGuid();
            if (underlying == typeof(Uri)) return new Uri(element.GetString() ?? "", UriKind.RelativeOrAbsolute);
            if (underlying == typeof(TimeSpan) &&
                TimeSpan.TryParse(element.GetString(), CultureInfo.InvariantCulture, out TimeSpan span))
                return span;

            if (underlying == typeof(byte[]) && element.ValueKind == JsonValueKind.String)
                return Convert.FromBase64String(element.GetString() ?? "");

            if (TryGetDictionaryTypes(underlying, out Type? keyType, out Type? valueType))
            {
                if (keyType != typeof(string) || element.ValueKind != JsonValueKind.Object)
                    return CreateEmpty(underlying);

                Type dictionaryType = typeof(Dictionary<,>).MakeGenericType(keyType!, valueType!);
                var dictionary = (IDictionary)Activator.CreateInstance(dictionaryType)!;
                foreach (JsonProperty property in element.EnumerateObject())
                    dictionary[property.Name] = ReadValue(property.Value, valueType!);
                return dictionary;
            }

            if (underlying.IsArray)
            {
                Type elementType = underlying.GetElementType()!;
                if (element.ValueKind != JsonValueKind.Array)
                    return Array.CreateInstance(elementType, 0);
                var items = new List<object?>();
                foreach (JsonElement item in element.EnumerateArray())
                    items.Add(ReadValue(item, elementType));
                Array array = Array.CreateInstance(elementType, items.Count);
                for (int index = 0; index < items.Count; index++)
                    array.SetValue(items[index], index);
                return array;
            }

            if (typeof(IEnumerable).IsAssignableFrom(underlying) && underlying != typeof(string))
            {
                Type elementType = GetElementType(underlying) ?? typeof(object);
                if (element.ValueKind != JsonValueKind.Array)
                    return CreateEmpty(underlying);
                Type listType = typeof(List<>).MakeGenericType(elementType);
                var list = (IList)Activator.CreateInstance(listType)!;
                foreach (JsonElement item in element.EnumerateArray())
                    list.Add(ReadValue(item, elementType));
                return ConvertList(underlying, elementType, list);
            }

            if (element.ValueKind != JsonValueKind.Object)
                return CreateEmpty(underlying);

            object instance = CreateInstance(underlying);
            foreach (PropertyInfo property in GetWritableProperties(underlying))
            {
                string name = GetJsonName(property);
                if (TryGetProperty(element, name, out JsonElement propertyElement))
                    property.SetValue(instance, ReadValue(propertyElement, property.PropertyType));
            }
            return instance;
        }

        private static object? ReadUntyped(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    return null;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return element.GetBoolean();
                case JsonValueKind.String:
                    return element.GetString();
                case JsonValueKind.Number:
                    return element.TryGetInt64(out long integer) ? integer : element.GetDouble();
                case JsonValueKind.Array:
                    return element.EnumerateArray().Select(ReadUntyped).ToList();
                case JsonValueKind.Object:
                    var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (JsonProperty property in element.EnumerateObject())
                        map[property.Name] = ReadUntyped(property.Value);
                    return map;
                default:
                    return null;
            }
        }

        // ------------------------------------------------------------------ metadata

        private PropertyInfo[] GetWritableProperties(Type type) =>
            _properties.GetOrAdd(type, static candidate =>
                candidate.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(property => property.GetIndexParameters().Length == 0)
                    .Where(property => property.CanRead && property.CanWrite)
                    .Where(property => property.GetCustomAttribute<JsonIgnoreAttribute>() == null)
                    .ToArray());

        private static string GetJsonName(PropertyInfo property) =>
            property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? property.Name;

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.TryGetProperty(name, out value))
                return true;

            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            return false;
        }

        private static Type? GetElementType(Type type)
        {
            if (type.IsArray)
                return type.GetElementType();

            if (type.IsGenericType)
            {
                Type definition = type.GetGenericTypeDefinition();
                if (definition == typeof(List<>) || definition == typeof(HashSet<>) ||
                    definition == typeof(IList<>) || definition == typeof(ICollection<>) ||
                    definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyList<>) ||
                    definition == typeof(IReadOnlyCollection<>) || definition == typeof(Queue<>) ||
                    definition == typeof(Stack<>))
                {
                    return type.GetGenericArguments()[0];
                }
            }

            foreach (Type contract in type.GetInterfaces())
            {
                if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    return contract.GetGenericArguments()[0];
            }

            return null;
        }

        private static bool TryGetDictionaryTypes(Type type, out Type? keyType, out Type? valueType)
        {
            keyType = null;
            valueType = null;

            IEnumerable<Type> candidates = type.IsInterface
                ? new[] { type }
                : new[] { type }.Concat(type.GetInterfaces());

            foreach (Type candidate in candidates)
            {
                if (!candidate.IsGenericType)
                    continue;

                Type definition = candidate.GetGenericTypeDefinition();
                if (definition != typeof(IDictionary<,>) &&
                    definition != typeof(IReadOnlyDictionary<,>) &&
                    definition != typeof(Dictionary<,>) &&
                    definition != typeof(SortedDictionary<,>) &&
                    definition != typeof(ConcurrentDictionary<,>))
                {
                    continue;
                }

                Type[] arguments = candidate.GetGenericArguments();
                keyType = arguments[0];
                valueType = arguments[1];
                return true;
            }

            return false;
        }

        private static object CreateInstance(Type type)
        {
            try
            {
                return Activator.CreateInstance(type) ?? RuntimeHelpers.GetUninitializedObject(type);
            }
            catch
            {
                return RuntimeHelpers.GetUninitializedObject(type);
            }
        }

        private static object? CreateEmpty(Type type)
        {
            try
            {
                return Activator.CreateInstance(type);
            }
            catch
            {
                return type.IsValueType ? RuntimeHelpers.GetUninitializedObject(type) : null;
            }
        }

        private static object ConvertList(Type targetType, Type elementType, IList list)
        {
            if (targetType.IsArray)
            {
                Array array = Array.CreateInstance(elementType, list.Count);
                for (int index = 0; index < list.Count; index++)
                    array.SetValue(list[index], index);
                return array;
            }

            Type? concrete = null;
            if (targetType.IsGenericType)
            {
                Type definition = targetType.GetGenericTypeDefinition();
                if (definition == typeof(HashSet<>))
                    concrete = typeof(HashSet<>).MakeGenericType(elementType);
            }

            if (concrete == null)
                return list;

            object set = Activator.CreateInstance(concrete)!;
            MethodInfo add = concrete.GetMethod("Add", new[] { elementType })!;
            foreach (object? item in list)
                add.Invoke(set, new[] { item });
            return set;
        }
    }
}
