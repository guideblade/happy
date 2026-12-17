namespace Happy.Core;

// Store a stable key in the policy. Only catalog entries can combine multiple sources.
internal sealed record BlockPack(
    string Id,
    string Name,
    string Section,
    string Publisher,
    string[] Sources,
    string? Category = null
)
{
    const string Raw = "https://raw.githubusercontent.com/";
    const string Privacy = Raw + "easylist/easylist/master/easyprivacy/";
    const string Unrkn = Raw + "UnRKN/ru-blocklist/main/";
    internal const string Custom = "custom";
    internal const string Risk =
        "These lists block entire services, including banking, Yandex, Ozon and Gosuslugi. Websites and apps may stop working.";
    internal bool Sensitive => Id is "unrkn" or "unrkn-ext";
    internal static readonly BlockPack[] Catalog =
    [
        new(
            "ads",
            "General ads",
            "Advertising",
            "V2Fly",
            [DomainSources.Community],
            "category-ads"
        ),
        new(
            "ads-ru",
            "Ads · Russia",
            "Advertising",
            "RU AdList and AdGuard",
            [
                Raw + "easylist/ruadlist/master/advblock/adservers.txt",
                Raw
                    + "AdguardTeam/AdguardFilters/master/CyrillicFilters/RussianFilter/sections/adservers_firstparty.txt",
            ]
        ),
        new(
            "tracking",
            "Trackers & analytics",
            "Privacy",
            "AdGuard and EasyPrivacy",
            [
                Raw
                    + "AdguardTeam/AdguardFilters/master/SpywareFilter/sections/tracking_servers.txt",
                Privacy + "easyprivacy_trackingservers_general.txt",
                Privacy + "easyprivacy_trackingservers_international.txt",
            ]
        ),
        new(
            "tracking-ru",
            "Trackers · Russia",
            "Privacy",
            "RU AdList",
            [Raw + "easylist/ruadlist/master/cntblock.txt"]
        ),
        new(
            "telemetry",
            "Software telemetry",
            "Privacy",
            "V2Fly",
            [DomainSources.Community],
            "category-telemetry"
        ),
        new("unrkn", "UnRKN · Standard", "VPN privacy", "UnRKN", [Unrkn + "ru-blocklist.txt"]),
        new(
            "unrkn-ext",
            "UnRKN · Extended",
            "VPN privacy",
            "UnRKN",
            [Unrkn + "ru-blocklist-ext.txt"]
        ),
    ];

    internal static BlockPack? Find(string id) => Array.Find(Catalog, p => p.Id == id);

    internal DomainList Create() =>
        new()
        {
            Name = Name,
            Pack = Id,
            Source = Sources[0],
            Tags = Category == null ? [] : [Category],
        };

    internal static void Validate(DomainList list, HashSet<string> installed)
    {
        if (list.Via != "Block")
            throw new Exception("An ad blocking list can only block domains.");
        if (list.Pack == Custom)
        {
            if (list.Source != "")
                DomainSources.CheckSource(list.Source);
            if (list.Tags.Length != 0 || (list.Source != "" && list.Literal.Length != 0))
                throw new Exception("Choose one source for the custom list.");
            return;
        }
        var pack = Find(list.Pack);
        if (
            pack == null
            || list.Source != pack.Sources[0]
            || list.Literal.Length != 0
            || !list.Tags.SequenceEqual(pack.Category == null ? [] : [pack.Category])
        )
            throw new Exception("Unknown blocking list or source.");
        if (!installed.Add(list.Pack))
            throw new Exception("This blocking list is already installed.");
    }
}
