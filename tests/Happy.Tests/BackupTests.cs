namespace Happy.Tests;

internal static partial class Tests
{
    static void TestSubscriptionRevisions()
    {
        string selected = $"vless://{Guid.NewGuid()}@one.example.com:443?security=tls#original";
        string other = $"vless://{Guid.NewGuid()}@two.example.com:443?security=tls#other";
        string added = other.Replace("two.example.com", "three.example.com");
        var p = new Policy();
        string key = p.Put(null, "One", selected);
        var original = Subscription.Parse(selected + "\n" + other);
        original.RefreshHours = 1;
        p.Feeds[key] = original;
        var revision = Engine.Revision(p);
        var scope = p.Scope;
        var renamed = Subscription.Parse(added + "\n" + selected.Replace("#original", "#new"));
        p.Feeds[key] = renamed.RefreshCatalog(original, selected);
        Expect(p.Feeds[key].Selected(selected)?.Name == "new", "rename preserves connection");
        Expect(
            p.Feeds[key].RefreshHours == 1 && p.Feeds[key].Nodes[0].Data == added,
            "new catalog and schedule"
        );
        Expect(
            Engine.Revision(p) == revision && p.Scope == scope,
            "list and order do not require approval"
        );
        var different = Subscription.Parse(
            selected.Replace("#original", "&sni=changed.example.com#new") + "\n" + added
        );
        // First replacement and a second refresh of the pending replacement.
        for (int i = 0; i < 2; i++)
        {
            p.Feeds[key] = different.RefreshCatalog(p.Feeds[key], selected);
            p = JsonSerializer.Deserialize<Policy>(p.Serialize())!;
            p.Validate();
            Expect(
                p.Feeds[key].Selected(selected) == null && p.Profiles[key] == selected,
                "changed TLS requires review"
            );
            Expect(p.Feeds[key].RoutingBaseline is { RoutingBaseline: null }, "bounded baseline");
            Expect(
                p.Scope == scope && Engine.Revision(p) == revision,
                "no hidden activation on restart"
            );
        }
        var gateway = SampleGateway;
        var reports = new BatchReport(1);
        Happy
            .Desktop.ServerPing.MeasureAll(
                key,
                [new Node { Data = added }],
                selected,
                new("ON", "READY", gateway, false),
                reports,
                CancellationToken.None,
                PingGateway.ApprovedAlternatives(p)
            )
            .GetAwaiter()
            .GetResult();
        Expect(
            reports.Results[0].Reason == Happy.Desktop.ServerPing.Failure.SelectFirst,
            "unapproved endpoint is skipped before probing"
        );
        var plan = Engine.Plan(p, ping: gateway).Router;
        Expect(
            plan.Contains("two.example.com") && !plan.Contains("three.example.com"),
            "retains only approved destinations"
        );
        p.Rules.Add(new Rule("Exact host", "web.example.com", "Direct"));
        Expect(
            p.Scope == scope && Engine.Revision(p) != revision,
            "rules stay eligible for rule-only access"
        );
        p.Rules.Clear();
        p.Put(key, "One", added);
        p.Feeds[key] = p.Feeds[key].ForSelection();
        Expect(
            p.Scope != scope && Engine.Revision(p) != revision,
            "explicit selection changes approval scope"
        );
        plan = Engine.Plan(p, ping: gateway).Router;
        Expect(
            !plan.Contains("two.example.com") && plan.Contains("three.example.com"),
            "approved selection adopts new destinations"
        );
    }

