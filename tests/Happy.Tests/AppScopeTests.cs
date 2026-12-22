namespace Happy.Tests;

internal static partial class Tests
{
    private static void TestAppScopes()
    {
        var alice = new AppScope("S-1-5-21-1-2-3-1001", "Alice");
        var bob = new AppScope("S-1-5-21-1-2-3-1002", "Bob");
        var locations = new AppScope.Locations(
            [@"C:\Windows", @"C:\Program Files", @"C:\ProgramData"],
            [(@"D:\Profiles\Bob", bob), (@"D:\Profiles\OldAlice\", alice)]
        );
        Expect(
            locations.Options.SequenceEqual([
                AppScope.All,
                AppScope.Global,
                AppScope.Unknown,
                alice,
                bob,
            ]),
            "scope ordering and users independent of discovered apps"
        );
        Expect(
            locations.Find(@"d:/PROFILES/OldAlice/app.exe") == alice
                && locations.Find(@"D:\Profiles\OldAlice\..\Bob\app.exe") == bob
                && locations.Find(@"C:\Program Files\app.exe") == AppScope.Global,
            "normalized profile and shared folder matches"
        );
        foreach (
            string? path in new string?[]
            {
                null,
                "app.exe",
                @"C:\Portable\app.exe",
                @"C:\Windows2\app.exe",
                @"D:\Profiles\Bob2\app.exe",
                @"\\server\Bob\app.exe",
                @"D:\Profiles\Bob\app.exe:ads",
            }
        )
            Expect(locations.Find(path) == AppScope.Unknown, "unconfirmed location " + path);
        Expect(
            AppScope.Global.Includes(AppScope.Unknown)
                && !AppScope.Unknown.Includes(AppScope.Global)
                && !AppScope.Global.Includes(bob)
                && AppScope.All.Includes(alice)
                && alice.Includes(alice)
                && !alice.Includes(bob),
            "unknown subgroup and separate user scopes"
        );
        Expect(
            AppCatalog.ProfileTarget(@"%LOCALAPPDATA%\app.exe", @"D:\Profiles\Bob")
                == @"D:\Profiles\Bob\AppData\Local\app.exe"
                && AppCatalog.ProfileTarget(@"%TEMP%\app.exe", @"D:\Profiles\Bob") == null,
            "foreign shortcuts never expand to current user"
        );
    }
}
