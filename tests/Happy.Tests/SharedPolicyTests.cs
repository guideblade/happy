using System.Security.Cryptography;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestSharedPolicy()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string folder = Path.Combine(temp.FullName, "shared");
            PolicyStore.Prepare(folder);
            string file = Path.Combine(folder, "policy.bin");
            Fails<FileNotFoundException>(
                () => SharedPolicy.Load(folder),
                "missing machine policy never opens a private Block policy"
            );

            const string work = "S-1-5-21-1-2-3-1001";
            const string other = "S-1-5-21-1-2-3-1002";
            const string endpoint =
                "vless://00000000-0000-4000-8000-000000000001@192.0.2.1:443?security=tls&sni=example.com";
            var seed = new Policy();
            string vpn = seed.Put(null, "Primary", endpoint);
            seed.UserDefaults[other] = "Block";
            seed.Rules =
            [
                new("Domain", "example.org", "Block"),
                new("App", SampleApplication, "Direct", work),
            ];
            string home = Directory.CreateDirectory(Path.Combine(temp.FullName, "legacy")).FullName;

            Fails<InvalidOperationException>(
                () => PolicyStore.Migrate(folder, home, Engine.Revision(seed)),
                "refuse unrelated empty profile"
            );
            byte[] device = RandomNumberGenerator.GetBytes(32);
            void Legacy(string name, byte[] data) =>
                File.WriteAllBytes(
                    Path.Combine(home, name),
                    ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser)
                );
            Legacy("policy.bin", seed.Serialize());
            Legacy("installation.bin", device);
            PolicyStore.Migrate(folder, home, Engine.Revision(seed));
            Expect(
                SharedPolicy.Load(folder).Serialize().SequenceEqual(seed.Serialize())
                    && ProtectedData
                        .Unprotect(
                            File.ReadAllBytes(Path.Combine(folder, "installation.bin")),
                            null,
                            DataProtectionScope.LocalMachine
                        )
                        .SequenceEqual(device)
                    && ProtectedData
                        .Unprotect(
                            File.ReadAllBytes(Path.Combine(home, "policy.bin")),
                            null,
                            DataProtectionScope.CurrentUser
                        )
                        .SequenceEqual(seed.Serialize()),
                "import preserves the policy, registration and personal original"
            );
            var clean = Path.Combine(temp.FullName, "clean");
            PolicyStore.Prepare(clean);
            PolicyStore.Migrate(clean, Path.Combine(temp.FullName, "missing"), null);
            Expect(
                SharedPolicy.Load(clean).DefaultRoute == "Block",
                "clean install retains safe default"
            );
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
            var original = File.ReadAllBytes(file);
            SharedPolicy.Initialize(folder, new Policy());
            var first = SharedPolicy.Load(folder);
            Expect(
                File.ReadAllBytes(file).SequenceEqual(original)
                    && first.Profiles[vpn] == endpoint
                    && first.DefaultFor(work) == vpn
                    && first.DefaultFor(other) == "Block"
                    && first.Rules.SequenceEqual(seed.Rules),
                "another account cannot reseed shared routes, inherited defaults or exceptions"
            );
            Expect(
                !Encoding.UTF8.GetString(original).Contains(endpoint),
                "shared policy does not store the VPN credential in plaintext"
            );
            Expect(!SharedPolicy.HasChanged(folder, first), "freshly opened editor is current");

            var second = SharedPolicy.Load(folder);
            var grouped = JsonSerializer.Deserialize<Policy>(first.Serialize())!;
            grouped.Organize(null, "Team", [grouped.Rules[0]]);
            SharedPolicy.Save(folder, grouped, first);
            Expect(
                grouped.Id == second.Id
                    && SharedPolicy.HasChanged(folder, second)
                    && !SharedPolicy.HasChanged(folder, grouped),
                "editors see changes even when the routing revision is unchanged"
            );
            Fails<IOException>(
                () => SharedPolicy.Save(folder, new Policy(), second),
                "stale editor cannot replace another account's edits"
            );
            Expect(
                SharedPolicy.Load(folder).Groups.Single().Name == "Team"
                    && File.ReadAllBytes(Path.Combine(folder, "policy.1.bin"))
                        .SequenceEqual(original),
                "stale save preserves both the new group and the previous encrypted snapshot"
            );
            CompetingPolicyWrites(folder);

            File.WriteAllBytes(file, [1, 2, 3]);
            Fails<CryptographicException>(
                () => SharedPolicy.Load(folder),
                "corrupt machine policy cannot silently reset to local settings"
            );
            Fails<CryptographicException>(
                () => SharedPolicy.Initialize(folder, new Policy()),
                "another setup cannot replace a corrupt policy"
            );
            Expect(File.ReadAllBytes(file).Length == 3, "corrupt data retained for recovery");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    static void CompetingPolicyWrites(string folder)
    {
        var first = SharedPolicy.Load(folder);
        var second = SharedPolicy.Load(folder);
        int saved = 0;
        void TrySave(Policy previous, string route)
        {
            var edit = JsonSerializer.Deserialize<Policy>(previous.Serialize())!;
            edit.DefaultRoute = route;
            try
            {
                SharedPolicy.Save(folder, edit, previous);
                Interlocked.Increment(ref saved);
            }
            catch (IOException e) when (e.Message == SharedPolicy.ChangedMessage) { }
        }
        Parallel.Invoke(() => TrySave(first, "Block"), () => TrySave(second, "Direct"));
        var current = SharedPolicy.Load(folder);
        Expect(
            saved == 1
                && current.DefaultRoute is "Block" or "Direct"
                && current.Rules.SequenceEqual(first.Rules)
                && current.Groups.Single().Name == "Team",
            "one competing edit wins without losing unrelated policy data"
        );
    }
}
