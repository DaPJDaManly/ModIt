using System.Globalization;
using System.Numerics;

namespace ModIt.Game.Minecraft;

/// <summary>
/// Maven's version ordering and version ranges, as NeoForge and Forge use them to check mod versions (FML reads
/// versionRange with maven-artifact's VersionRange and compares with ComparableVersion). A faithful port of
/// ComparableVersion (maven-artifact 3.8): items split at '.', '-' and digit/letter changes; '-' and letter/digit
/// changes open a sub-list; trailing "null" items (0, "", "final", "ga", "release") are dropped; qualifiers order
/// alpha &lt; beta &lt; milestone &lt; rc &lt; snapshot &lt; release &lt; sp &lt; anything else (alphabetically).
/// </summary>
public static class MavenVersion
{
    private interface IItem
    {
        int CompareTo(IItem? other);

        bool IsNull { get; }
    }

    private sealed class IntItem(BigInteger value) : IItem
    {
        public BigInteger Value { get; } = value;

        public bool IsNull => Value.IsZero;

        public int CompareTo(IItem? other) => other switch
        {
            null => Value.IsZero ? 0 : 1, // 1.0 == 1, 1.1 > 1
            IntItem i => Value.CompareTo(i.Value),
            StringItem => 1, // 1.1 > 1-sp
            _ => 1, // 1.1 > 1-1
        };
    }

    private sealed class StringItem : IItem
    {
        private static readonly string[] Qualifiers = ["alpha", "beta", "milestone", "rc", "snapshot", "", "sp"];
        private static readonly string ReleaseIndex = Array.IndexOf(Qualifiers, "").ToString(CultureInfo.InvariantCulture);

        public StringItem(string value, bool followedByDigit)
        {
            if (followedByDigit && value.Length == 1)
            {
                value = value[0] switch { 'a' => "alpha", 'b' => "beta", 'm' => "milestone", _ => value };
            }

            Value = value switch { "ga" or "final" or "release" => "", "cr" => "rc", _ => value };
        }

        public string Value { get; }

        public bool IsNull => Value.Length == 0;

        /// <summary>Known qualifiers sort by their position; others after all of them, alphabetically.</summary>
        private static string Comparable(string q)
        {
            var i = Array.IndexOf(Qualifiers, q);
            return i == -1 ? Qualifiers.Length + "-" + q : i.ToString(CultureInfo.InvariantCulture);
        }

        public int CompareTo(IItem? other) => other switch
        {
            null => string.CompareOrdinal(Comparable(Value), ReleaseIndex), // 1-rc < 1, 1-ga == 1
            IntItem => -1, // 1.any < 1.1
            StringItem s => string.CompareOrdinal(Comparable(Value), Comparable(s.Value)),
            _ => -1, // 1.any < 1-1
        };
    }

    private sealed class ListItem : List<IItem>, IItem
    {
        public bool IsNull => Count == 0;

        public void Normalize()
        {
            for (var i = Count - 1; i >= 0; i--)
            {
                if (this[i].IsNull)
                {
                    RemoveAt(i); // trailing 0, "", empty list
                }
                else if (this[i] is not ListItem)
                {
                    break;
                }
            }
        }

        public int CompareTo(IItem? other)
        {
            switch (other)
            {
                case null:
                    return Count == 0 ? 0 : this[0].CompareTo(null); // 1-0 == 1, 1-1 > 1
                case IntItem:
                    return -1; // 1-1 < 1.0.x
                case StringItem:
                    return 1; // 1-1 > 1-sp
                case ListItem list:
                    for (var i = 0; i < Math.Max(Count, list.Count); i++)
                    {
                        var l = i < Count ? this[i] : null;
                        var r = i < list.Count ? list[i] : null;
                        var result = l is null ? (r is null ? 0 : -1 * r.CompareTo(l)) : l.CompareTo(r);
                        if (result != 0)
                        {
                            return result;
                        }
                    }

                    return 0;
                default:
                    return 0;
            }
        }
    }

