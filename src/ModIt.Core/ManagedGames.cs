using System.Text.Json;
using System.Text.Json.Nodes;

namespace ModIt.Core;

/// <summary>Result of setting up a managed installation: how to start it, and anything the user should know.</summary>
public sealed record GameSetupOutcome(LaunchCommand? Launch, IReadOnlyList<string> Notes)
{
    /// <summary>Settings the setup decided (e.g. the mod loader version it installed); stored with the game's settings.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Starts a managed installation: a program inside ModIt's folder for that game, its arguments (absolute already),
/// and JSON edits to apply just before starting ("${now}" in string values becomes the current time).
/// </summary>
public sealed record LaunchCommand
{
    public required string Program { get; init; }

    public List<string> Args { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    public List<JsonEdit> Before { get; init; } = [];

    /// <summary>Key paths to delete from JSON files when the installation is removed (ValueJson is unused).</summary>
    public List<JsonEdit> OnRemove { get; init; } = [];
}

/// <summary>Sets one property, found by its path of keys, in a JSON file.</summary>
public sealed record JsonEdit(string File, List<string> Pointer, string ValueJson);

/// <summary>Small, careful edits of JSON files that other programs also write (e.g. a launcher's profile list).</summary>
public static class JsonFileEdit
{
    public const long MaxFileBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Sets <paramref name="pointer"/> to <paramref name="value"/>, creating the file and any missing objects. Other
    /// content is kept. The file is replaced atomically.
    /// </summary>
    public static void Set(string file, IReadOnlyList<string> pointer, JsonNode? value)
    {
        if (pointer.Count == 0)
        {
            throw new ModItException("A JSON edit needs at least one key.");
        }

        JsonObject root;
        if (File.Exists(file))
        {
            if (new FileInfo(file).Length > MaxFileBytes)
            {
                throw new ModItException($"{Path.GetFileName(file)} is unexpectedly large; not changed.");
            }

            try
            {
                root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                       ?? throw new ModItException($"{Path.GetFileName(file)} isn't a JSON object; not changed.");
            }
            catch (JsonException ex)
            {
                throw new ModItException($"{Path.GetFileName(file)} isn't valid JSON ({ex.Message}); not changed.");
            }
        }
        else
        {
            root = [];
        }

        var node = root;
        foreach (var key in pointer.Take(pointer.Count - 1))
        {
            if (node[key] is not JsonObject child)
            {
                child = [];
                node[key] = child;
            }

            node = child;
        }

        node[pointer[^1]] = value?.DeepClone();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".modit-tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Deletes the property at <paramref name="pointer"/> if the file and path exist. Other content is kept.</summary>
    public static void Remove(string file, IReadOnlyList<string> pointer)
    {
        if (pointer.Count == 0 || !File.Exists(file) || new FileInfo(file).Length > MaxFileBytes)
        {
            return;
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch (JsonException)
        {
            return; // not ours to repair
        }

        var node = root;
        foreach (var key in pointer.Take(pointer.Count - 1))
        {
            node = node?[key] as JsonObject;
        }

        if (node is null || !node.Remove(pointer[^1]))
        {
            return;
        }

        var temp = file + ".modit-tmp";
        File.WriteAllText(temp, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Changes the texts directly in the object at <paramref name="pointer"/>, if the file has it. Written only when one changes.</summary>
    public static void ChangeTexts(string file, IReadOnlyList<string> pointer, Func<string, string> change)
    {
        if (!File.Exists(file) || new FileInfo(file).Length > MaxFileBytes)
        {
            return;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return; // not ours to repair
        }

        foreach (var key in pointer)
        {
            node = (node as JsonObject)?[key];
        }

        foreach (var (key, value) in (node as JsonObject)?.ToList() ?? [])
        {
            if (value is JsonValue v && v.TryGetValue<string>(out var text) && change(text) is var changed && !string.Equals(changed, text, StringComparison.Ordinal))
            {
                Set(file, [.. pointer, key], JsonValue.Create(changed));
            }
        }
    }

    /// <summary>A copy of <paramref name="value"/> with every string's placeholders replaced.</summary>
    public static JsonNode? Replace(JsonNode? value, Func<string, string> replace) => value switch
    {
        null => null,
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Replace(p.Value, replace)))),
        JsonArray a => new JsonArray(a.Select(x => Replace(x, replace)).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(replace(s)),
        _ => value.DeepClone(),
    };
}
