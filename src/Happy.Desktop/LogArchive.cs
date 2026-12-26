using System.Globalization;
using System.Threading.Channels;

namespace Happy.Desktop;

internal sealed record LogRecording(
    TrafficEntry[] Entries,
    DateTimeOffset[] Landmarks,
    bool Incomplete = false
)
{
    internal LogAppUpdate[] Updates { get; init; } = [];
}

internal sealed class LogArchive : IDisposable
{
    const string Schema = "happy.logs.v1";
    const string Hour = "yyyy/MM/dd/HH";
    const string UpdateSuffix = ".updates.jsonl";
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static readonly UTF8Encoding Utf8 = new(false, true);

    readonly Channel<Action> jobs = Channel.CreateBounded<Action>(
        new BoundedChannelOptions(256) { SingleReader = true }
    );
    readonly Task writer;
    readonly Action<string, string> replaceHour;
    volatile string? failure;
    internal bool Failed => failure != null;
    internal string? Failure => failure;
    internal string Root { get; }

    internal LogArchive(string root, Action<string, string>? replaceHour = null)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        this.replaceHour = replaceHour ?? ((temp, original) => File.Replace(temp, original, null));
        writer = Task.Run(async () =>
        {
            await foreach (var job in jobs.Reader.ReadAllAsync())
                Try(job);
        });
    }

    // Disk failure or an overloaded queue must never stall observation.
    bool Try(Action job)
    {
        try
        {
            job();
            return true;
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or JsonException
                        or InvalidDataException
                        or System.Security.SecurityException
                        or NotSupportedException
            )
        {
            // Keep the first reason without retaining paths or connection data.
            failure ??= $"{e.GetType().Name} (0x{e.HResult:X8})";
            return false;
        }
    }

    bool Queue(Action job)
    {
        if (jobs.Writer.TryWrite(job))
            return true;
        failure ??= "Writer queue unavailable";
        return false;
    }

    public void Dispose()
    {
        jobs.Writer.TryComplete();
        writer.GetAwaiter().GetResult();
    }

    static string Key(DateTimeOffset time) => time.ToLocalTime().ToString(Hour, Invariant);

    internal void Append(TrafficEntry[] entries, IReadOnlyDictionary<string, string>? names = null)
    {
        if (entries.Length == 0)
            return;
        var batch = entries
            .Select(e => (Entry: e, Name: names?.GetValueOrDefault(e.Via)))
            .ToArray();
        Queue(() =>
        {
            foreach (var hour in batch.GroupBy(e => Key(e.Entry.Seen)))
                Try(() =>
                    Write(
                        hour.Key,
                        hour.Min(e => e.Entry.Seen),
                        hour.Select(e => Connection(e.Entry, e.Name))
                    )
                );
        });
    }

    // Persist a small explicit projection. Never serialize the policy comparison,
    // rule contents, server profiles or credentials alongside an observation.
    static string Connection(TrafficEntry e, string? name) =>
        JsonSerializer.Serialize(
            new
            {
                schema = Schema,
                type = "connection",
                time = e.Seen.ToLocalTime(),
                pid = e.App.Pid,
                started = e.App.Started,
                userSid = e.App.UserSid,
                name = e.App.Name,
                path = e.App.Path,
                routerPath = e.EnginePath,
                destination = e.Destination,
                transport = e.Network,
                via = e.Via is "Direct" or "Block" || Guid.TryParseExact(e.Via, "N", out _)
                    ? e.Via
                    : null,
                routeName = Guid.TryParseExact(e.Via, "N", out _) ? name : null,
                fallback = e.Fallback,
                paused = e.Paused,
                revision = RuleUpdate.Hex(e.Revision, 16) ? e.Revision : null,
                launch = RuleUpdate.Hex(e.Launch, 32) ? e.Launch : null,
                ruleIndex = e.RuleIndex,
                sequence = e.Sequence,
                missed = e.Missed,
            }
        );

    internal void Applied(DateTimeOffset at) =>
        Queue(() =>
            Write(
                Key(at),
                at,
                [
                    JsonSerializer.Serialize(
                        new
                        {
                            schema = Schema,
                            type = "rules-applied",
                            time = at.ToLocalTime(),
                        }
                    ),
                ]
            )
        );

    internal void AppUpdated(LogAppUpdate update) =>
        Queue(() =>
        {
            if (
                !LogAppUpdate.ValidVersion(update.Previous)
                || !LogAppUpdate.ValidVersion(update.Current)
            )
                throw new InvalidDataException();
            var line = JsonSerializer.Serialize(
                new
                {
                    schema = Schema,
                    type = "app-update",
                    time = update.At.ToLocalTime(),
                    previous = update.Previous,
                    current = update.Current,
                }
            );
            Write(Key(update.At), update.At, [line], updates: true);
        });

    static bool Exists(string path, bool directory)
    {
        try
        {
            var flags = File.GetAttributes(path);
            if (
                (flags & FileAttributes.ReparsePoint) != 0
                || flags.HasFlag(FileAttributes.Directory) != directory
            )
                throw new IOException("Unexpected archive path.");
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    static void Folder(string path)
    {
        if (!Exists(path, true))
            Directory.CreateDirectory(path);
    }

    // Validate an existing file once on first use, and again if it changes
    // outside this writer. Refuse an interrupted final line rather than join it.
    readonly Dictionary<string, (long Size, DateTime Modified, DateTimeOffset Earliest)> known = [];

    void Remember(string path, DateTimeOffset earliest)
    {
        if (known.Count >= 64)
            known.Clear();
        var info = new FileInfo(path);
        known[path] = (info.Length, info.LastWriteTimeUtc, earliest);
    }

    DateTimeOffset? Earliest(string path)
    {
        if (!known.TryGetValue(path, out var stamp))
            return null;
        var file = new FileInfo(path);
        return stamp.Size == file.Length && stamp.Modified == file.LastWriteTimeUtc
            ? stamp.Earliest
            : null;
    }

    void Write(string key, DateTimeOffset first, IEnumerable<string> lines, bool updates = false)
    {
        string folder = Root;
        Folder(folder);
        foreach (string part in key.Split('/').Take(3))
        {
            folder = Path.Combine(folder, part);
            Folder(folder);
        }
        var path = Path.Combine(folder, key[^2..] + (updates ? UpdateSuffix : ".jsonl"));
        bool exists = Exists(path, false);
        var earliest = exists ? Earliest(path) : null;
        using (
            var file = new FileStream(
                path,
                exists ? FileMode.Open : FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.Read
            )
        )
        {
            if (exists && earliest == null)
            {
                if (!Owned(file))
                    throw new InvalidDataException();
                earliest = Rows(file, key).Min(row => row.Time);
            }
            file.Position = file.Length;
            using var output = new StreamWriter(file, Utf8);
            foreach (var line in lines)
                output.WriteLine(line);
        }
        Remember(path, earliest is { } value && value < first ? value : first);
    }

    static bool IsUpdateFile(string path) =>
        path.EndsWith(UpdateSuffix, StringComparison.OrdinalIgnoreCase);

    static IEnumerable<(string Line, DateTimeOffset Time)> Rows(FileStream file, string key)
    {
        bool updates = IsUpdateFile(file.Name);
        using var reader = new StreamReader(file, Utf8, false, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            using var json = JsonDocument.Parse(line);
            yield return (line, Timestamp(json.RootElement, key, updates, out _));
        }
    }

    static DateTimeOffset Timestamp(
        JsonElement row,
        string key,
        bool updates,
        out LogAppUpdate? update
    )
    {
        if (
            row.ValueKind != JsonValueKind.Object
            || !row.TryGetProperty("schema", out var schema)
            || schema.ValueKind != JsonValueKind.String
            || schema.GetString() != Schema
            || !row.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || (
                updates
                    ? !type.ValueEquals("app-update") || row.EnumerateObject().Count() != 5
                    : type.GetString() is not ("connection" or "rules-applied")
            )
            || !row.TryGetProperty("time", out var time)
            || time.ValueKind != JsonValueKind.String
            || !time.TryGetDateTimeOffset(out var at)
            || at.ToString(Hour, Invariant) != key
        )
            throw new InvalidDataException();
        update = updates
            ? new LogAppUpdate(at, VersionField(row, "previous"), VersionField(row, "current"))
            : null;
        return at;
    }

    static string VersionField(JsonElement row, string key)
    {
        if (
            !row.TryGetProperty(key, out var field)
            || field.ValueKind != JsonValueKind.String
            || field.GetString() is not { } value
            || !LogAppUpdate.ValidVersion(value)
        )
            throw new InvalidDataException();
        return value;
    }

    bool ReadHour(
        string path,
        string key,
        byte[] buffer,
        DateTimeOffset from,
        DateTimeOffset through,
        List<TrafficEntry> entries,
        List<DateTimeOffset> landmarks,
        List<LogAppUpdate> updates
    )
    {
        using var file = File.OpenRead(path);
        bool updateFile = IsUpdateFile(path);
        bool complete = true;
        foreach (var line in Lines(file, buffer))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var row = doc.RootElement;
                var at = Timestamp(row, key, updateFile, out var update);
                if (at < from || at > through)
                    continue;
                if (update != null)
                    updates.Add(update);
                else if (row.GetProperty("type").GetString() == "rules-applied")
                    landmarks.Add(at);
                else
                    entries.Add(Decode(row, at));
            }
            catch (Exception e)
                when (e
                        is JsonException
                            or InvalidDataException
                            or KeyNotFoundException
                            or FormatException
                            or InvalidOperationException
                            or ArgumentException
                )
            {
                complete = false;
            }
        }
        return complete;
    }

    internal Task<LogRecording> ReadAsync(DateTimeOffset from, DateTimeOffset through)
    {
        if (from > through)
            return Task.FromResult(new LogRecording([], []));
        var completion = new TaskCompletionSource<LogRecording>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        void Read()
        {
            var entries = new List<TrafficEntry>();
            var landmarks = new List<DateTimeOffset>();
            var updates = new List<LogAppUpdate>();
            bool incomplete = false;
            try
            {
                byte[] buffer = new byte[512 * 1024];
                foreach (var (path, key) in Hours(from, through))
                {
                    try
                    {
                        incomplete |= !ReadHour(
                            path,
                            key,
                            buffer,
                            from,
                            through,
                            entries,
                            landmarks,
                            updates
                        );
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        incomplete = true;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                incomplete = true;
            }
            finally
            {
                completion.SetResult(
                    new(
                        entries.OrderBy(e => e.Seen).ToArray(),
                        landmarks.Order().ToArray(),
                        incomplete
                    )
                    {
                        Updates = updates.OrderBy(update => update.At).ToArray(),
                    }
                );
            }
        }
        if (!Queue(Read))
            completion.SetResult(new([], [], true));
        return completion.Task;
    }

    IEnumerable<(string Path, string Key)> Hours(DateTimeOffset from, DateTimeOffset through)
    {
        if (!Exists(Root, true))
            yield break;
        // A machine may have changed zones since recording. Every possible
        // stored offset lies within 14 hours of UTC, including repeated hours.
        const long margin = 14 * TimeSpan.TicksPerHour;
        long lo = from.UtcTicks - margin,
            hi = through.UtcTicks + margin;
        foreach (var year in Folders(Root, 4))
        foreach (var month in Folders(year, 2))
        foreach (var day in Folders(month, 2))
        {
            string date = Path.GetRelativePath(Root, day).Replace('\\', '/');
            if (
                !DateTime.TryParseExact(
                    date,
                    "yyyy/MM/dd",
                    Invariant,
                    DateTimeStyles.None,
                    out var midnight
                )
                || midnight.Ticks > hi
                || midnight.Ticks + TimeSpan.TicksPerDay <= lo
            )
                continue;
            foreach (var (file, key) in HourFiles(day, date))
            {
                if (
                    DateTime.TryParseExact(key, Hour, Invariant, DateTimeStyles.None, out var hour)
                    && hour.Ticks <= hi
                    && hour.Ticks + TimeSpan.TicksPerHour > lo
                    && Exists(file, false)
                )
                    yield return (file, key);
            }
        }
    }

    // Split before decoding so invalid UTF-8 or a damaged line never consumes
    // the rest of the hour. Each slice is valid until the next iteration.
    static IEnumerable<ReadOnlyMemory<byte>> Lines(Stream file, byte[] buffer)
    {
        int used = 0;
        bool skipping = false;
        while (true)
        {
            int n = file.Read(buffer, used, buffer.Length - used);
            if (n == 0)
            {
                if (used != 0 && !skipping)
                    yield return buffer.AsMemory(0, used);
                yield break;
            }
            int end = used + n,
                start = 0;
            int newline;
            while ((newline = Array.IndexOf(buffer, (byte)'\n', start, end - start)) >= 0)
            {
                if (!skipping)
                    yield return buffer.AsMemory(start, newline - start);
                skipping = false;
                start = newline + 1;
            }
            used = end - start;
            if (used == buffer.Length)
            {
                if (!skipping)
                    yield return ReadOnlyMemory<byte>.Empty;
                skipping = true;
                used = 0;
            }
            else if (used > 0)
                Array.Copy(buffer, start, buffer, 0, used);
        }
    }

    // Validate display text without probing a recorded executable or hostname.
    static readonly char[] InvalidFileChars = Path.GetInvalidFileNameChars();

    static bool Executable(string path) =>
        path.Length == 0
        || (
            path.Length is > 7 and <= 32767
            && char.IsAsciiLetter(path[0])
            && path[1] == ':'
            && path[2] == '\\'
            && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && path[3..]
                .Split('\\')
                .All(part =>
                    part.Length > 0
                    && !part.EndsWith('.')
                    && !part.EndsWith(' ')
                    && part.IndexOfAny(InvalidFileChars) < 0
                )
        );

    static bool Destination(string value)
    {
        int colon = value.LastIndexOf(':');
        if (
            colon is <= 0 or > 254
            || value.Any(char.IsControl)
            || !ushort.TryParse(value.AsSpan(colon + 1), NumberStyles.None, Invariant, out var port)
            || port == 0
        )
            return false;
        string host = value[..colon];
        if (host[0] == '[')
            return host[^1] == ']'
                && IPAddress.TryParse(host[1..^1], out var ip)
                && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
        return Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4;
    }

    static TrafficEntry Decode(JsonElement row, DateTimeOffset at)
    {
        string Text(string field) =>
            row.GetProperty(field).GetString() ?? throw new InvalidDataException();
        string? Optional(string field) =>
            row.TryGetProperty(field, out var item) ? item.GetString() : null;
        string path = Text("path"),
            router = Text("routerPath"),
            network = Text("transport"),
            destination = Text("destination"),
            via = Text("via");
        string? name = Optional("name"),
            userSid = Optional("userSid"),
            routeName = Optional("routeName"),
            revision = Optional("revision"),
            launch = Optional("launch");
        // Earlier v1 rows have no revision or observation counters. Do not
        // infer these from the currently installed router or the active plan.
        uint? ruleIndex =
            row.TryGetProperty("ruleIndex", out var index) && index.ValueKind != JsonValueKind.Null
                ? index.GetUInt32()
                : null;
        ulong sequence = row.TryGetProperty("sequence", out var seq) ? seq.GetUInt64() : 0;
        ulong missed = row.TryGetProperty("missed", out var lost) ? lost.GetUInt64() : 0;
        if (
            (revision != null && !RuleUpdate.Hex(revision, 16))
            || (launch != null && (revision == null || !RuleUpdate.Hex(launch, 32)))
            || (launch == null) != (ruleIndex == null)
            || (launch == null) != (sequence == 0)
        )
            throw new InvalidDataException();
        var id = row.GetProperty("pid");
        int? pid = id.ValueKind == JsonValueKind.Null ? null : id.GetInt32();
        DateTimeOffset? started =
            row.TryGetProperty("started", out var start) && start.ValueKind != JsonValueKind.Null
                ? start.GetDateTimeOffset()
                : null;
        // Guard sometimes supplies a process label instead of a path. Keep it
        // as evidence, but never use a label as an editable app executable.
        if (pid == null && path == router && !Executable(path))
        {
            path = "";
            userSid = null;
        }
        if (
            !Executable(path)
            || router.Length > 32767
            || router.Any(char.IsControl)
            || pid <= 0
            || pid != null && path.Length == 0
            || started > at
            || (started != null && pid == null)
            || (
                userSid != null
                && (
                    userSid.Length > 184
                    || (
                        pid == null
                        && (path.Length == 0 || path != router || !Rule.ValidAccount(userSid))
                    )
                    || !userSid.StartsWith("S-1-", StringComparison.Ordinal)
                    || new System.Security.Principal.SecurityIdentifier(userSid).Value != userSid
                )
            )
            || network is not ("tcp" or "udp")
            || !Destination(destination)
            || (via is not ("Direct" or "Block") && !Guid.TryParseExact(via, "N", out _))
            || name is { Length: > 256 }
            || name?.Any(char.IsControl) == true
            || routeName is { Length: > 256 }
            || routeName?.Any(char.IsControl) == true
        )
            throw new InvalidDataException();
        var app = new TrafficIdentity(
            path,
            string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name,
            pid,
            null,
            null,
            started,
            userSid
        );
        return new(
            at,
            app,
            router,
            network,
            destination,
            via,
            row.GetProperty("fallback").GetBoolean(),
            null,
            TrafficIssue.SettingsChanged,
            Revision: revision ?? "",
            Paused: row.GetProperty("paused").GetBoolean(),
            RecordedRouteName: via is "Direct" or "Block" ? null : routeName,
            Launch: launch ?? "",
            RuleIndex: ruleIndex,
            Sequence: sequence,
            Missed: missed
        );
    }

    internal void Expire(DateTimeOffset? cutoff)
    {
        if (cutoff is { } time)
            Queue(() => Prune(time));
    }

    internal Task<bool> ClearAsync()
    {
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        if (
            !Queue(() =>
            {
                bool cleared = false;
                try
                {
                    cleared = Prune(null);
                }
                finally
                {
                    completion.SetResult(cleared);
                }
            })
        )
            completion.SetResult(false);
        return completion.Task;
    }

    static readonly EnumerationOptions Local = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    static IEnumerable<string> Folders(string parent, int digits) =>
        Directory
            .EnumerateDirectories(parent, "*", Local)
            .Where(path =>
                Path.GetFileName(path).Length == digits
                && Path.GetFileName(path).All(char.IsAsciiDigit)
            );

    // Keep app updates out of the decision files. Older editors validate
    // every row before appending to or rotating an existing hour.
    static IEnumerable<(string Path, string Key)> HourFiles(string day, string date)
    {
        foreach (var file in Directory.EnumerateFiles(day, "*.jsonl", Local))
        {
            var name = Path.GetFileName(file);
            int suffix = IsUpdateFile(name) ? UpdateSuffix.Length : ".jsonl".Length;
            if (name.Length == 2 + suffix)
                yield return (file, date + "/" + name[..2]);
        }
    }

    bool Prune(DateTimeOffset? cutoff)
    {
        if (!Exists(Root, true))
            return true;
        // UTC+14 is the latest possible local folder for an expired instant.
        // Compare the recorded offsets inside the file, even after a zone change.
        var limit =
            cutoff is { } at && at.UtcDateTime < DateTime.MaxValue.AddHours(-14)
                ? at.UtcDateTime.AddHours(14)
                : DateTime.MaxValue;
        bool success = true;
        int removed = 0;
        foreach (var year in Folders(Root, 4))
        foreach (var month in Folders(year, 2))
        foreach (var day in Folders(month, 2))
        foreach (
            var (file, key) in HourFiles(day, Path.GetRelativePath(Root, day).Replace('\\', '/'))
        )
        {
            if (
                !DateTime.TryParseExact(key, Hour, Invariant, DateTimeStyles.None, out var hour)
                || hour >= limit
            )
                continue;
            success &= Try(() =>
            {
                if (ExpireHour(file, key, cutoff))
                    removed++;
            });
            if (cutoff != null && removed >= 48)
                return success;
        }
        return success;
    }

    // Read only the fixed ASCII prefix before parsing a potentially foreign file.
    static bool Owned(Stream file)
    {
        ReadOnlySpan<byte> prefix = "{\"schema\":\"happy.logs.v1\""u8;
        Span<byte> start = stackalloc byte[prefix.Length];
        if (
            file.ReadAtLeast(start, start.Length, false) != start.Length
            || !start.SequenceEqual(prefix)
        )
            return false;
        file.Position = file.Length - 1;
        if (file.ReadByte() != '\n')
            throw new InvalidDataException();
        file.Position = 0;
        return true;
    }

    bool ExpireHour(string path, string key, DateTimeOffset? cutoff)
    {
        // Another handle can briefly prevent Windows from replacing an hour.
        // Never retry a stale projection. Discard it, reopen the current file,
        // and validate ownership and every row again, including any new writes.
        for (int attempt = 0; ; attempt++)
        {
            if (PruneHour(path, key, cutoff, attempt < 2) is bool removed)
                return removed;
            Thread.Sleep(10 << attempt);
        }
    }

    bool? PruneHour(string path, string key, DateTimeOffset? cutoff, bool retry)
    {
        if (!Exists(path, false) || Earliest(path) >= cutoff)
            return false;
        using var file = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete
        );
        // A matching filename alone never proves ownership.
        if (!Owned(file))
            return false;
        bool expired = false;
        DateTimeOffset? kept = null;
        foreach (var (_, time) in Rows(file, key))
        {
            if (cutoff == null || time < cutoff)
                expired = true;
            else if (kept == null || time < kept)
                kept = time;
        }
        if (!expired)
        {
            if (kept is { } first)
                Remember(path, first);
            return false;
        }
        known.Remove(path);
        if (kept == null)
        {
            File.Delete(path);
            return true;
        }

        // Rewrite only a mixed hour. Preserve the original if a read, write
        // or replacement fails. Never remove directories or unrelated files.
        file.Position = 0;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new StreamWriter(new FileStream(temp, FileMode.CreateNew), Utf8))
                foreach (var (line, time) in Rows(file, key))
                    if (time >= cutoff)
                        output.WriteLine(line);
            // Windows cannot overwrite an open destination with MoveFileEx.
            // Check that the file did not change while releasing the handle.
            var length = file.Length;
            var modified = File.GetLastWriteTimeUtc(path);
            file.Dispose();
            if (
                !Exists(path, false)
                || new FileInfo(path).Length != length
                || File.GetLastWriteTimeUtc(path) != modified
            )
                throw new IOException("Recording changed during cleanup.");
            try
            {
                replaceHour(temp, path);
            }
            catch (IOException e) when (retry && (uint)e.HResult is 0x80070497 or 0x80070020)
            {
                // ERROR_UNABLE_TO_REMOVE_REPLACED or ERROR_SHARING_VIOLATION.
                // A missing original or missing staged file is an ambiguous commit.
                if (!Exists(path, false) || !Exists(temp, false))
                    throw;
                return null;
            }
            Remember(path, kept.Value);
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
