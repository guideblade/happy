namespace Happy.Core;

internal static class ListInbox
{
    static readonly string FileName = Path.Combine(PolicyStore.Home, "domain-checks.bin");

    internal static Dictionary<string, ListResult> Load()
    {
        try
        {
            if (!File.Exists(FileName))
                return [];
            var bytes = ProtectedData.Unprotect(
                File.ReadAllBytes(FileName),
                null,
                DataProtectionScope.CurrentUser
            );
            return JsonSerializer.Deserialize<Dictionary<string, ListResult>>(bytes) ?? [];
        }
        catch
        {
            return [];
        }
    }

    internal static void Save(Dictionary<string, ListResult> data)
    {
        PolicyStore.Write(FileName, JsonSerializer.SerializeToUtf8Bytes(data));
    }
}
