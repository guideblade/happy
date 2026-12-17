using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Happy.Desktop;

// A single checkpoint includes the active session in Total. Resuming that same
// session credits only the interval since the checkpoint, never its whole age again.
internal sealed record Usage(
    TimeSpan Total,
    TimeSpan Session,
    DateTimeOffset CheckedUtc,
    bool Active
)
{
    public static readonly Usage Empty = new(
        TimeSpan.Zero,
        TimeSpan.Zero,
        DateTimeOffset.MinValue,
        false
    );

    public Usage Resume(bool running, DateTimeOffset now, DateTimeOffset? transition)
    {
        if (!running && !Active)
            return this;
        DateTimeOffset from = CheckedUtc;
        bool continuing = Active;
        if (running && (!Active || transition > CheckedUtc))
        {
            continuing = false;
            from = transition ?? now;
            if (from < CheckedUtc)
                from = CheckedUtc;
        }
        var until =
            running ? now
            : transition is { } ended && ended <= now ? ended
            : from;
        var elapsed = until > from ? until - from : TimeSpan.Zero;
        return new(Total + elapsed, (continuing ? Session : TimeSpan.Zero) + elapsed, now, running);
    }

    public Usage Advance(bool running, DateTimeOffset now, TimeSpan elapsed)
    {
        var credit = Active && elapsed > TimeSpan.Zero ? elapsed : TimeSpan.Zero;
        return new(
            Total + credit,
            running && !Active ? TimeSpan.Zero : Session + credit,
            now,
            running
        );
    }

    [JsonIgnore]
    public string Clock => FormatClock(Active ? Session : TimeSpan.Zero);

    internal static string FormatClock(TimeSpan elapsed)
    {
        long hours = elapsed.Ticks / TimeSpan.TicksPerHour;
        return hours >= 9999
            ? "9999"
            : FormattableString.Invariant($"{hours:00}:{elapsed.Minutes:00}");
    }

    [JsonIgnore]
    public string Statistic
    {
        get
        {
            long hours = Total.Ticks / TimeSpan.TicksPerHour;
            int minutes = Total.Minutes;
            string h =
                Ru ? hours + " " + Plural(hours, "час", "часа", "часов")
                : hours == 1 ? "1 hour"
                : $"{hours} hours";
            string m =
                Ru ? minutes + " " + Plural(minutes, "минуту", "минуты", "минут")
                : minutes == 1 ? "1 minute"
                : $"{minutes} minutes";
            if (Total == TimeSpan.Zero && !Active)
                return Tr("No connection time yet.");
            string time = (hours, minutes) switch
            {
                (0, 0) => Tr("less than a minute"),
                (0, _) => m,
                (_, 0) => h,
                _ => Ru ? $"{h} и {m}" : $"{h} and {m}",
            };
            return Ru ? $"Вы пользуетесь Happy уже {time}." : $"You’ve used Happy for {time}.";
        }
    }
}

internal sealed class SessionTime
{
    readonly string path;
    long lastTick;
    long savedTick;
    Task pending = Task.CompletedTask;
    public Usage Value { get; private set; }

    internal SessionTime(string path, Usage value, long tick)
    {
        this.path = path;
        Value = value;
        lastTick = savedTick = tick;
    }

    // Run once off the dispatcher. The service survives window closes, app exits,
    // route changes, VPN pauses and trial promotion.
    public static SessionTime Open()
    {
        string path = Path.Combine(PolicyStore.Home, "usage.json");
        var previous = Load(path);
        var mode = Machine.State().Mode;
        DateTimeOffset? transition = null;
        if (Running(mode))
            transition = ServiceStart();
        else if (previous.Active && mode is "OFF" or "SEALED")
        {
            try
            {
                transition = File.GetLastWriteTimeUtc(Machine.StateFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var current = Unknown(mode)
            ? previous
            : previous.Resume(Running(mode), DateTimeOffset.UtcNow, transition);
        var clock = new SessionTime(path, current, Environment.TickCount64);
        if (current != previous)
            clock.Save();
        return clock;
    }

    static bool Running(string mode) => mode is "ON" or "TRIAL";

    static bool Unknown(string mode) => mode is "UNKNOWN" or "STALE";

    public void Observe(string mode, DateTimeOffset now, long tick)
    {
        if (Unknown(mode))
            return;
        bool active = Running(mode);
        bool changed = active != Value.Active;
        if (!active && !changed)
            return;
        Value = Value.Advance(active, now, TimeSpan.FromMilliseconds(tick - lastTick));
        lastTick = tick;
        if (changed || tick - savedTick >= 60_000)
            Save();
    }

    public void Flush()
    {
        if (Value.Active)
            Save();
        pending.GetAwaiter().GetResult();
    }

    void Save()
    {
        var snapshot = Value;
        savedTick = lastTick;
        pending = pending.ContinueWith(_ => Write(path, snapshot), TaskScheduler.Default);
    }

    internal static Usage Load(string path)
    {
        try
        {
            if (
                File.Exists(path)
                && new FileInfo(path).Length <= 4096
                && JsonSerializer.Deserialize<Usage>(File.ReadAllText(path)) is { } value
                && value.Total >= value.Session
                && value.Session >= TimeSpan.Zero
                && value.Total < TimeSpan.FromDays(3_652_059)
                && value.CheckedUtc != DateTimeOffset.MinValue
            )
                return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { }
        return Usage.Empty;
    }

    static void Write(string path, Usage snapshot)
    {
        string tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
            File.Move(tmp, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static DateTimeOffset? ServiceStart()
    {
        // Process.StartTime may be denied for a system service. Windows exposes
        // the creation time through its read-only WMI service and process data.
        try
        {
            dynamic locator = Activator.CreateInstance(
                Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!
            )!;
            dynamic wmi = locator.ConnectServer(".", @"root\cimv2");
            dynamic service = wmi.Get("Win32_Service.Name='RouteLockRouter'");
            uint pid = Convert.ToUInt32(
                (object)service.Properties_.Item("ProcessId").Value,
                CultureInfo.InvariantCulture
            );
            if (pid == 0)
                return null;
            dynamic process = wmi.Get($"Win32_Process.Handle='{pid}'");
            dynamic created = Activator.CreateInstance(
                Type.GetTypeFromProgID("WbemScripting.SWbemDateTime", true)!
            )!;
            created.Value = process.Properties_.Item("CreationDate").Value;
            return DateTime.FromFileTimeUtc(
                long.Parse((string)created.GetFileTime(false), CultureInfo.InvariantCulture)
            );
        }
        catch (Exception e)
            when (e
                    is COMException
                        or UnauthorizedAccessException
                        or FormatException
                        or InvalidCastException
                        or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
            )
        {
            return null;
        }
    }
}
