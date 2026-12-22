namespace Happy.Platform;

// Installation location is only a display/filter hint. It never implies which
// account ran an app and is never used as a routing identity.
internal sealed partial record AppScope(string Id, string Name)
{
    public static readonly AppScope All = new("all", "All");
    public static readonly AppScope Global = new("global", "Global");
    public static readonly AppScope Unknown = new("unknown", "Unknown");

    public bool Includes(AppScope scope) =>
        this == All || this == scope || (this == Global && scope == Unknown);

    static readonly Lazy<Locations> machine = new(Discover);
    public static IReadOnlyList<AppScope> Options => machine.Value.Options;

    public static AppScope For(string? path) => machine.Value.Find(path);

    internal static IEnumerable<(string Root, AppScope User)> Profiles => machine.Value.Profiles;

    internal sealed class Locations
    {
        readonly (string Prefix, AppScope Scope)[] roots;
        internal readonly (string Root, AppScope User)[] Profiles;
        internal readonly IReadOnlyList<AppScope> Options;

        internal Locations(
            IEnumerable<string> common,
            IEnumerable<(string Root, AppScope User)> users
        )
        {
            var map = new Dictionary<string, AppScope>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, scope) in common.Select(p => (p, Global)).Concat(users))
            {
                if (Normalize(path) is not string root || root.Length <= 3)
                    continue;
                root = root.TrimEnd('\\');
                map[root] =
                    map.TryGetValue(root, out var other) && other != scope ? Unknown : scope;
            }
            roots = map.OrderByDescending(pair => pair.Key.Length)
                .Select(pair => (pair.Key + "\\", pair.Value))
                .ToArray();
            Profiles = map.Where(pair => pair.Value != Global && pair.Value != Unknown)
                .Select(pair => (pair.Key, pair.Value))
                .ToArray();
            Options =
            [
                All,
                Global,
                Unknown,
                .. Profiles
                    .Select(p => p.User)
                    .Distinct()
                    .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(p => p.Id, StringComparer.Ordinal),
            ];
        }

        static string? Normalize(string? value)
        {
            if (
                value is not { Length: >= 3 }
                || !char.IsAsciiLetter(value[0])
                || value[1] != ':'
                || value[2] is not ('\\' or '/')
                || value.AsSpan(2).IndexOfAny(":*?\"<>|\0") >= 0
            )
                return null;
            try
            {
                return Path.GetFullPath(value);
            }
            catch (Exception ex)
                when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return null;
            }
        }

        internal AppScope Find(string? path)
        {
            if (Normalize(path) is string file)
                foreach (var (prefix, scope) in roots)
                    if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return scope;
            return Unknown;
        }
    }
}
