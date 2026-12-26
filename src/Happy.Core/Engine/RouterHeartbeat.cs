namespace Happy.Core;

// Both privileged processes must base their decision on the same *file instance*.
// A legacy router has no launch ID, so count distinct atomic status publications.
internal readonly record struct RouterHeartbeat(
    string Mode,
    string State,
    string Revision,
    string Launch,
    long Sequence
)
{
    internal static RouterHeartbeat Read(string path, out string[] fields)
    {
        fields = [];
        try
        {
            using var file = File.Open(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete
            );
            if (file.Length is < 1 or > 1024)
                return Unknown;
            var stamp = File.GetLastWriteTimeUtc(file.SafeFileHandle);
            using var reader = new StreamReader(file);
            var parts = reader.ReadToEnd().Trim().Split(' ');
            var mode = parts[0];
            var state = parts.ElementAtOrDefault(1) ?? "";
            if (mode is not ("ON" or "TRIAL"))
                return new(mode, state, "", "", 0);
            var age = DateTime.UtcNow - stamp;
            if (age.TotalSeconds is < -1 or > 6)
                return new("STALE", "", "", "", 0);
            if (parts.Length is not (4 or 9 or 11) || !RuleUpdate.Hex(parts[3], 16))
                return Unknown;
            var launch = "";
            long sequence = stamp.Ticks;
            if (parts.Length == 11)
            {
                launch = parts[9];
                if (
                    !RuleUpdate.Hex(launch, 32)
                    || !long.TryParse(parts[10], out sequence)
                    || sequence < 1
                )
                    return Unknown;
            }
            fields = parts;
            return new(mode, state, parts[3], launch, sequence);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unknown;
        }
    }

    internal static RouterHeartbeat Unknown => new("UNKNOWN", "", "", "", 0);

    internal static bool Confirm(
        (string Mode, string State, string Revision) target,
        RouterHeartbeat previous,
        Func<RouterHeartbeat> read,
        int attempts = 42
    )
    {
        var last = Unknown;
        int count = 0;
        for (int i = 0; i < attempts; ++i)
        {
            var now = read();
            if (now.Mode is "OFF" or "IDLE" or "NEW" or "SEALED")
                return false;
            if (
                (now.Mode, now.State, now.Revision) != target
                || now.Sequence <= 0
                || (now.Launch.Length > 0 && now.Launch == previous.Launch)
                || (
                    now.Launch.Length == 0
                    && previous.Launch.Length == 0
                    && now.Sequence <= previous.Sequence
                )
            )
            {
                count = 0;
                last = Unknown;
                continue;
            }
            if (last.Launch != now.Launch || now.Sequence < last.Sequence)
                count = 0;
            if (count == 0 || now.Sequence > last.Sequence)
                ++count;
            if (count >= 3)
                return true;
            last = now;
        }
        return false;
    }
}
