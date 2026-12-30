using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Happy.Tests;

internal static partial class Tests
{
    private const string SampleApplication = @"C:\Apps\Player\player.exe";

    // Count methods inside a suite separately. Repeated data rows and multiple
    // assertions about the same operation are visible in the assertion totals.
    static readonly ConcurrentDictionary<(string File, string Method, int Line), int> assertions =
        new();

    internal static void Expect(
        bool condition,
        string name,
        [CallerFilePath] string file = "",
        [CallerMemberName] string method = "",
        [CallerLineNumber] int line = 0
    )
    {
        assertions.AddOrUpdate((file, method, line), 1, (_, count) => count + 1);
        if (!condition)
            throw new InvalidOperationException("Test failed: " + name);
    }

    // Some input validators throw a plain Exception. A runtime error or a failed
    // assertion inside a test double must never count as a validation error.
    static void Fails(
        Action work,
        string name,
        [CallerFilePath] string file = "",
        [CallerMemberName] string method = "",
        [CallerLineNumber] int line = 0
    ) => Fails<Exception>(work, name, file, method, line);

    static T Fails<T>(
        Action work,
        string name,
        [CallerFilePath] string file = "",
        [CallerMemberName] string method = "",
        [CallerLineNumber] int line = 0
    )
        where T : Exception
    {
        try
        {
            work();
        }
        catch (T error)
            when (typeof(T) != typeof(Exception) || error.GetType() == typeof(Exception))
        {
            assertions.AddOrUpdate((file, method, line), 1, (_, count) => count + 1);
            return error;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException(
                $"{name}: expected {typeof(T).Name}, got {error.GetType().Name}.",
                error
            );
        }
        throw new InvalidOperationException(
            $"{name}: expected {typeof(T).Name}, no exception thrown."
        );
    }

    public static void Run()
    {
        AppContext.SetSwitch(
            "Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable",
            true
        );
        // A real retry backoff runs against an isolated in-memory HTTP handler.
        // Let it elapse while the other suites run, then propagate any failure.
        var subscription = Task.Run(() => RunSuite("Subscription details", TestSubscriptionInfo));
        RunSuite("Domain lists", TestDomainLists);
        RunSuite("Ad blocking", TestBlocking);
        RunSuite("Spotify companion", TestSpotifyCompanion);
        RunSuite("Rule groups", TestRuleGroups);
        RunSuite("IP lookup", TestIpInfo);
        RunSuite("Server ping", TestServerPing);
        RunSuite("Application catalog", TestAppCatalog);
        RunSuite("Installation scopes", TestAppScopes);
        RunSuite("Account routing", TestAccountRules);
        RunSuite("Default rules", TestDefaultRules);
        RunSuite("Windows socket ownership", TrafficIdentityTests.Run);
        RunSuite("Observed routes", TestTraffic);
        RunSuite("Log history", TestLogHistory);
        RunSuite("Log archive", TestLogArchive);
        RunSuite("Protected router upgrade", TestRouterUpgrade);
        RunSuite("Editor startup", TestEditorStartup);
        RunSuite("Application updates", TestAppUpdates);
        RunSuite("Zapret package", ZapretPackageTests.Run);
        RunSuite("Zapret configuration", TestZapret);
        RunSuite("Release history", TestReleaseNotes);
        RunSuite("Subscription revisions", TestSubscriptionRevisions);
        RunSuite("User backups", TestUserBackups);
        RunSuite("Shared routing policy", TestSharedPolicy);
        RunSuite("Session time", TestSessionTime);
        RunSuite("Interface motion", TestMotion);
        RunSuite("Embedded view", TestSublevel);
        RunSuite("Protection controls", TestProtection);
        RunSuite("Controller service", TestBroker);
        RunSuite("Device registration", TestDeviceRegistration);
        RunSuite("Routing and engine configuration", TestRouting);
        subscription.GetAwaiter().GetResult();
    }

    static int suites,
        scenarios,
        loopbacks,
        probes;

    static void RunSuite(string name, Action test)
    {
        var elapsed = Stopwatch.StartNew();
        test();
        Interlocked.Increment(ref suites);
        Console.WriteLine($"{name} passed ({elapsed.ElapsedMilliseconds} ms)");
    }

    internal static void Passed(string name, Stopwatch elapsed, int routeProbes = 0)
    {
        if (routeProbes > 0)
        {
            loopbacks++;
            probes += routeProbes;
            name = "Loopback: " + name;
        }
        else
            scenarios++;
        Console.WriteLine($"{name} passed ({elapsed.ElapsedMilliseconds} ms)");
    }

    internal static void Summary(Stopwatch elapsed)
    {
        int methods = assertions.Keys.Select(site => (site.File, site.Method)).Distinct().Count();
        Console.WriteLine(
            $"{assertions.Values.Sum()} assertions at {assertions.Count} sites, {probes} route probes."
        );
        Console.WriteLine(
            $"{methods + scenarios + loopbacks} tests passed in {elapsed.ElapsedMilliseconds} ms "
                + $"({methods} methods across {suites} suites, {scenarios} standalone scenarios, {loopbacks} loopback scenarios)."
        );
    }
}
