using Microsoft.Win32;

namespace Happy.Platform;

internal enum StartupStatus
{
    Off,
    On,
    Conflict,
    Unavailable,
}

// This preference belongs to the signed-in user. The router has its own boot policy.
internal sealed class EditorStartup(string keyPath, string executable)
{
    const string ValueName = "Happy";
    internal const string Argument = "--sign-in";
    string LegacyCommand => $"\"{executable}\"";
    string Command => $"{LegacyCommand} {Argument}";

    public static EditorStartup Current { get; } =
        new(
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            Path.Combine(AppContext.BaseDirectory, "Happy.exe")
        );

    StartupStatus Read(RegistryKey key)
    {
        var entry = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (entry == null)
            return StartupStatus.Off;
        return
            entry is string value
            && (
                value.Equals(Command, StringComparison.OrdinalIgnoreCase)
                || value.Equals(LegacyCommand, StringComparison.OrdinalIgnoreCase)
            )
            && key.GetValueKind(ValueName) == RegistryValueKind.String
            ? StartupStatus.On
            : StartupStatus.Conflict;
    }

    public StartupStatus Status()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            return key == null ? StartupStatus.Off : Read(key);
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            )
        {
            return StartupStatus.Unavailable;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (
            enabled
            && (
                Command.Length > 260
                || !Path.IsPathFullyQualified(executable)
                || !File.Exists(executable)
            )
        )
            throw new IOException("The editor path cannot be registered for sign-in.");

        using var key = enabled
            ? Registry.CurrentUser.CreateSubKey(keyPath)
            : Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        if (key == null)
            return;
        var current = Read(key);
        if (current == StartupStatus.Conflict)
            throw new IOException("The startup name is already in use.");
        if (
            enabled
            && (
                current == StartupStatus.Off
                || string.Equals(
                    key.GetValue(ValueName) as string,
                    LegacyCommand,
                    StringComparison.OrdinalIgnoreCase
                )
            )
        )
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        else if (!enabled && current == StartupStatus.On)
            key.DeleteValue(ValueName);
    }

    // Also cover upgrades made without Setup. Never enable an absent entry.
    internal void Upgrade()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            if (
                key != null
                && Read(key) == StartupStatus.On
                && Command.Length <= 260
                && string.Equals(
                    key.GetValue(ValueName) as string,
                    LegacyCommand,
                    StringComparison.OrdinalIgnoreCase
                )
            )
                key.SetValue(ValueName, Command, RegistryValueKind.String);
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            ) { }
    }
}
