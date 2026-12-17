namespace Happy.Desktop;

internal static class ListCatalog
{
    // Presets are optional. Saved lists carry their own source URL and categories.
    private const string RegionalSource =
        "https://github.com/kepler103b/geo-for-ru-only/releases/download/latest/geosite.dat";

    internal static ListSource[] Sources =>
        [
            new(
                Tr("V2Fly   ·   GeoSite categories"),
                ListFormat.GeoSite,
                Tr("Happy checks the release checksum."),
                DomainSources.Community,
                SuggestedName: Tr("Community domains")
            ),
            new(
                Tr("GitHub   ·   Domain text file"),
                ListFormat.DomainText,
                Tr(
                    "One domain per line. Use full: for an exact host. Lines starting with # are ignored."
                )
            ),
            new(
                Tr("Routing link"),
                ListFormat.RoutingLink,
                Tr(
                    "Happy decodes the link locally and imports only DirectSites domains and GeoSite categories."
                )
            ),
            new(
                "GitHub   ·   GeoSite .dat",
                ListFormat.GeoSite,
                Tr("Enter a public GitHub release URL and one or more GeoSite categories.")
            ),
            new(
                Tr("Russian services   ·   V2Fly"),
                ListFormat.GeoSite,
                Tr("Optional regional category from the V2Fly community list."),
                DomainSources.Community,
                "category-ru",
                Tr("Russian services")
            ),
            new(
                Tr("Russian services   ·   Lightweight"),
                ListFormat.GeoSite,
                Tr("Smaller regional GeoSite file. Choose categories or keep the preset."),
                RegionalSource,
                "category-ru",
                Tr("Russian services")
            ),
        ];
}
