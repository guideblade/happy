namespace Happy.Desktop;

// An observation can precede the local Apply reply, or come from a different
// editor entirely. Ignore duplicate announcements and missing legacy evidence.
internal sealed class ObservedRevisions
{
    string last = "";

    internal bool Observe(string revision)
    {
        if (revision == "" || revision == last)
            return false;
        bool boundary = last.Length != 0;
        last = revision;
        return boundary;
    }

    internal bool Commit(string previous, string target)
    {
        if (last == "")
            last = previous;
        return Observe(target);
    }
}

internal readonly record struct LogLevel(
    DateTimeOffset Time,
    int Count,
    int Total,
    int Direct,
    int Blocked
);

// Owned by the Logs page. All time comes from its caller so pausing, reviewing
// rules and repainting never advance the observation clock on their own.
internal sealed class LogHistory
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    static readonly TimeSpan Horizon = TimeSpan.FromHours(24);
    static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    // A decision contributes to exactly two adjacent time blocks. Keep records
    // ordered within each block so late batches only invalidate local counts.
    sealed class Observations : List<TrafficEntry>
    {
        public bool Reviewed;
    }

    readonly SortedDictionary<long, Observations> blocks = [];
    readonly Dictionary<long, List<LogLevel>> steps = [];
    IReadOnlyList<LogLevel>? activity;

    readonly LinkedList<(DateTimeOffset Start, DateTimeOffset Until)> released = new();
    readonly List<DateTimeOffset> landmarks = [];
    readonly List<LogAppUpdate> updates = [];
    DateTimeOffset? protectedStart;
    internal TimeSpan? Retention { get; set; } = TimeSpan.FromHours(1);
    internal IReadOnlyList<DateTimeOffset> Landmarks => landmarks;
    internal IReadOnlyList<LogAppUpdate> Updates => updates;
    internal int Count { get; private set; }
    internal DateTimeOffset? Marker { get; private set; }
    internal DateTimeOffset? SecondMarker { get; private set; }
    internal (DateTimeOffset From, DateTimeOffset To)? Period =>
        Marker is { } anchor && SecondMarker is { } tip
            ? anchor <= tip
                ? (anchor, tip)
                : (tip, anchor)
            : null;
    internal DateTimeOffset? PausedAt { get; set; }

    internal DateTimeOffset? ArchiveCutoff(DateTimeOffset now) => Cutoff(now, now);

    DateTimeOffset? Cutoff(DateTimeOffset now, DateTimeOffset end)
    {
        while (released.First is { } first && first.Value.Until <= now)
            released.RemoveFirst();
        if (Retention is not { } retention)
            return null;
        // Manual pause freezes only the view. Cleanup still uses wall time.
        var oldest = end - retention;
        if (protectedStart is { } pinned && pinned < oldest)
            oldest = pinned;
        if (released.First is { } head && head.Value.Start < oldest)
            oldest = head.Value.Start;
        return oldest;
    }

    internal DateTimeOffset Oldest(DateTimeOffset now)
    {
        var limit = (PausedAt ?? now) - Horizon;
        var cutoff = Cutoff(now, PausedAt ?? now);
        var oldest = cutoff is { } start && start > limit ? start : limit;
        // The marker must remain reachable without moving the disk protection.
        if (Marker < oldest)
            Marker = oldest;
        if (SecondMarker < oldest)
            SecondMarker = oldest;
        return oldest;
    }

    internal void Select(DateTimeOffset? marker, DateTimeOffset now, DateTimeOffset? second = null)
    {
        var oldest = Oldest(now);
        var latest = PausedAt ?? now;
        DateTimeOffset Clamp(DateTimeOffset t) =>
            t < oldest ? oldest
            : t > latest ? latest
            : t;
        Marker = marker is { } anchor ? Clamp(anchor) : null;
        SecondMarker = Marker != null && second is { } tip ? Clamp(tip) : null;
        DateTimeOffset? next = null;
        if ((Period?.From ?? Marker) is { } time)
        {
            // Repeated clicks on the left edge cannot recover already-pruned data.
            next = time - Grace < oldest ? oldest : time - Grace;
        }

        // A shorter retention setting can make a currently redundant hold relevant.
        if (protectedStart is { } start && (next == null || start < next))
        {
            // Every protection extends forward. A later release starting earlier
            // subsumes shorter holds, but must not renew the older prefix.
            while (released.Last is { } tail && tail.Value.Start >= start)
                released.RemoveLast();
            released.AddLast((start, now + Grace));
        }
        protectedStart = next;
    }

    internal void AppUpdated(LogAppUpdate update)
    {
        if (!updates.Contains(update))
            updates.Add(update);
    }

    internal void Applied(DateTimeOffset at)
    {
        int index = landmarks.BinarySearch(at);
        if (index >= 0)
            return;
        landmarks.Insert(~index, at);
        Invalidate(Block(at));
    }

    int LastApplied(DateTimeOffset time)
    {
        int index = landmarks.BinarySearch(time);
        return index >= 0 ? index : ~index - 1;
    }

    internal void Clear(DateTimeOffset? releaseAt = null)
    {
        blocks.Clear();
        steps.Clear();
        activity = null;
        if (releaseAt is { } now)
            Select(null, now);
        else
            released.Clear();
        landmarks.Clear();
        updates.Clear();
        Marker = SecondMarker = protectedStart = null;
        Count = 0;
    }

    static long Block(DateTimeOffset time) => time.UtcTicks / Window.Ticks;

    // Lower or upper bound of all observations sharing this timestamp.
    static int Bound(Observations items, DateTimeOffset time, bool upper)
    {
        int lo = 0,
            hi = items.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            var seen = items[mid].Seen;
            if (seen < time || (upper && seen == time))
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    void Invalidate(long block)
    {
        steps.Remove(block);
        steps.Remove(block + 1);
        activity = null;
    }

    internal bool Update(DateTimeOffset now, TrafficEntry[] batch)
    {
        var oldest = Oldest(now);
        bool prunedUpdates =
            updates.Count != 0 && updates.RemoveAll(update => update.At < oldest) > 0;
        var cutoff = oldest - Window;
        int expired = LastApplied(cutoff) + 1;
        if (expired > 0)
            landmarks.RemoveRange(0, expired);
        bool changed = expired > 0 || prunedUpdates;
        while (blocks.Count != 0)
        {
            var (block, items) = blocks.First();
            int remove = Bound(items, cutoff, upper: true);
            if (remove == 0)
                break;
            Count -= remove;
            Invalidate(block);
            changed = true;
            if (remove < items.Count)
            {
                items.RemoveRange(0, remove);
                break;
            }
            blocks.Remove(block);
        }

        if (batch.Length == 0)
            return changed;
        foreach (var group in batch.Where(e => e.Seen > cutoff).GroupBy(e => Block(e.Seen)))
        {
            if (!blocks.TryGetValue(group.Key, out var items))
                blocks.Add(group.Key, items = []);
            items.Reviewed = false;
            var incoming = group.OrderBy(e => e.Seen).ToArray();
            // Merge backwards once, including when many decisions arrive late.
            int i = items.Count - 1;
            items.AddRange(incoming);
            int j = incoming.Length - 1;
            for (int k = items.Count - 1; j >= 0; k--)
                items[k] = i >= 0 && items[i].Seen > incoming[j].Seen ? items[i--] : incoming[j--];
            Count += incoming.Length;
            Invalidate(group.Key);
            changed = true;
        }
        return changed;
    }

    internal void Review(RouteSnapshot snapshot)
    {
        foreach (var items in blocks.Values)
        {
            for (int i = 0; i < items.Count; i++)
                items[i] = items[i].Review(snapshot);
            items.Reviewed = true;
        }
    }

    internal TrafficEntry[] At(
        DateTimeOffset time,
        RouteSnapshot? routes = null,
        DateTimeOffset? from = null
    )
    {
        // A point shows recent activity under one policy. An explicit period
        // includes both endpoints and every policy segment between them.
        int mark = from == null ? LastApplied(time) : -1;
        var first = from ?? (time - Window).AddTicks(1);
        if (mark >= 0 && landmarks[mark] > first)
            first = landmarks[mark];
        if (first > time || blocks.Count == 0)
            return [];

        // Only the two edge blocks need searching. Size the snapshot once,
        // even when dragging across hours of connections.
        long earliest = Block(first),
            latest = Block(time);
        var slices = new List<(Observations Items, int Start, int End)>(
            (int)Math.Min(blocks.Count, latest - earliest + 1)
        );
        int count = 0;
        for (long key = earliest; key <= latest; key++)
        {
            if (!blocks.TryGetValue(key, out var items))
                continue;
            int start = key == earliest ? Bound(items, first, upper: false) : 0;
            int end = key == latest ? Bound(items, time, upper: true) : items.Count;
            if (end <= start)
                continue;
            slices.Add((items, start, end));
            count += end - start;
        }
        if (count == 0)
            return [];
        var result = new TrafficEntry[count];
        int offset = 0;
        foreach (var (items, start, end) in slices)
        {
            if (routes != null && !items.Reviewed)
            {
                for (int i = start; i < end; i++)
                {
                    // Archives never store predicted rules. Compare the visible
                    // slice against the saved plan, preserving the observed route.
                    if (items[i] is { Expected: null, Issue: TrafficIssue.SettingsChanged })
                    {
                        var reviewed = items[i].Review(routes);
                        // A partial block can be visited again on the next drag.
                        // Preserve shared rows for LogOverlap when nothing changed.
                        if (reviewed != items[i])
                            items[i] = reviewed;
                    }
                }
                // An unidentified app can still have no prediction after review.
                items.Reviewed = start == 0 && end == items.Count;
            }
            items.CopyTo(start, result, offset, end - start);
            offset += end - start;
        }
        Array.Reverse(result);
        return result;
    }

    internal IReadOnlyList<LogLevel> Activity
    {
        get
        {
            if (activity != null)
                return activity;
            var result = new List<LogLevel>();
            foreach (long key in blocks.Keys)
            {
                result.AddRange(Steps(key));
                if (!blocks.ContainsKey(key + 1))
                    result.AddRange(Steps(key + 1));
            }
            return activity = result;
        }
    }

    List<LogLevel> Steps(long key)
    {
        if (steps.TryGetValue(key, out var cached))
            return cached;
        var result = new List<LogLevel>();
        var active = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int total = 0,
            direct = 0,
            blocked = 0;
        void Change(TrafficEntry entry, int delta)
        {
            // Unidentified connections contribute to the route mix, but never
            // introduce an invented application into the height of the graph.
            total += delta;
            if (entry.Via == "Direct")
                direct += delta;
            else if (entry.Via == "Block")
                blocked += delta;
            string path = entry.App.Path;
            if (path.Length == 0)
                return;
            int count = active.GetValueOrDefault(path) + delta;
            if (count == 0)
                active.Remove(path);
            else
                active[path] = count;
        }

        // Earlier rows expire in the same order in which they arrived by time.
        // Apply all starts and expiries at a timestamp before emitting one step.
        var previous = blocks.GetValueOrDefault(key - 1);
        var current = blocks.GetValueOrDefault(key);
        var blockStart = new DateTimeOffset(key * Window.Ticks, TimeSpan.Zero);
        int mark = landmarks.BinarySearch(blockStart);
        if (mark < 0)
            mark = ~mark;
        int i = 0,
            j = 0;
        int ends = previous?.Count ?? 0,
            starts = current?.Count ?? 0;
        // Only the suffix following the last apply survives from the previous block.
        while (i < ends && mark > 0 && previous![i].Seen < landmarks[mark - 1])
            i++;
        for (int k = i; k < ends; k++)
            Change(previous![k], 1);
        while (i < ends || j < starts || (mark < landmarks.Count && Block(landmarks[mark]) == key))
        {
            var end = i < ends ? previous![i].Seen + Window : DateTimeOffset.MaxValue;
            var start = j < starts ? current![j].Seen : DateTimeOffset.MaxValue;
            var time = end < start ? end : start;
            var before = (active.Count, total, direct, blocked);
            if (mark < landmarks.Count && landmarks[mark] <= time)
            {
                time = landmarks[mark++];
                active.Clear();
                total = direct = blocked = 0;
                i = ends; // Discard the old expiries, even for paths reused after apply.
            }
            while (i < ends && previous![i].Seen + Window == time)
                Change(previous[i++], -1);
            while (j < starts && current![j].Seen == time)
                Change(current[j++], 1);
            if ((active.Count, total, direct, blocked) != before)
                result.Add(new(time, active.Count, total, direct, blocked));
        }
        return steps[key] = result;
    }
}
