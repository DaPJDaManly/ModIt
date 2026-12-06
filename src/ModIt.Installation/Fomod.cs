using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ModIt.Installation.Fomod;

// FOMOD: the step-by-step installer many mods ship as fomod/ModuleConfig.xml (steps, groups of options, condition flags,
// file dependencies). Only the declarative XML is read; C# script installers are never run. Every path it names is a path
// inside the archive, checked like any other, and the result is an ordinary install plan of exact files.

public enum FomodGroupType
{
    SelectExactlyOne,
    SelectAtMostOne,
    SelectAtLeastOne,
    SelectAll,
    SelectAny,
}

public enum FomodOptionType
{
    Required,
    Optional,
    Recommended,
    NotUsable,
    CouldBeUsable,
}

/// <summary>A file or folder an option installs. Destination null: the same path as Source; "" : the root (a file keeps its name).</summary>
public sealed record FomodFile(string Source, string? Destination, bool IsFolder, int Priority, bool AlwaysInstall, bool InstallIfUsable);

/// <summary>What conditions are checked against: flags set by earlier choices, and whether a file is in the game ("Active", "Inactive", "Missing").</summary>
public sealed record FomodContext(IReadOnlyDictionary<string, string> Flags, Func<string, string> FileState);

public abstract record FomodCondition
{
    public abstract bool Holds(FomodContext context);
}

public sealed record FomodAll(bool And, IReadOnlyList<FomodCondition> Parts) : FomodCondition
{
    public override bool Holds(FomodContext context) =>
        Parts.Count == 0 || (And ? Parts.All(p => p.Holds(context)) : Parts.Any(p => p.Holds(context)));
}

public sealed record FomodFlagIs(string Flag, string Value) : FomodCondition
{
    // A flag nothing has set counts as "".
    public override bool Holds(FomodContext context) =>
        string.Equals(context.Flags.GetValueOrDefault(Flag) ?? "", Value, StringComparison.OrdinalIgnoreCase);
}

public sealed record FomodFileIs(string File, string State) : FomodCondition
{
    public override bool Holds(FomodContext context) => string.Equals(context.FileState(File), State, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Game, script extender or installer version checks: ModIt can't tell, so they count as met.</summary>
public sealed record FomodVersionCheck : FomodCondition
{
    public override bool Holds(FomodContext context) => true;
}

public sealed record FomodTypePattern(FomodCondition Condition, FomodOptionType Type);

public sealed record FomodOption(string Name, string Description, string? Image, IReadOnlyList<FomodFile> Files,
    IReadOnlyList<KeyValuePair<string, string>> Flags, FomodOptionType DefaultType, IReadOnlyList<FomodTypePattern> Patterns)
{
    public FomodOptionType TypeIn(FomodContext context) =>
        Patterns.FirstOrDefault(p => p.Condition.Holds(context))?.Type ?? DefaultType;
}

public sealed record FomodGroup(string Name, FomodGroupType Type, IReadOnlyList<FomodOption> Options);

public sealed record FomodStep(string Name, FomodCondition? Visible, IReadOnlyList<FomodGroup> Groups);

public sealed record FomodConditionalInstall(FomodCondition Condition, IReadOnlyList<FomodFile> Files);

public sealed record FomodConfig(string ModuleName, string? ModuleImage, IReadOnlyList<FomodFile> RequiredFiles, IReadOnlyList<FomodStep> Steps,
    IReadOnlyList<FomodConditionalInstall> ConditionalInstalls);

/// <summary>Choices by name, so they can be recorded and replayed (a modlist, a reinstall).</summary>
public sealed record FomodChoices(IReadOnlyList<FomodStepChoice> Steps);

public sealed record FomodStepChoice(string Step, IReadOnlyList<FomodGroupChoice> Groups);

public sealed record FomodGroupChoice(string Group, IReadOnlyList<string> Options);

public static class FomodReader
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxItems = 2000;

    /// <summary>Reads a ModuleConfig.xml: never resolves DTDs or external entities; at most 8 MiB.</summary>
    public static FomodConfig Read(byte[] bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new InvalidDataException("This mod's installer file (fomod/ModuleConfig.xml) is too large.");
        }

        XDocument doc;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes * 2L, IgnoreComments = true };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            // Many installers declare one encoding and use another: read the text by its byte order mark (else UTF-8) instead.
            var text = Decode(bytes);
            var start = text.IndexOf("?>", StringComparison.Ordinal);
            if (text.TrimStart().StartsWith("<?xml", StringComparison.Ordinal) && start > 0)
            {
                text = text[(start + 2)..];
            }