    private static ListItem Parse(string version)
    {
        version = version.ToLowerInvariant();
        var root = new ListItem();
        var list = root;
        var stack = new Stack<ListItem>();
        stack.Push(list);
        var isDigit = false;
        var start = 0;

        static IItem Item(bool digit, string buf) =>
            digit ? new IntItem(BigInteger.Parse(buf.TrimStart('0') is { Length: > 0 } t ? t : "0", CultureInfo.InvariantCulture)) : new StringItem(buf, false);

        for (var i = 0; i < version.Length; i++)
        {
            var c = version[i];
            if (c == '.')
            {
                list.Add(i == start ? new IntItem(0) : Item(isDigit, version[start..i]));
                start = i + 1;
            }
            else if (c == '-')
            {
                list.Add(i == start ? new IntItem(0) : Item(isDigit, version[start..i]));
                start = i + 1;
                var sub = new ListItem();
                list.Add(sub);
                list = sub;
                stack.Push(list);
            }
            else if (char.IsAsciiDigit(c))
            {
                if (!isDigit && i > start)
                {
                    list.Add(new StringItem(version[start..i], true)); // "1.0.0.X1" < "1.0.0-X2"
                    start = i;
                    var sub = new ListItem();
                    list.Add(sub);
                    list = sub;
                    stack.Push(list);
                }

                isDigit = true;
            }
            else
            {
                if (isDigit && i > start)
                {
                    list.Add(Item(true, version[start..i]));
                    start = i;
                    var sub = new ListItem();
                    list.Add(sub);
                    list = sub;
                    stack.Push(list);
                }

                isDigit = false;
            }
        }

        if (version.Length > start)
        {
            list.Add(Item(isDigit, version[start..]));
        }

        while (stack.Count > 0)
        {
            stack.Pop().Normalize();
        }

        return root;
    }

    public static int Compare(string a, string b) => Math.Sign(Parse(a).CompareTo(Parse(b)));

    /// <summary>
    /// Maven's VersionRange.containsVersion: "[1.0,2.0)", "[1.0]", "(,1.0]", "[1.0,)", several joined by ","; a bare
    /// version is only a recommendation and matches everything. Null when the range can't be read.
    /// </summary>
    public static bool? InRange(string version, string range)
    {
        var spec = range.Trim();
        if (spec.Length == 0 || (spec[0] != '[' && spec[0] != '('))
        {
            return true;
        }

        var any = false;
        while (spec.Length > 0)
        {
            if (spec[0] != '[' && spec[0] != '(')
            {
                return null;
            }

            var close = spec.IndexOfAny([']', ')']);
            if (close < 0)
            {
                return null;
            }

            var inner = spec[1..close];
            var lowerInclusive = spec[0] == '[';
            var upperInclusive = spec[close] == ']';
            var comma = inner.IndexOf(',', StringComparison.Ordinal);
            bool contains;
            if (comma < 0)
            {
                if (!lowerInclusive || !upperInclusive)
                {
                    return null; // a single version must be written "[1.0]"
                }

                contains = Compare(version, inner.Trim()) == 0;
            }
            else
            {
                var lower = inner[..comma].Trim();
                var upper = inner[(comma + 1)..].Trim();
                var okLower = lower.Length == 0 || (lowerInclusive ? Compare(version, lower) >= 0 : Compare(version, lower) > 0);
                var okUpper = upper.Length == 0 || (upperInclusive ? Compare(version, upper) <= 0 : Compare(version, upper) < 0);
                contains = okLower && okUpper;
            }

            any |= contains;
            spec = spec[(close + 1)..].TrimStart();
            if (spec.StartsWith(','))
            {
                spec = spec[1..].TrimStart();
            }
        }

        return any;
    }
}

/// <summary>
/// Fabric Loader's versions and version predicates (SemanticVersionImpl and VersionPredicateParser): "1.2.3-pre.1+build"
/// with any number of numeric components (missing ones count as 0), pre-releases before the release, build data
/// ignored; anything else is a plain string version compared as text. Predicates: "*", "=", "&gt;=", "&lt;=", "&gt;",
/// "&lt;", "~1.2" (&gt;= 1.2, &lt; 1.3), "^1.2" (&gt;= 1.2, &lt; 2), "1.2.x" (&gt;= 1.2, &lt; 1.3); several separated by
/// spaces must all hold; alternatives (a JSON array) are joined with "||".
/// </summary>
public static class FabricVersion
{
    private sealed record Semantic(long[] Components, string? Pre);

