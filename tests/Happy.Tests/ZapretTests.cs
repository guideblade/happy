namespace Happy.Tests;

internal static partial class Tests
{
    static void TestZapret()
    {
        var version = ZapretPackage.Version;
        string State(
            string runtime,
            bool current = true,
            bool active = true,
            int age = 0,
            int since = 30,
            string? marker = null
        ) =>
            Machine
                .DescribeZapret(
                    marker ?? version,
                    runtime,
                    current,
                    active,
                    TimeSpan.FromSeconds(age),
                    TimeSpan.FromSeconds(since)
                )
                .State;
        string live = version + " 123 running";
        Expect(State(live) == "running", "current helper heartbeats");
        Expect(
            Machine
                .DescribeZapret(
                    version,
                    live,
                    true,
                    true,
                    TimeSpan.Zero,
                    TimeSpan.FromSeconds(30),
                    _ => false
                )
                .State != "running",
            "a restart invalidates the previous router's heartbeat"
        );
        Expect(State(live, active: false) == "waiting", "no live indication while routing is off");
        Expect(
            State(live, current: false) == "upgrade",
            "existing router requires an explicit upgrade"
        );
        Expect(State(live, marker: "1.0.0") == "update", "old package offers a reviewed update");
        Expect(State(live, age: 16) == "failed", "a stale helper cannot appear live");
        Expect(State(live, age: 7, since: 1) == "starting", "retries reject pre-activation status");
        foreach (
            var invalid in new[]
            {
                "",
                version + " 0 running",
                version + " 123 failed",
                "2.0.1 123 running",
                live + " extra",
            }
        )
            Expect(State(invalid) == "failed", "reject invalid Zapret status");
        try
        {
            Machine.SetZapret("other").GetAwaiter().GetResult();
            throw new InvalidOperationException("Unexpected Zapret action");
        }
        catch (ArgumentOutOfRangeException) { }

        var home = Directory.CreateTempSubdirectory("Happy managed ");
        try
        {
            string target = Path.Combine(home.FullName, version);
            string file = Path.Combine(target, "example.txt");
            Directory.CreateDirectory(target);
            File.WriteAllText(file, "original");
            void Stage(bool valid) =>
                Machine.StageZapret(
                    home.FullName,
                    folder => File.WriteAllText(Path.Combine(folder, "example.txt"), "verified"),
                    _ => valid
                );
            try
            {
                Stage(false);
                throw new InvalidOperationException("Accepted unverified package");
            }
            catch (InvalidDataException) { }
            Expect(
                File.ReadAllText(file) == "original" && home.GetDirectories().Length == 1,
                "failed staging leaves working files alone"
            );
            Stage(true);
            Expect(
                File.ReadAllText(file) == "verified" && home.GetDirectories().Length == 1,
                "new complete package replaces only the intended version"
            );
            var nested = Directory.CreateDirectory(Path.Combine(target, "unexpected"));
            try
            {
                Machine.DeleteZapretFolder(target);
                throw new InvalidOperationException("Unexpected recursive deletion");
            }
            catch (InvalidDataException) { }
            Expect(File.Exists(file), "refuse unexpected folder contents before deleting files");
            nested.Delete();
            string busy = Path.Combine(target, "busy.dll");
            using (var handle = File.Create(busy))
            {
                try
                {
                    Machine.DeleteZapretFolder(target);
                    throw new InvalidOperationException("Deleted an active package");
                }
                catch (IOException) { }
                Expect(File.Exists(file), "a locked component prevents partial removal");
            }
            Machine.DeleteZapretFolder(target);
            Expect(!Directory.Exists(target), "remove managed flat folder");
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }
}
