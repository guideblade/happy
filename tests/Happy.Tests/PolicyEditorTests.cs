using System.Collections.Concurrent;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static async Task TestPolicyEditor(string folder, string endpoint)
    {
        PolicyStore.Prepare(folder);
        var initial = new Policy();
        var key = initial.Put(null, "Work", endpoint);
        var feed = Subscription.Parse(endpoint);
        feed.Source = "https://feed.example.test/work";
        initial.Feeds[key] = feed;
        SharedPolicy.Initialize(folder, initial);
        var original = SharedPolicy.Load(folder);
        var originalToken = SharedPolicy.ReviewToken(original);

        var operations = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var timeout = TimeSpan.FromSeconds(8);
        var writer = new PolicyEditor(
            (next, previous) =>
            {
                operations.Enqueue(next.Names[key]);
                if (started.TrySetResult() && !release.Wait(timeout))
                    throw new TimeoutException("Blocked policy writer did not resume.");
                SharedPolicy.Save(folder, next, previous);
            },
            (previous, updates) =>
            {
                operations.Enqueue("catalog");
                return SharedPolicy.SaveCatalogs(folder, previous, updates);
            },
            SharedPolicy.ReviewToken
        );
        Task<PolicyEditor.Result> Refresh(Policy previous, int hour)
        {
            var response = Subscription.Parse(endpoint);
            response.Updated = DateTime.UnixEpoch.AddHours(hour);
            response.Source = feed.Source;
            var update = response.RefreshCatalog(previous.Feeds[key], endpoint);
            return writer.Catalogs(
                previous,
                new Dictionary<string, Subscription> { [key] = update }
            );
        }

        var edit = writer.Edit(original, next => next.Names[key] = "Renamed");
        Task<PolicyEditor.Result> stale,
            refresh;
        try
        {
            await started.Task.WaitAsync(timeout);
            stale = writer.Edit(original, next => next.Names[key] = "Stale");
            refresh = Refresh(original, 1);
            Expect(
                !edit.IsCompleted
                    && !stale.IsCompleted
                    && !refresh.IsCompleted
                    && operations.SequenceEqual(["Renamed"])
                    && SharedPolicy.ReviewToken(SharedPolicy.Load(folder)) == originalToken
                    && original.Names[key] == "Work",
                "a blocked save leaves the caller responsive and both snapshots unchanged"
            );
        }
        finally
        {
            release.Set();
        }
        var saved = await edit.WaitAsync(timeout);
        var merged = await refresh.WaitAsync(timeout);
        var failure = Fails<IOException>(
            () => stale.GetAwaiter().GetResult(),
            "a queued edit must not overwrite a preceding save"
        );
        Expect(
            failure.Message == SharedPolicy.ChangedMessage
                && operations.SequenceEqual(["Renamed", "Stale", "catalog"])
                && saved.Document.Names[key] == "Renamed"
                && saved.Plan?.Revision == Engine.Revision(saved.Document)
                && merged.Document.Names[key] == "Renamed"
                && merged.Plan?.Revision == saved.Plan?.Revision
                && merged.Document.Feeds[key].LastChecked == DateTime.UnixEpoch.AddHours(1),
            "the writer runs in order and recompiles a refresh rebased onto a manual edit"
        );
        var staleCatalog = Refresh(original, 2);
        var latest = await Refresh(merged.Document, 3).WaitAsync(timeout);
        Fails<IOException>(
            () => staleCatalog.GetAwaiter().GetResult(),
            "a delayed provider response cannot replace a newer catalog"
        );
        Expect(
            latest.Plan == null
                && SharedPolicy.ReviewToken(latest.Document)
                    == SharedPolicy.ReviewToken(saved.Document)
                && SharedPolicy.Load(folder).Feeds[key].LastChecked
                    == DateTime.UnixEpoch.AddHours(3),
            "catalog-only updates reuse the installed comparison plan"
        );
    }
}
