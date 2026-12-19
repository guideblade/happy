using Microsoft.Win32;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestEditorStartup()
    {
        // Exercise registration in a temporary key outside Windows startup.
        string path = @"Software\Happy.Tests." + Guid.NewGuid().ToString("N");
        var folder = Directory.CreateTempSubdirectory("Happy sign in ");
        string exe = Path.Combine(folder.FullName, "Happy.exe");
        var startup = new EditorStartup(path, exe);
        try
        {
            Expect(startup.Status() == StartupStatus.Off, "startup defaults to off");
            Fails<IOException>(
                () => startup.SetEnabled(true),
                "no registration for a missing editor"
            );
            File.WriteAllBytes(exe, []);
            using var key = Registry.CurrentUser.CreateSubKey(path, true, RegistryOptions.Volatile);
            key.SetValue("Other", "unchanged");
            startup.Upgrade();
            Expect(startup.Status() == StartupStatus.Off, "upgrade respects disabled startup");
            startup.SetEnabled(true);
            startup.SetEnabled(true);
            Expect(startup.Status() == StartupStatus.On, "startup enabled");
            Expect(
                key.GetValue("Happy") as string == $"\"{exe}\" --sign-in"
                    && key.GetValueKind("Happy") == RegistryValueKind.String,
                "sign-in starts the quoted editor in the tray"
            );
            key.SetValue("Happy", $"\"{exe}\"");
            Expect(startup.Status() == StartupStatus.On, "recognize legacy registration");
            startup.Upgrade();
            Expect(
                key.GetValue("Happy") as string == $"\"{exe}\" --sign-in",
                "upgrade legacy entry"
            );
            startup.SetEnabled(false);
            startup.SetEnabled(false);
            Expect(startup.Status() == StartupStatus.Off, "startup disabled");
            Expect(key.GetValue("Other") as string == "unchanged", "other entries preserved");

            string other = $"\"{exe}\" --other";
            key.SetValue("Happy", other);
            startup.Upgrade();
            Expect(startup.Status() == StartupStatus.Conflict, "startup name conflict");
            Fails<IOException>(() => startup.SetEnabled(true), "no replacing another command");
            Fails<IOException>(() => startup.SetEnabled(false), "no removing another command");
            Expect(key.GetValue("Happy") as string == other, "conflicting command preserved");
            key.SetValue("Happy", $"\"{exe}\"", RegistryValueKind.ExpandString);
            Expect(startup.Status() == StartupStatus.Conflict, "reject expandable commands");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
            File.Delete(exe);
            folder.Delete();
        }
    }
}
