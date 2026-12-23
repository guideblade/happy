namespace Happy.Core;

internal static class SubscriptionRouting
{
    static Uri? Provider(Policy policy, string key) =>
        policy.Feeds.TryGetValue(key, out var feed)
        && Uri.TryCreate(feed.Source, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && !uri.IsLoopback
        && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
        && uri.Port is not (0 or 53 or 853)
            ? uri
            : null;

    // Compare complete subscription sources, never just the provider's host.
    // The private path and query must not become part of a routing rule.
    static bool SameFeed(Policy policy, string key, Uri source, string via) =>
        via == key || source.Equals(Provider(policy, via));

    internal static bool Alternative(Policy policy, string key, string via) =>
        policy.Profiles.ContainsKey(via)
        && Provider(policy, key) is { } source
        && !SameFeed(policy, key, source, via);

    static (Uri Source, string Via)? Detect(Policy policy, string key, string app, string sid)
    {
        if (
            string.IsNullOrWhiteSpace(app)
            || string.IsNullOrEmpty(sid)
            || !Rule.ValidAccount(sid)
            || Provider(policy, key) is not { } source
        )
            return null;
        var host = source.IdnHost.TrimEnd('.');
        var via = new RouteSnapshot(policy).Compare(app, host, source.Port, false, sid)?.Via;
        if (
            via is null or "Block" or "Direct"
            || !policy.Profiles.ContainsKey(via)
            || !SameFeed(policy, key, source, via)
        )
            return null;
        return (source, via);
    }

    internal static string? Circular(Policy policy, string key, string app, string sid) =>
        Detect(policy, key, app, sid)?.Via;

    internal static Rule ExceptionFor(Policy policy, string key, string app, string sid, string via)
    {
        var (source, _) = Detect(policy, key, app, sid)
            ?? throw new Exception("This subscription route is no longer circular.");
        if (via != "Direct" && !Alternative(policy, key, via))
            throw new Exception("Choose a different VPN or Direct for this subscription.");

        string host = source.IdnHost.TrimEnd('.');
        string type = IPAddress.TryParse(host, out _) ? "IP / CIDR" : "Exact host";
        var rule = new Rule(type, host, via, sid).Clean();
        var copy = JsonSerializer.Deserialize<Policy>(policy.Serialize())!;
        copy.Rules.Add(rule);
        copy.Validate();
        if (new RouteSnapshot(copy).Compare(app, host, source.Port, false, sid)?.Match != rule)
            throw new Exception("Turn on the selected route group before adding this exception.");
        return rule;
    }
}
