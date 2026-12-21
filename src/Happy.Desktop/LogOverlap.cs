namespace Happy.Desktop;

internal readonly record struct LogOverlap(int Previous, int Current, int Count)
{
    internal static LogOverlap Find(TrafficEntry[] previous, TrafficEntry[] current)
    {
        if (previous.Length == 0 || current.Length == 0)
            return default;

        // Both snapshots are newest first. Only skip decisions strictly newer
        // than the other snapshot so equal timestamps stay together.
        int p = 0,
            c = 0;
        while (p < previous.Length && previous[p].Seen > current[0].Seen)
            p++;
        while (c < current.Length && current[c].Seen > previous[0].Seen)
            c++;

        int count = Math.Min(previous.Length - p, current.Length - c);
        if (count == 0)
            return default;
        for (int i = 0; i < count; i++)
            if (!ReferenceEquals(previous[p + i], current[c + i]))
                return default;

        // The older boundary must also contain the entire set of ties.
        var oldest = previous[p + count - 1].Seen;
        if (
            (p + count < previous.Length && previous[p + count].Seen == oldest)
            || (c + count < current.Length && current[c + count].Seen == oldest)
        )
            return default;
        return new(p, c, count);
    }
}
