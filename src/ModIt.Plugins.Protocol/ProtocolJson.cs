using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModIt.Plugins.Protocol;

/// <summary>
/// Strict reading of messages from the other side of the protocol (in the host: from untrusted plugins).
/// System.Text.Json accepts null for non-nullable references and inside collections; a hostile plugin could use that
/// to crash host code. Every value that the contracts declare non-nullable, including collection elements and
/// dictionary values, is checked, and any null is rejected as a JsonException.
/// </summary>
public static class ProtocolJson
{
    private const int MaxDepth = 32;
    private static readonly NullabilityInfoContext Nullability = new(); // not thread-safe: always used under NullabilityGate
    private static readonly object NullabilityGate = new();
    private static readonly Assembly ContractsAssembly = typeof(ProtocolJson).Assembly;

    public static T Read<T>(JsonNode? node, JsonSerializerOptions? options = null) where T : class
    {
        var value = node.Deserialize<T>(options ?? JsonRpcConnection.JsonOptions) ?? throw new JsonException($"Expected {typeof(T).Name}, got nothing.");
        EnsureNoNulls(value);
        return value;
    }

    public static void EnsureNoNulls(object value) => Check(value, typeof(object).Name, 0);

    private static void Check(object value, string path, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new JsonException("The message is nested too deeply.");
        }

        var type = value.GetType();
        if (type.Assembly != ContractsAssembly || type.IsEnum || type.IsPrimitive)
        {
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetMethod is null)
            {
                continue;
            }

            NullabilityInfo info;
            lock (NullabilityGate)
            {
                info = Nullability.Create(property);
            }

            var child = property.GetValue(value);
            var childPath = $"{type.Name}.{property.Name}";
            if (child is null)
            {
                if (info.ReadState == NullabilityState.NotNull)
                {
                    throw new JsonException($"'{childPath}' must not be null.");
                }

                continue;
            }

            CheckValue(child, info, childPath, depth + 1);
        }
    }

    private static void CheckValue(object value, NullabilityInfo info, string path, int depth)
    {
        switch (value)
        {
            case string or byte[]:
                return;
            case IDictionary dictionary:
            {
                var valueInfo = info.GenericTypeArguments.Length == 2 ? info.GenericTypeArguments[1] : null;
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (entry.Value is null)
                    {
                        if (valueInfo?.ReadState == NullabilityState.NotNull)
                        {
                            throw new JsonException($"'{path}[{entry.Key}]' must not be null.");
                        }

                        continue;
                    }

                    if (valueInfo is not null)
                    {
                        CheckValue(entry.Value, valueInfo, $"{path}[{entry.Key}]", depth + 1);
                    }
                }

                return;
            }

            case IEnumerable items:
            {
                var elementInfo = info.ElementType ?? (info.GenericTypeArguments.Length == 1 ? info.GenericTypeArguments[0] : null);
                var i = 0;
                foreach (var item in items)
                {
                    if (item is null)
                    {
                        if (elementInfo?.ReadState == NullabilityState.NotNull)
                        {
                            throw new JsonException($"'{path}[{i}]' must not be null.");
                        }
                    }
                    else if (elementInfo is not null)
                    {
                        CheckValue(item, elementInfo, $"{path}[{i}]", depth + 1);
                    }

                    i++;
                }

                return;
            }

            default:
                Check(value, path, depth);
                return;
        }
    }
}
