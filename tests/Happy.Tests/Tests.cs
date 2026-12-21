namespace Happy.Tests;

internal static partial class Tests
{
    private const string SampleApplication = @"C:\Apps\Player\player.exe";

    static void Expect(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException("Test failed: " + name);
    }

    // Some input validators throw a plain Exception. A runtime error or a failed
    // assertion inside a test double must never count as a validation error.
    static void Fails(Action work, string name) => Fails<Exception>(work, name);

    static T Fails<T>(Action work, string name)
        where T : Exception
    {
        try
        {
            work();
        }
        catch (T error)
            when (typeof(T) != typeof(Exception) || error.GetType() == typeof(Exception))
        {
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
        RunSuite("Domain lists", TestDomainLists);
        RunSuite("Ad blocking", TestBlocking);
        RunSuite("Spotify companion", TestSpotifyCompanion);
        RunSuite("Rule groups", TestRuleGroups);
        RunSuite("IP lookup", TestIpInfo);
        RunSuite("Server ping", TestServerPing);
        RunSuite("Application catalog", TestAppCatalog);
        RunSuite("Windows socket ownership", TrafficIdentityTests.Run);
        RunSuite("Observed routes", TestTraffic);
        RunSuite("Log history", TestLogHistory);
        RunSuite("Log archive", TestLogArchive);
        RunSuite("Protected router upgrade", TestRouterUpgrade);
        RunSuite("Editor startup", TestEditorStartup);
        RunSuite("Application updates", TestAppUpdates);
        RunSuite("Release history", TestReleaseNotes);
        RunSuite("Subscription revisions", TestSubscriptionRevisions);
        RunSuite("User backups", TestUserBackups);
        RunSuite("Session time", TestSessionTime);
        RunSuite("Interface motion", TestMotion);
        RunSuite("Embedded view", TestSublevel);
        RunSuite("Protection controls", TestProtection);
        RunSuite("Device registration", TestDeviceRegistration);
        RunSuite("Subscription details", TestSubscriptionInfo);
        RunSuite("Routing and engine configuration", TestRouting);
    }

    static void RunSuite(string name, Action test)
    {
        test();
        Console.WriteLine($"{name} passed");
    }
}