    static void TestUserBackups()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var home = temp.FullName;
            string backups = Path.Combine(home, "Backups");
            string[] Snapshots(string type) =>
                Directory
                    .GetDirectories(Path.Combine(backups, type))
                    .Order(StringComparer.Ordinal)
                    .ToArray();
            UserBackups.Capture(home, true);
            Expect(!Directory.Exists(backups), "first install leaves no empty backup");
            Directory.CreateDirectory(Path.Combine(home, "Updates"));
            File.WriteAllText(Path.Combine(home, "Updates", "mode.txt"), "Check");
            const string legacyOptIn = @"Updates\early-updates.txt";
            File.WriteAllText(Path.Combine(home, legacyOptIn), "True");
            File.WriteAllText(Path.Combine(home, "Updates", "hide-release-notes.txt"), "True");
            File.WriteAllText(Path.Combine(home, "Updates", "installer.exe"), "ignored");
            File.WriteAllText(Path.Combine(home, "other.txt"), "ignored");
            File.WriteAllText(Path.Combine(home, "accent.txt"), "#25B7F5");
            File.WriteAllText(Path.Combine(home, "snow.txt"), "False");
            File.WriteAllText(Path.Combine(home, "log-retention.txt"), "60");
            File.WriteAllText(Path.Combine(home, "log-recording.txt"), "Always 15");
            Directory.CreateDirectory(Path.Combine(home, "Logs"));
            File.WriteAllText(Path.Combine(home, "Logs", "00.jsonl"), "private");
            var policy = Path.Combine(home, "policy.bin");
            var encrypted = ProtectedData.Protect(
                "sample"u8.ToArray(),
                null,
                DataProtectionScope.CurrentUser
            );
            File.WriteAllBytes(policy, encrypted);
            UserBackups.Capture(home, true);
            var first = Snapshots("Updates").Single();
            Expect(
                File.ReadAllBytes(Path.Combine(first, "policy.bin")).SequenceEqual(encrypted),
                "backup preserves exact ciphertext"
            );
            Expect(
                File.ReadAllText(Path.Combine(first, "Updates", "mode.txt")) == "Check"
                    && !File.Exists(Path.Combine(first, legacyOptIn))
                    && File.ReadAllText(Path.Combine(first, "Updates", "hide-release-notes.txt"))
                        == "True"
                    && File.ReadAllText(Path.Combine(first, "snow.txt")) == "False"
                    && File.ReadAllText(Path.Combine(first, "log-retention.txt")) == "60"
                    && File.ReadAllText(Path.Combine(first, "log-recording.txt")) == "Always 15"
                    && !Directory.Exists(Path.Combine(first, "Logs"))
                    && Directory.GetFiles(first, "*", SearchOption.AllDirectories).Length == 7,
                "only user settings are included"
            );
            Expect(
                new DirectoryInfo(first).GetAccessControl().AreAccessRulesProtected,
                "backup ACL is private"
            );
            for (int i = 0; i < 6; i++)
            {
                File.WriteAllText(policy, $"version-{i}");
                UserBackups.Capture(home, false);
            }
            var saved = Snapshots("Policies");
            Expect(
                saved.Length == 5
                    && File.ReadAllText(Path.Combine(saved[0], "policy.bin")) == "version-1"
                    && Directory.GetFiles(saved[^1]).Length == 1,
                "five most recent policies"
            );
            using (File.Open(policy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Fails<IOException>(
                    () => UserBackups.Capture(home, true),
                    "cannot back up locked settings"
                );
            Expect(
                Snapshots("Updates").Single() == first && File.ReadAllText(policy) == "version-5",
                "failure preserves source and recovery points"
            );
            string unrelated = Directory
                .CreateDirectory(Path.Combine(backups, "Updates", "unrelated"))
                .FullName;
            // Simulate a snapshot from before early updates became machine-wide.
            File.WriteAllText(Path.Combine(first, legacyOptIn), "True");
            for (int i = 0; i < 5; i++)
            {
                File.WriteAllText(policy, $"app-{i}");
                UserBackups.Capture(home, true);
            }
            Expect(
                Snapshots("Updates").Length == 6
                    && Directory.Exists(unrelated)
                    && File.Exists(Path.Combine(home, legacyOptIn))
                    && !Directory.Exists(first),
                "prune only managed app snapshots"
            );
            Expect(
                Snapshots("Policies").SequenceEqual(saved),
                "app updates preserve policy history"
            );
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
