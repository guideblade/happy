namespace Happy.Desktop;

// The view owns controls and selection. The writer owns cloning, storage and
// compilation. Never send a WPF control or an edited live document to a worker.
internal sealed class PolicyEditor(
    Action<Policy, Policy> save,
    Func<Policy, IReadOnlyDictionary<string, Subscription>, Policy> publish,
    Func<Policy, string> token
)
{
    internal sealed record Result(Policy Document, CompiledPolicy? Plan);

    readonly SemaphoreSlim writer = new(1, 1);

    internal async Task<Result> Edit(Policy previous, Action<Policy> update)
    {
        await writer.WaitAsync();
        try
        {
            var next = await Task.Run(() =>
                JsonSerializer.Deserialize<Policy>(previous.Serialize())!
            );
            // Edits can read selections in the dialog. Resume on its dispatcher.
            update(next);
            return await Task.Run(() =>
            {
                save(next, previous);
                return new Result(next, next.Compile());
            });
        }
        finally
        {
            writer.Release();
        }
    }

    internal async Task<Result> Catalogs(
        Policy previous,
        IReadOnlyDictionary<string, Subscription> updates
    )
    {
        await writer.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                var next = publish(previous, updates);
                // A concurrent manual edit may have won while the fetch was in flight.
                return new Result(next, token(previous) == token(next) ? null : next.Compile());
            });
        }
        finally
        {
            writer.Release();
        }
    }
}