    private static Semantic? Parse(string version)
    {
        var s = version.Trim();
        var plus = s.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            s = s[..plus];
        }

        string? pre = null;
        var dash = s.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            s = s[..dash];
            if (pre.Length == 0 || pre.Split('.').Any(p => p.Length == 0 || !p.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
            {
                return null;
            }
        }

        var parts = s.Split('.');
        var numbers = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !parts[i].All(char.IsAsciiDigit) || !long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new Semantic(numbers, pre);
    }

    public static int Compare(string a, string b)
    {
        var (sa, sb) = (Parse(a), Parse(b));
        if (sa is null || sb is null)
        {
            return Math.Sign(string.CompareOrdinal(a, b)); // string versions compare as text
        }

        for (var i = 0; i < Math.Max(sa.Components.Length, sb.Components.Length); i++)
        {
            var c = (i < sa.Components.Length ? sa.Components[i] : 0).CompareTo(i < sb.Components.Length ? sb.Components[i] : 0);
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }

        if (sa.Pre is null || sb.Pre is null)
        {
            return sa.Pre is null ? (sb.Pre is null ? 0 : 1) : -1; // a release is newer than its pre-releases
        }

        var pa = sa.Pre.Split('.');
        var pb = sb.Pre.Split('.');
        for (var i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            var na = long.TryParse(pa[i], NumberStyles.None, CultureInfo.InvariantCulture, out var va);
            var nb = long.TryParse(pb[i], NumberStyles.None, CultureInfo.InvariantCulture, out var vb);
            var c = (na, nb) switch
            {
                (true, true) => va.CompareTo(vb),
                (true, false) => -1, // numeric identifiers sort before text ones
                (false, true) => 1,
                _ => string.CompareOrdinal(pa[i], pb[i]),
            };
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }

        return pa.Length.CompareTo(pb.Length);
    }

    /// <summary>Whether <paramref name="version"/> meets a Fabric/Quilt predicate; null when it can't be read.</summary>
    public static bool? Satisfies(string version, string predicate)
    {
        bool? result = false;
        foreach (var alternative in predicate.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var all = true;
            foreach (var part in alternative.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var one = Single(version, part);
                if (one is null)
                {
                    return null;
                }

                all &= one.Value;
            }

            if (all)
            {
                return true;
            }
        }

        return result;
    }

    private static bool? Single(string version, string p)
    {
        if (p is "*")
        {
            return true;
        }

        var op = new[] { ">=", "<=", ">", "<", "=", "~", "^" }.FirstOrDefault(o => p.StartsWith(o, StringComparison.Ordinal)) ?? "";
        var target = p[op.Length..].Trim();
        if (target.Length == 0)
        {
            return null;
        }

        // "1.21.x" / "1.x" / "1.21.*": the versions starting with that prefix.
        var parts = target.Split('+')[0].Split('.');
        var wild = Array.FindIndex(parts, x => x is "x" or "X" or "*");
        if (wild >= 0)
        {
            if (op is not ("" or "="))
            {
                return null;
            }

            if (wild == 0)
            {
                return true;
            }

            var lower = string.Join('.', parts.Take(wild));
            if (Parse(lower) is not { } lowerVersion)
            {
                return null;
            }

            var upperParts = lowerVersion.Components.ToArray();
            upperParts[^1]++;
            return Compare(version, lower) >= 0 && Compare(version, string.Join('.', upperParts)) < 0;
        }

        var c = Compare(version, target);
        switch (op)
        {
            case ">=": return c >= 0;
            case "<=": return c <= 0;
            case ">": return c > 0;
            case "<": return c < 0;
            case "" or "=": return c == 0;
        }

        if (Parse(target) is not { } t)
        {
            return null;
        }

        var major = t.Components[0];
        var minor = t.Components.Length > 1 ? t.Components[1] : 0;
        var upper = op == "~" ? $"{major}.{minor + 1}" : $"{major + 1}";
        return c >= 0 && Compare(version, upper) < 0;
    }
}
