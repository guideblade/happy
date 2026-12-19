namespace Happy.Core;

// Checks stay in the inbox until the user approves them or the individual
// list has standing approval. Neither path commands the running router.
internal sealed record ListResult(
    string Previous,
    DateTime Checked,
    string Hash,
    int Skipped,
    string[]? Changes
)
{
    public string? SkippedHash { get; init; }

    public static ListResult Compare(DomainList original, DomainList download, DateTime now) =>
        new(
            original.Hash,
            now,
            download.Hash,
            download.Skipped,
            original.Entries.SequenceEqual(download.Entries) ? null : download.Entries
        );

    public bool Matches(DomainList list) => Previous == list.Hash;

    public bool CanAcceptAutomatically(DomainList list) =>
        list.TrustUpdates
        && list.Enabled
        && list.Source != ""
        && Changes != null
        && SkippedHash == null
        && Matches(list);

    public static bool Due(DomainList list, ListResult? result, DateTime now)
    {
        var last = result != null && result.Matches(list) ? result.Checked : list.Fetched;
        return list.Enabled
            && list.Daily
            && list.Source != ""
            && now - last >= TimeSpan.FromDays(1);
    }

    public DomainList Approved(DomainList list)
    {
        if (!Matches(list) || Changes == null)
            throw new Exception("Check this subscription again before approving.");
        var copy = JsonSerializer.Deserialize<DomainList>(
            JsonSerializer.SerializeToUtf8Bytes(list)
        )!;
        copy.Entries = Changes;
        copy.Fetched = Checked;
        copy.Hash = Hash;
        copy.Skipped = Skipped;
        return copy;
    }
}
