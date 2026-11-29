using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ModIt.Archives;

namespace ModIt.Installation;

/// <summary>
/// Maps files under <see cref="From"/> (a folder prefix inside the archive; "" = everything) to
/// <see cref="To"/> (a folder under deploy root <see cref="Root"/>).
/// </summary>
public sealed record MappingRule(string From, string Root, string To);

public sealed record PlannedMapping(string SourceRelPath, string RootId, string TargetRelPath);

public sealed record InstallPlanResult(IReadOnlyList<PlannedMapping> Mappings, IReadOnlyList<string> Unmapped);

/// <summary>
/// A declarative, replayable description of how an archive's files map onto a game's deploy roots.
/// In later milestones game plugins produce these; the core only evaluates them.
/// </summary>
public sealed partial record InstallPlan
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
    };

    public required IReadOnlyList<MappingRule> Rules { get; init; }

    /// <summary>If every file sits under one top-level folder, strip it (common "ModName/..." packaging).</summary>
    public bool StripSingleTopFolder { get; init; } = true;

    public static InstallPlan Everything(string rootId) => new() { Rules = [new MappingRule("", rootId, "")] };

    public string ToCanonicalJson() => JsonSerializer.Serialize(this, JsonOptions);

    public byte[] ComputeHash() => Hashing.Sha256(Encoding.UTF8.GetBytes(ToCanonicalJson()));

    public static InstallPlan FromJson(string json) =>
        JsonSerializer.Deserialize<InstallPlan>(json, JsonOptions) ?? throw new InvalidDataException("Install plan JSON is empty.");

    public void Validate(IReadOnlyCollection<string> knownRoots)
    {
        if (Rules.Count == 0)
        {
            throw new InvalidDataException("An install plan needs at least one mapping rule.");
        }

        foreach (var rule in Rules)
        {
            if (!RootIdPattern().IsMatch(rule.Root))
            {
                throw new InvalidDataException($"Root id '{rule.Root}' is invalid (allowed: lowercase letters, digits, '-', '_').");
            }

            if (!knownRoots.Contains(rule.Root))
            {
                throw new InvalidDataException($"Install plan targets unknown root '{rule.Root}'.");
            }

            if (rule.From.Length > 0)
            {
                ArchivePathValidator.Normalize(rule.From);
            }

            if (rule.To.Length > 0)
            {
                ArchivePathValidator.Normalize(rule.To);
            }
        }
    }

    public InstallPlanResult Apply(IEnumerable<string> extractedRelativePaths)
    {
        var files = extractedRelativePaths.ToList();
        var prefix = StripSingleTopFolder ? FindSingleTopFolder(files) : null;

        var mappings = new List<PlannedMapping>(files.Count);
        var unmapped = new List<string>();
        var targets = new Dictionary<(string, string), string>();

        foreach (var file in files)
        {
            var path = prefix is null ? file : file[(prefix.Length + 1)..];
            var rule = Rules.FirstOrDefault(r => r.From.Length == 0 || path.StartsWith(r.From.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase));
            if (rule is null)
            {
                unmapped.Add(file);
                continue;
            }

            var remainder = rule.From.Length == 0 ? path : path[(rule.From.TrimEnd('/').Length + 1)..];
            var target = ArchivePathValidator.Normalize(rule.To.Length == 0 ? remainder : rule.To.TrimEnd('/') + "/" + remainder);

            var key = (rule.Root, PathKeys.For(target));
            if (targets.TryGetValue(key, out var other))
            {
                throw new InvalidDataException($"Install plan maps both '{other}' and '{file}' to '{rule.Root}/{target}'.");
            }

            targets[key] = file;
            mappings.Add(new PlannedMapping(file, rule.Root, target));
        }

        return new InstallPlanResult(mappings, unmapped);
    }

    private static string? FindSingleTopFolder(List<string> files)
    {
        if (files.Count == 0)
        {
            return null;
        }

        string? top = null;
        foreach (var file in files)
        {
            var slash = file.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                return null; // a file at the top level: nothing to strip
            }

            var first = file[..slash];
            if (top is null)
            {
                top = first;
            }
            else if (!string.Equals(top, first, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return top;
    }

    [GeneratedRegex("^[a-z0-9_-]{1,32}$")]
    private static partial Regex RootIdPattern();
}
