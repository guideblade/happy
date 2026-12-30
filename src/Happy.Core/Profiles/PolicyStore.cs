using System.Security.AccessControl;
using System.Security.Principal;

namespace Happy.Core;

internal static class PolicyStore
{
    public static readonly string Home = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RouteLock"
    );

    internal const string ChangedMessage = SharedPolicy.ChangedMessage;
    internal static readonly string SharedHome = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "Happy Controller Routing"
    );

    public static Policy Load() => SharedPolicy.Load(SharedHome);

    internal static bool HasChanged(Policy current) => SharedPolicy.HasChanged(SharedHome, current);

    public static void Save(Policy next, Policy previous) =>
        SharedPolicy.Save(SharedHome, next, previous);

    internal static string ReviewToken(Policy policy) => SharedPolicy.ReviewToken(policy);

    internal static IDisposable LockReviewed(string token) =>
        SharedPolicy.LockReviewed(SharedHome, token);

    internal static Policy Restore(int number, Policy previous) =>
        SharedPolicy.Restore(SharedHome, number, previous);

    internal static bool HasCatalogChanges(Policy current) =>
        SharedPolicy.HasCatalogChanges(SharedHome, current);

    internal static Policy SaveCatalogs(
        Policy previous,
        IReadOnlyDictionary<string, Subscription> updates
    ) => SharedPolicy.SaveCatalogs(SharedHome, previous, updates);

    internal static IDisposable? TryClaimRefresh(string source, bool registered) =>
        SharedPolicy.TryClaimRefresh(SharedHome, source, registered);

    static DirectorySecurity ControllerAcl(SecurityIdentifier controller)
    {
        if (!Rule.ValidAccount(controller.Value))
            throw new ArgumentException("Expected a Windows account.");
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        foreach (
            var role in new[]
            {
                WellKnownSidType.LocalSystemSid,
                WellKnownSidType.BuiltinAdministratorsSid,
            }
        )
            acl.AddAccessRule(
                new FileSystemAccessRule(
                    new SecurityIdentifier(role, null),
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                )
            );
        acl.AddAccessRule(
            new FileSystemAccessRule(
                controller,
                FileSystemRights.ReadAndExecute | FileSystemRights.CreateFiles,
                AccessControlType.Allow
            )
        );
        acl.AddAccessRule(
            new FileSystemAccessRule(
                controller,
                FileSystemRights.Modify,
                InheritanceFlags.ObjectInherit,
                PropagationFlags.InheritOnly,
                AccessControlType.Allow
            )
        );
        return acl;
    }

    internal static void Prepare(string folder, SecurityIdentifier? controller = null)
    {
        if (Directory.Exists(folder))
            throw new IOException();
        using var user = WindowsIdentity.GetCurrent();
        var acl = ControllerAcl(controller ?? user.User!);
        if (controller != null)
            acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        new DirectoryInfo(folder).Create(acl);
    }

    internal static bool VerifyRouting(string folder, SecurityIdentifier controller)
    {
        var directory = new DirectoryInfo(folder);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return false;
        var acl = directory.GetAccessControl();
        return acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
            && (
                owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
            )
            && acl.GetSecurityDescriptorSddlForm(AccessControlSections.Access)
                == ControllerAcl(controller)
                    .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
    }

    // Import only during Setup. Never fall back to a personal policy on login.
    internal static void Migrate(string folder, string home, string? activeRevision)
    {
        byte[]? Legacy(string name)
        {
            try
            {
                return ProtectedData.Unprotect(
                    File.ReadAllBytes(Path.Combine(home, name)),
                    null,
                    DataProtectionScope.CurrentUser
                );
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }
        var bytes = Legacy("policy.bin");
        var seed =
            bytes == null
                ? new Policy()
                : JsonSerializer.Deserialize<Policy>(bytes) ?? throw new InvalidDataException();
        seed.Validate();
        if (activeRevision != null && activeRevision != Engine.Revision(seed))
            throw new InvalidOperationException(
                "Run Setup from the account that owns the active routing policy."
            );
        var device = Legacy("installation.bin") ?? RandomNumberGenerator.GetBytes(32);
        try
        {
            if (device.Length != 32)
                throw new InvalidDataException();
            using var file = File.Open(
                Path.Combine(folder, "installation.bin"),
                FileMode.CreateNew,
                FileAccess.Write
            );
            file.Write(ProtectedData.Protect(device, null, DataProtectionScope.LocalMachine));
            file.Flush(true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(device);
        }
        SharedPolicy.Initialize(folder, seed);
        if (!SharedPolicy.Load(folder).Serialize().SequenceEqual(seed.Serialize()))
            throw new InvalidDataException();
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