            try
            {
                using var reader = XmlReader.Create(new StringReader(text), settings);
                doc = XDocument.Load(reader);
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException($"This mod's installer file (fomod/ModuleConfig.xml) can't be read: {ex.Message}");
            }
        }

        var root = doc.Root ?? throw new InvalidDataException("This mod's installer file (fomod/ModuleConfig.xml) is empty.");
        var steps = Ordered(Child(root, "installSteps"), "installStep").Select(ReadStep).Take(200).ToList();
        var conditional = Children(Child(Child(root, "conditionalFileInstalls"), "patterns"), "pattern")
            .Select(p => new FomodConditionalInstall(Condition(Child(p, "dependencies")) ?? new FomodAll(true, []), Files(Child(p, "files"))))
            .Take(MaxItems).ToList();
        return new FomodConfig(
            Text(Child(root, "moduleName")) ?? "This mod",
            Attr(Child(root, "moduleImage"), "path"),
            Files(Child(root, "requiredInstallFiles")),
            steps,
            conditional);
    }

    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static FomodStep ReadStep(XElement step) => new(
        Attr(step, "name") ?? "Options",
        Child(step, "visible") is { } visible ? Composite(visible, true) : null,
        Ordered(Child(step, "optionalFileGroups"), "group").Select(ReadGroup).Take(200).ToList());

    private static FomodGroup ReadGroup(XElement group) => new(
        Attr(group, "name") ?? "Options",
        Enum.TryParse<FomodGroupType>(Attr(group, "type"), true, out var type) ? type : FomodGroupType.SelectAny,
        Ordered(Child(group, "plugins"), "plugin").Select(ReadOption).Take(500).ToList());

    private static FomodOption ReadOption(XElement plugin)
    {
        var descriptor = Child(plugin, "typeDescriptor");
        var defaultType = FomodOptionType.Optional;
        var patterns = new List<FomodTypePattern>();
        if (Child(descriptor, "type") is { } plain)
        {
            defaultType = TypeOf(Attr(plain, "name"));
        }
        else if (Child(descriptor, "dependencyType") is { } dependent)
        {
            defaultType = TypeOf(Attr(Child(dependent, "defaultType"), "name"));
            patterns.AddRange(Children(Child(dependent, "patterns"), "pattern").Take(MaxItems)
                .Select(p => new FomodTypePattern(Condition(Child(p, "dependencies")) ?? new FomodAll(true, []), TypeOf(Attr(Child(p, "type"), "name")))));
        }

        return new FomodOption(
            Attr(plugin, "name") ?? "Option",
            (Text(Child(plugin, "description")) ?? "").Trim(),
            Attr(Child(plugin, "image"), "path"),
            Files(Child(plugin, "files")),
            Children(Child(plugin, "conditionFlags"), "flag").Take(MaxItems)
                .Select(f => new KeyValuePair<string, string>(Attr(f, "name") ?? "", f.Value.Trim())).Where(f => f.Key.Length > 0).ToList(),
            defaultType,
            patterns);
    }

    private static FomodOptionType TypeOf(string? name) => Enum.TryParse<FomodOptionType>(name, true, out var type) ? type : FomodOptionType.Optional;

    private static List<FomodFile> Files(XElement? files)
    {
        if (files is null)
        {
            return [];
        }

        return files.Elements().Where(e => e.Name.LocalName is "file" or "folder").Take(MaxItems).Select(e => new FomodFile(
            Attr(e, "source") ?? "",
            e.Attribute("destination")?.Value,
            e.Name.LocalName == "folder",
            int.TryParse(Attr(e, "priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority) ? priority : 0,
            Bool(Attr(e, "alwaysInstall")),
            Bool(Attr(e, "installIfUsable")))).ToList();
    }

    private static bool Bool(string? value) => value is not null && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");

    /// <summary>A dependencies element: its operator (And unless it says Or) over its parts.</summary>
    private static FomodCondition? Condition(XElement? dependencies) => dependencies is null ? null : Composite(dependencies, false);

    private static FomodCondition Composite(XElement element, bool visible)
    {
        // "visible" holds the parts directly (or one dependencies element); dependencies has an operator.
        var and = visible || !string.Equals(Attr(element, "operator"), "Or", StringComparison.OrdinalIgnoreCase);
        var parts = new List<FomodCondition>();
        foreach (var e in element.Elements().Take(MaxItems))
        {
            switch (e.Name.LocalName)
            {
                case "flagDependency":
                    parts.Add(new FomodFlagIs(Attr(e, "flag") ?? "", Attr(e, "value") ?? ""));
                    break;
                case "fileDependency":
                    parts.Add(new FomodFileIs(Attr(e, "file") ?? "", Attr(e, "state") ?? "Active"));
                    break;
                case "dependencies":
                    parts.Add(Composite(e, false));
                    break;
                default:
                    parts.Add(new FomodVersionCheck()); // gameDependency, fommDependency, foseDependency, …
                    break;
            }
        }

        return new FomodAll(and, parts);
    }

    /// <summary>The named children in the order the installer asks for: Explicit as written, else by name (Ascending is the default).</summary>
    private static IEnumerable<XElement> Ordered(XElement? parent, string name)
    {
        var items = Children(parent, name).ToList();
        return Attr(parent, "order") switch
        {
            "Explicit" => items,
            "Descending" => items.OrderByDescending(e => Attr(e, "name") ?? "", StringComparer.OrdinalIgnoreCase),
            _ => items.OrderBy(e => Attr(e, "name") ?? "", StringComparer.OrdinalIgnoreCase),
        };
    }

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static IEnumerable<XElement> Children(XElement? parent, string name) => parent?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    private static string? Attr(XElement? element, string name) => element?.Attribute(name)?.Value;

    private static string? Text(XElement? element) => element?.Value;
}

/// <summary>
/// A run through a FOMOD installer: which steps show (by the flags earlier choices set), which options each group has
/// chosen, and finally which archive files go where.
/// </summary>
public sealed class FomodSession
{
    private readonly Dictionary<(int Step, int Group), HashSet<int>> _chosen = [];
    private readonly Func<string, string> _fileState;

    public FomodSession(FomodConfig config, Func<string, string>? fileState = null)
    {
        Config = config;
        _fileState = fileState ?? (_ => "Missing");
    }

    public FomodConfig Config { get; }

    /// <summary>The flags set by the chosen options of the visible steps before this one (all of them for Config.Steps.Count).</summary>
    public FomodContext ContextBefore(int step)
    {
        var flags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var s = 0; s < Math.Min(step, Config.Steps.Count); s++)
        {
            if (!IsVisible(s, flags))
            {
                continue;
            }

            for (var g = 0; g < Config.Steps[s].Groups.Count; g++)
            {
                foreach (var o in Chosen(s, g).Order())
                {
                    foreach (var (flag, value) in Config.Steps[s].Groups[g].Options[o].Flags)
                    {
                        flags[flag] = value;
                    }
                }
            }
        }

        return new FomodContext(flags, _fileState);
    }

    private bool IsVisible(int step, IReadOnlyDictionary<string, string> flags) =>
        Config.Steps[step].Visible?.Holds(new FomodContext(flags, _fileState)) ?? true;

    /// <summary>The steps shown, in order (a step's visibility depends on the choices before it).</summary>
    public IReadOnlyList<int> VisibleSteps() =>
        Enumerable.Range(0, Config.Steps.Count).Where(s => IsVisible(s, ContextBefore(s).Flags)).ToList();

    public IReadOnlySet<int> Chosen(int step, int group) => _chosen.TryGetValue((step, group), out var set) ? set : new HashSet<int>();

    public FomodOptionType TypeOf(int step, int group, int option) =>
        Config.Steps[step].Groups[group].Options[option].TypeIn(ContextBefore(step));

    /// <summary>Whether the user can change this option (required, not usable and select-all options are fixed).</summary>
    public bool CanChange(int step, int group, int option)
    {
        var type = TypeOf(step, group, option);
        return type is not (FomodOptionType.Required or FomodOptionType.NotUsable) && Config.Steps[step].Groups[group].Type != FomodGroupType.SelectAll;
    }

    /// <summary>
    /// Fills in each group of a step that has no choice yet, as the installer suggests: required and recommended options
    /// on; for a group that needs exactly one (or at least one), the first usable option when none is recommended.
    /// </summary>
    public void UseDefaults(int step)
    {
        var groups = Config.Steps[step].Groups;
        for (var g = 0; g < groups.Count; g++)
        {
            if (_chosen.ContainsKey((step, g)))
            {
                continue;
            }

            var group = groups[g];
            var types = group.Options.Select((_, o) => TypeOf(step, g, o)).ToList();
            var set = new HashSet<int>();
            for (var o = 0; o < group.Options.Count; o++)
            {
                if (group.Type == FomodGroupType.SelectAll ? types[o] != FomodOptionType.NotUsable : types[o] is FomodOptionType.Required or FomodOptionType.Recommended)
                {
                    set.Add(o);
                }
            }

            if (group.Type is FomodGroupType.SelectExactlyOne or FomodGroupType.SelectAtMostOne && set.Count > 1)
            {
                set = [set.Min()];
            }

            if (set.Count == 0 && group.Type is FomodGroupType.SelectExactlyOne or FomodGroupType.SelectAtLeastOne)
            {
                var first = types.FindIndex(t => t != FomodOptionType.NotUsable);
                if (first >= 0)
                {
                    set.Add(first);
                }
            }

            _chosen[(step, g)] = set;
        }
    }

    /// <summary>Turns an option on or off, keeping the group's rule (choosing one of a pick-one group clears the others).</summary>
    public void Choose(int step, int group, int option, bool on)
    {
        if (!CanChange(step, group, option))
        {
            return;
        }

        var type = Config.Steps[step].Groups[group].Type;
        if (!_chosen.TryGetValue((step, group), out var set))
        {
            _chosen[(step, group)] = set = [];
        }

        if (on)
        {
            if (type is FomodGroupType.SelectExactlyOne or FomodGroupType.SelectAtMostOne)
            {
                set.RemoveWhere(o => CanChange(step, group, o));
            }

            set.Add(option);
        }
        else if (type != FomodGroupType.SelectExactlyOne)
        {
            set.Remove(option);
        }
    }

    /// <summary>Why the step can't be finished yet (a group needs a choice), or null.</summary>
    public string? Problem(int step)
    {
        var groups = Config.Steps[step].Groups;
        for (var g = 0; g < groups.Count; g++)
        {
            var count = Chosen(step, g).Count;
            var usable = groups[g].Options.Where((_, o) => TypeOf(step, g, o) != FomodOptionType.NotUsable).Any();
            switch (groups[g].Type)
            {
                case FomodGroupType.SelectExactlyOne when count != 1 && usable:
                    return $"Choose one option in \"{groups[g].Name}\".";
                case FomodGroupType.SelectAtLeastOne when count == 0 && usable:
                    return $"Choose at least one option in \"{groups[g].Name}\".";
                case FomodGroupType.SelectAtMostOne when count > 1:
                    return $"Choose at most one option in \"{groups[g].Name}\".";
            }
        }

        return null;
    }

    /// <summary>The choices made in the visible steps, by name.</summary>
    public FomodChoices Choices() => new(VisibleSteps().Select(s => new FomodStepChoice(Config.Steps[s].Name,
        Config.Steps[s].Groups.Select((group, g) => new FomodGroupChoice(group.Name, Chosen(s, g).Order().Select(o => group.Options[o].Name).ToList())).ToList())).ToList());

    /// <summary>
    /// Replays recorded choices by name, step by step (so later steps show as they did); a group the record doesn't
    /// mention gets its defaults. Returns the names that no longer match anything.
    /// </summary>
    public IReadOnlyList<string> Apply(FomodChoices choices)
    {
        var unmatched = new List<string>();
        _chosen.Clear();
        for (var s = 0; s < Config.Steps.Count; s++)
        {
            if (!IsVisible(s, ContextBefore(s).Flags))
            {
                continue;
            }

            var recorded = choices.Steps.FirstOrDefault(c => c.Step == Config.Steps[s].Name);
            for (var g = 0; g < Config.Steps[s].Groups.Count; g++)
            {
                var group = Config.Steps[s].Groups[g];
                if (recorded?.Groups.FirstOrDefault(c => c.Group == group.Name) is not { } wanted)
                {
                    continue;
                }

                var set = new HashSet<int>();
                foreach (var name in wanted.Options)
                {
                    var o = group.Options.ToList().FindIndex(x => x.Name == name);
                    if (o < 0)
                    {
                        unmatched.Add($"{Config.Steps[s].Name} / {group.Name} / {name}");
                    }
                    else
                    {
                        set.Add(o);
                    }
                }

                _chosen[(s, g)] = set;
            }

            UseDefaults(s);
        }

        return unmatched;
    }

    /// <summary>
    /// Where each chosen file goes: archive path (relative to the installer's folder, as listed) to destination path. Files
    /// are taken from required files, the chosen options of visible steps (and options marked to install always or when
    /// usable), then conditional installs by the final flags; when two land on the same path the higher priority (else the
    /// later) wins. Paths the installer names that aren't in the archive are listed in Missing.
    /// </summary>
    public FomodResult Resolve(IReadOnlyList<string> archiveFiles)
    {
        var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in archiveFiles)
        {
            byKey.TryAdd(f.Replace('\\', '/'), f);
        }

        var items = new List<FomodFile>(Config.RequiredFiles);
        foreach (var s in VisibleSteps())
        {
            var context = ContextBefore(s);
            for (var g = 0; g < Config.Steps[s].Groups.Count; g++)
            {
                var chosen = Chosen(s, g);
                for (var o = 0; o < Config.Steps[s].Groups[g].Options.Count; o++)
                {
                    var option = Config.Steps[s].Groups[g].Options[o];
                    var usable = option.TypeIn(context) != FomodOptionType.NotUsable;
                    items.AddRange(chosen.Contains(o) ? option.Files : option.Files.Where(f => f.AlwaysInstall || (f.InstallIfUsable && usable)));
                }
            }
        }

        var final = ContextBefore(Config.Steps.Count);
        foreach (var conditional in Config.ConditionalInstalls)
        {
            if (conditional.Condition.Holds(final))
            {
                items.AddRange(conditional.Files);
            }
        }

        var placed = new Dictionary<string, (string Source, string Target, int Priority)>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        foreach (var item in items.Select((f, i) => (File: f, Order: i)).OrderBy(x => x.File.Priority).ThenBy(x => x.Order).Select(x => x.File))
        {
            var source = Clean(item.Source);
            if (source is null)
            {
                missing.Add(item.Source);
                continue;
            }

            var destination = item.Destination is null ? source : Clean(item.Destination) ?? "";
            if (item.IsFolder)
            {
                var prefix = source.Length == 0 ? "" : source + "/";
                var any = false;
                foreach (var (key, actual) in byKey)
                {
                    if (prefix.Length == 0 || key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var rest = key[prefix.Length..];
                        if (prefix.Length == 0 && rest.StartsWith("fomod/", StringComparison.OrdinalIgnoreCase))
                        {
                            continue; // the installer's own files
                        }

                        var target = destination.Length == 0 ? rest : destination + "/" + rest;
                        placed[target] = (actual, target, item.Priority);
                        any = true;
                    }
                }

                if (!any)
                {
                    missing.Add(item.Source);
                }
            }
            else if (byKey.TryGetValue(source, out var actual))
            {
                var target = destination.Length == 0 ? source[(source.LastIndexOf('/') + 1)..] : destination;
                placed[target] = (actual, target, item.Priority);
            }
            else
            {
                missing.Add(item.Source);
            }
        }

        return new FomodResult(placed.Values.Select(p => new FomodPlacement(p.Source, p.Target)).OrderBy(p => p.Target, StringComparer.OrdinalIgnoreCase).ToList(), missing);
    }

    /// <summary>A path inside the archive with '/' and no leading or trailing slashes; null if it leaves the archive.</summary>
    public static string? Clean(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        return parts.Any(p => p == ".." || p.Contains(':', StringComparison.Ordinal)) ? null : string.Join('/', parts);
    }
}

public sealed record FomodPlacement(string Source, string Target);

public sealed record FomodResult(IReadOnlyList<FomodPlacement> Files, IReadOnlyList<string> Missing);
