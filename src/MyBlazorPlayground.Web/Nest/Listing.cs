namespace MyBlazorPlayground.Web.Nest;

internal sealed record ListingSource(string Key, string Provider, string Url, Guid Id);

internal sealed record FieldChange(string Key, string Before, string After, FieldValue? Entered = null);

internal sealed record ListingChange(Guid Id, IReadOnlyList<FieldChange> Fields);

internal sealed record Listing(
    string Key,
    IReadOnlyList<string> Keys,
    IReadOnlyList<ListingSource> Links,
    IReadOnlyDictionary<string, string> Fields,
    IReadOnlyList<Entry> Comments,
    IReadOnlyList<ListingChange> Changes,
    IReadOnlyList<Guid> Ids,
    Guid Updated,
    string Title)
{
    public string Place => ListingFields.Place(Fields);

    public string Summary => ListingFields.Summary(Fields);

    public string Sources => string.Join(" · ", Links.Select(link => ListingKey.ProviderLabel(link.Provider)).Distinct(StringComparer.Ordinal));
}
