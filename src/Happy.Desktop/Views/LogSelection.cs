namespace Happy.Desktop;

public partial class Shell
{
    readonly LogSelection logSelection = new();

    // A series holds observations that differ only in time. Order is relative
    // to the original snapshot, so simultaneous events keep their arrival order
    // even when a drag adds older rows at one end and drops newer ones at the other.
    sealed class LogSeries
    {
        public readonly LinkedList<(long Order, TrafficEntry Entry)> Events = new();
        public long Order => Events.First!.Value.Order;
        public TrafficEntry Latest => Events.First!.Value.Entry;
        public int SearchVersion;
        public bool Matches;
    }

    sealed class LogSelection
    {
        static readonly IComparer<LogSeries> NewestFirst = Comparer<LogSeries>.Create(
            (a, b) => b.Order.CompareTo(a.Order)
        );

        readonly Dictionary<TrafficEntry, LogSeries> series = [];
        readonly Dictionary<string, Dictionary<LogProcess, SortedSet<LogSeries>>> apps = new(
            StringComparer.OrdinalIgnoreCase
        );
        TrafficEntry[] previous = [];
        long newest,
            oldest;
        (string Query, RouteSnapshot? Routes, bool Russian) search;
        int searchVersion;

        public int AppCount => apps.Count - (apps.ContainsKey("") ? 1 : 0);

        public void Update(TrafficEntry[] entries)
        {
            if (ReferenceEquals(previous, entries))
                return;
            var overlap = LogOverlap.Find(previous, entries);
            if (overlap.Count == 0)
            {
                // Includes late arrivals in the middle and re-evaluated rules.
                apps.Clear();
                series.Clear();
                newest = oldest = 0;
            }
            else
            {
                for (int i = 0; i < overlap.Previous; i++)
                    Remove(previous[i], front: true);
                for (int i = previous.Length - 1; i >= overlap.Previous + overlap.Count; i--)
                    Remove(previous[i], front: false);
            }
            for (int i = overlap.Current - 1; i >= 0; i--)
                Add(entries[i], front: true);
            for (int i = overlap.Current + overlap.Count; i < entries.Length; i++)
                Add(entries[i], front: false);
            previous = entries;
        }

        static LogProcess Process(TrafficIdentity app) =>
            app.Path.Length == 0 ? default : new(app.Pid, app.Started);

        void Add(TrafficEntry entry, bool front)
        {
            var key = entry with { Seen = default };
            if (!series.TryGetValue(key, out var group))
                series.Add(key, group = new());
            if (!apps.TryGetValue(entry.App.Path, out var processes))
                apps.Add(entry.App.Path, processes = []);
            var pid = Process(entry.App);
            if (!processes.TryGetValue(pid, out var page))
                processes.Add(pid, page = new(NewestFirst));

            // Never change the sorting key while the series is in the set.
            if (front)
            {
                if (group.Events.Count != 0)
                    page.Remove(group);
                group.Events.AddFirst((++newest, entry));
            }
            else
                group.Events.AddLast((--oldest, entry));
            if (front || group.Events.Count == 1)
                page.Add(group);
        }

        void Remove(TrafficEntry entry, bool front)
        {
            var key = entry with { Seen = default };
            var group = series[key];
            var processes = apps[entry.App.Path];
            var pid = Process(entry.App);
            var page = processes[pid];
            if (front || group.Events.Count == 1)
                page.Remove(group);
            if (front)
                group.Events.RemoveFirst();
            else
                group.Events.RemoveLast();
            if (group.Events.Count != 0)
            {
                if (front)
                    page.Add(group);
                return;
            }
            series.Remove(key);
            if (page.Count == 0)
                processes.Remove(pid);
            if (processes.Count == 0)
                apps.Remove(entry.App.Path);
        }

        // Include one extra group to decide whether to show "Show older".
        // Search still examines the full selection, before applying page limits.
        public IEnumerable<LogBatch> Pages(Shell shell, string query)
        {
            // Search text depends on evidence, presentation and policy, never
            // on the event's timestamp. Test each series once per filter.
            var filter = (query, shell.logRoutes, Ru);
            if (filter != search)
            {
                search = filter;
                searchVersion++;
            }
            var visible = new List<LogSeries>();
            foreach (var (path, processes) in apps)
            {
                shell.logGroups.TryGetValue(path, out var row);
                foreach (var (pid, page) in processes)
                {
                    int remaining = (row?.PageLimit(pid) ?? FirstLogPage) + 1;
                    foreach (var group in page)
                    {
                        if (query.Length != 0)
                        {
                            if (group.SearchVersion != searchVersion)
                            {
                                group.Matches = shell.LogMatches(group.Latest, query);
                                group.SearchVersion = searchVersion;
                            }
                            if (!group.Matches)
                                continue;
                        }
                        visible.Add(group);
                        if (--remaining == 0)
                            break;
                    }
                }
            }
            visible.Sort(NewestFirst);
            return visible.Select(LogBatch.From);
        }
    }
}
