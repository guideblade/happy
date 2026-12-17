namespace Happy.Core;

internal static class PolicyStore
{
    public static readonly string Home = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RouteLock"
    );
    public static readonly string FileName = Path.Combine(Home, "policy.bin");

    public static Policy Load()
    {
        if (!File.Exists(FileName))
            return new();
        var p = JsonSerializer.Deserialize<Policy>(
            ProtectedData.Unprotect(
                File.ReadAllBytes(FileName),
                null,
                DataProtectionScope.CurrentUser
            )
        )!;
        p.Validate();
        return p;
    }

    public static void Save(Policy policy)
    {
        policy.Validate();
        var bytes = policy.Serialize();
        try
        {
            UserBackups.Capture(Home, update: false);
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            )
        {
            throw new IOException(
                "Could not back up your routes. Check disk space and folder permissions.",
                e
            );
        }
        Write(FileName, bytes);
    }

    internal static void Write(string path, byte[] plaintext)
    {
        Directory.CreateDirectory(Home);
        string tmp = Path.Combine(Home, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(
                tmp,
                ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser)
            );
            File.Move(tmp, path, true);
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}
