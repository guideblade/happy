namespace Happy.Core;

internal enum ListFormat
{
    GeoSite,
    DomainText,
    RoutingLink,
}

/// <summary>
/// A source describes the fields needed for an import. It never activates a list.
/// New presets use the same validation, preview and approval flow as custom URLs.
/// </summary>
internal sealed record ListSource(
    string Label,
    ListFormat Format,
    string Description,
    string Url = "",
    string Categories = "",
    string SuggestedName = "Domain list"
)
{
    internal bool NeedsAddress => Url.Length == 0;

    internal DomainList Preview(string address, string categories)
    {
        if (Format == ListFormat.RoutingLink)
            return DomainSources.ParseRoutingLink(address);

        var url = DomainSources.CheckSource(NeedsAddress ? address.Trim() : Url);
        var list = new DomainList
        {
            Name = SuggestedName,
            Source = url.AbsoluteUri,
            Via = "Direct",
        };
        if (Format == ListFormat.GeoSite)
        {
            list.Tags = DomainSources.Categories(categories);
            if (list.Tags.Length == 0)
                throw new ArgumentException("Enter at least one GeoSite category.");
        }
        return list;
    }
}
