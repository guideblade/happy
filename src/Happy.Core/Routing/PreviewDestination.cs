namespace Happy.Core;

/// <summary>Extract a host for offline previews without relaxing saved rule validation.</summary>
internal static class PreviewDestination
{
    internal static bool TryParse(string input, out string host)
    {
        host = "";
        var value = input.Trim();
        if (value.Length == 0 || value.Any(char.IsControl))
            return false;

        // Discard the path, query and fragment before parsing or displaying anything.
        foreach (var prefix in new[] { "https://", "http://", "//" })
        {
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            value = value[prefix.Length..];
            break;
        }
        int end = value.IndexOfAny(['/', '?', '#']);
        var authority = end < 0 ? value : value[..end];
        if (
            authority.Length == 0
            || authority.Any(char.IsWhiteSpace)
            || authority.IndexOfAny(['@', '\\', '%']) >= 0
        )
            return false;

        // Bare IPv6 literals need no brackets unless a port is specified.
        if (IPAddress.TryParse(authority, out var ip))
        {
            host = ip.ToString();
            return true;
        }

        if (
            authority.EndsWith(':')
            || !Uri.TryCreate("https://" + authority, UriKind.Absolute, out var uri)
        )
            return false;
        try
        {
            host = Rule.Host(uri.IdnHost);
            return true;
        }
        catch (Exception)
        {
            // Invalid IDNs and hostnames share a user-facing validation message.
            return false;
        }
    }
}
