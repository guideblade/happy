using System.Security.Principal;
using Microsoft.Win32;

namespace Happy.Platform;

internal sealed partial record AppScope
{
    static Locations Discover()
    {
        List<(string, AppScope)> users = [];
        List<string> common =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ];
        try
        {
            using var profiles = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"
            );
            if (profiles?.GetValue("Public") is string shared)
                common.Add(shared);
            foreach (string key in profiles?.GetSubKeyNames() ?? [])
            {
                if (
                    !key.StartsWith("S-1-5-21-", StringComparison.Ordinal)
                    && !key.StartsWith("S-1-12-1-", StringComparison.Ordinal)
                )
                    continue;
                try
                {
                    var sid = new SecurityIdentifier(key);
                    using var profile = profiles!.OpenSubKey(key);
                    if (profile?.GetValue("ProfileImagePath") is not string root)
                        continue;
                    string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
                    try
                    {
                        string account = sid.Translate(typeof(NTAccount)).Value;
                        name = account.StartsWith(
                            Environment.MachineName + "\\",
                            StringComparison.OrdinalIgnoreCase
                        )
                            ? account[(account.IndexOf('\\') + 1)..]
                            : account;
                    }
                    catch (IdentityNotMappedException) { }
                    catch (SystemException) { }
                    users.Add((root, new(sid.Value, name)));
                }
                catch (Exception ex)
                    when (ex
                            is ArgumentException
                                or IOException
                                or UnauthorizedAccessException
                                or System.Security.SecurityException
                    ) { }
            }
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            ) { }
        return new(common, users);
    }
}
