namespace Happy.Desktop;

internal static class SnowPreference
{
    const string FileName = "snow.txt";

    internal static bool Load()
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(PolicyStore.Home, FileName));
            if (bool.TryParse(text, out var enabled))
                return enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    internal static void Save(bool enabled) =>
        AppUpdates.SaveSetting(PolicyStore.Home, FileName, enabled.ToString());
}
