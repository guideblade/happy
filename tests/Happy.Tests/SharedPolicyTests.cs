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
            var imported = Path.Combine(temp.FullName, "controller");
            PolicyStore.Prepare(imported);
            File.WriteAllText(Path.Combine(folder, "unrelated.txt"), "never migrate");
            File.Copy(file, Path.Combine(folder, "policy.1.bin"));
            SharedPolicy.ImportShared(folder, imported);
            Expect(
                SharedPolicy.Load(imported).Serialize().SequenceEqual(seed.Serialize())
                    && File.Exists(Path.Combine(imported, "policy.1.bin"))
                    && !File.Exists(Path.Combine(imported, "unrelated.txt"))
                    && File.ReadAllBytes(Path.Combine(imported, "installation.bin"))
                        .SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "installation.bin"))),
                "controller migration preserves policy, recovery and registration only"
            );
            Fails<IOException>(
                () => SharedPolicy.ImportShared(folder, imported),
                "a second import must not replace controller settings"
            );
            var access = new DirectoryInfo(imported).GetAccessControl();
            Expect(
                access.AreAccessRulesProtected
                    && !access
                        .GetSecurityDescriptorSddlForm(
                            System.Security.AccessControl.AccessControlSections.Access
                        )
                        .Contains(";;;BU)"),
                "controller directory excludes inherited and local users grants"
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
            CatalogRecovery(Path.Combine(temp.FullName, "catalogs"), endpoint);
            Task.Run(() => TestPolicyEditor(Path.Combine(temp.FullName, "writer"), endpoint))
                .GetAwaiter()
                .GetResult();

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

    static void CatalogRecovery(string folder, string endpoint)
    {
        PolicyStore.Prepare(folder);
        const string source = "https://feed.example.test/demo";
        Subscription Feed(string data, int hours)
        {
            var feed = Subscription.Parse(data);
            feed.Source = source;
            feed.RefreshHours = 1;
            feed.Updated = DateTime.UnixEpoch.AddHours(hours);
            return feed;
        }
        var seed = new Policy();
        string key = seed.Put(null, "Fixture", endpoint);
        seed.Feeds[key] = Feed(endpoint, 0);
        seed.Rules.Add(new("Exact host", "removed.test", "Block"));
        SharedPolicy.Initialize(folder, seed);
        Policy Read() => SharedPolicy.Load(folder);
        Policy Copy(Policy old) => JsonSerializer.Deserialize<Policy>(old.Serialize())!;
        var initial = Read();
        var stale = SharedPolicy.ReviewToken(initial);
        var edited = Copy(initial);
        edited.Rules.Clear();
        SharedPolicy.Save(folder, edited, initial);
        Fails<IOException>(
            () => SharedPolicy.LockReviewed(folder, stale).Dispose(),
            "a stale reviewed document cannot be applied"
        );
        var token = SharedPolicy.ReviewToken(edited);
        var revision = Engine.Revision(edited);
        var scope = edited.Scope;
        var backup = Path.Combine(folder, "policy.1.bin");
        var saved = File.ReadAllBytes(backup);
        var editInProgress = Read();
        var current = Read();
        string replacement = endpoint.Replace("192.0.2.1", "192.0.2.2");
        Policy Refresh(Policy previous, string server, int hour)
        {
            var feed = Feed(server, hour)
                .RefreshCatalog(previous.Feeds[key], previous.Profiles[key]);
            return SharedPolicy.SaveCatalogs(
                folder,
                previous,
                new Dictionary<string, Subscription> { [key] = feed }
            );
        }
        const int week = 7 * 24;
        for (int i = 1; i <= week; i++)
            current = Refresh(current, i < week ? endpoint : replacement, i);
        var loaded = Read();
        using (SharedPolicy.LockReviewed(folder, token))
            Expect(
                File.ReadAllBytes(backup).SequenceEqual(saved)
                    && !File.Exists(Path.Combine(folder, "policy.2.bin"))
                    && !SharedPolicy.HasChanged(folder, editInProgress)
                    && SharedPolicy.HasCatalogChanges(folder, editInProgress)
                    && !SharedPolicy.HasCatalogChanges(folder, current)
                    && SharedPolicy.ReviewToken(loaded) == token
                    && loaded.Profiles[key] == endpoint
                    && loaded.Feeds[key].Nodes.Single().Data == replacement
                    && loaded.Feeds[key].RoutingBaseline?.Selected(endpoint) != null
                    && Engine.Revision(loaded) == revision
                    && loaded.Scope == scope,
                "a week of hourly refreshes and a changed catalog preserve approval and undo"
            );
        Fails<IOException>(
            () => Refresh(editInProgress, endpoint, week + 1),
            "stale refresh cannot overwrite the newer catalog"
        );
        var renamed = Copy(editInProgress);
        renamed.Names[key] = "Renamed";
        SharedPolicy.Save(folder, renamed, editInProgress);
        Expect(
            renamed.Feeds[key].Nodes.Single().Data == replacement,
            "an in-flight user edit merges the latest catalog"
        );
        current = Refresh(loaded, endpoint, week + 2);
        Expect(current.Names[key] == "Renamed", "late fetch keeps an unrelated user edit");
        var restored = SharedPolicy.Restore(folder, 2, current);
        Expect(
            restored.Rules.SequenceEqual(initial.Rules)
                && Read().Rules.SequenceEqual(initial.Rules)
                && restored.Feeds[key].Nodes.Single().Data == endpoint,
            "restore a deleted rule after repeated refreshes"
        );
        Fails<IOException>(
            () => SharedPolicy.Restore(folder, 1, current),
            "stale restore cannot replace another edit"
        );
        var undoRestore = SharedPolicy.Restore(folder, 1, restored);
        Expect(
            undoRestore.Rules.Count == 0 && undoRestore.Names[key] == "Renamed",
            "restore preserves displaced edits"
        );
        var path = Path.Combine(folder, "catalogs.bin");
        current = Refresh(undoRestore, replacement, week + 3);
        Expect(
            !Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(replacement),
            "shared catalog does not store plaintext credentials"
        );
        var schedule = Copy(current);
        schedule.Feeds[key].RefreshHours = 3;
        SharedPolicy.Save(folder, schedule, current);
        Expect(
            Read().Feeds[key].RefreshHours == 3
                && Read().Feeds[key].Nodes.Single().Data == replacement,
            "a user schedule edit keeps the refreshed picker"
        );
        File.WriteAllBytes(path, [1, 2, 3]);
        loaded = Read();
        Expect(
            loaded.Profiles[key] == endpoint
                && loaded.Feeds[key].Nodes.Single().Data == endpoint
                && loaded.Scope == current.Scope,
            "damaged cache leaves approved routing intact"
        );
        var changed = Copy(loaded);
        changed.Feeds[key].Source = source + "/other";
        SharedPolicy.Save(folder, changed, loaded);
        Fails<IOException>(
            () => Refresh(loaded, replacement, week + 4),
            "do not publish a result for an obsolete subscription source"
        );
        foreach (bool registration in new[] { true, false })
        {
            var previous = Read();
            var next = Copy(previous);
            if (registration)
                next.Feeds[key].Registered = true;
            else
                next.Profiles[key] = replacement;
            var late = previous.Feeds[key].ForSelection();
            SharedPolicy.Save(folder, next, previous);
            Fails<IOException>(
                () =>
                    SharedPolicy.SaveCatalogs(
                        folder,
                        previous,
                        new Dictionary<string, Subscription> { [key] = late }
                    ),
                registration ? "obsolete device consent" : "obsolete selected server"
            );
        }
        using (var claim = SharedPolicy.TryClaimRefresh(folder, source, false))
        using (var other = SharedPolicy.TryClaimRefresh(folder, source, true))
            Expect(
                claim != null
                    && other != null
                    && SharedPolicy.TryClaimRefresh(folder, source, false) == null,
                "only one active refresh per source and registration state"
            );
        using var again = SharedPolicy.TryClaimRefresh(folder, source, false);
        Expect(again != null, "disposing the claim releases the next refresh");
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
