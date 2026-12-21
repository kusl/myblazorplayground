using MyBlazorPlayground.Web.Nest;

namespace MyBlazorPlayground.Web.Tests.Nest;

public sealed class ListingIndexTests
{
    [Fact]
    public void MergesEntriesThatShareAnyKey()
    {
        var expected = Fixtures.Listings().Listings;
        AssertMatches(expected, ListingIndex.Build(Fixtures.ListingEntries()));
    }

    [Fact]
    public void DoesNotDependOnEntryOrder()
    {
        var expected = Fixtures.Listings().Listings;
        var entries = Fixtures.ListingEntries();
        AssertMatches(expected, ListingIndex.Build(entries.AsEnumerable().Reverse()));
        AssertMatches(expected, ListingIndex.Build(entries.OrderBy(entry => entry.Text ?? entry.Kind, StringComparer.Ordinal)));
    }

    [Fact]
    public void FindsAListingByAnyOfItsKeys()
    {
        var listings = ListingIndex.Build(Fixtures.ListingEntries());
        Assert.Equal("zillow:29747113", ListingIndex.Find(listings, "address:13777-2893-state-rte-26")?.Key);
        Assert.Null(ListingIndex.Find(listings, "zillow:1"));
        Assert.Equal("Zillow · Redfin", listings[0].Sources);
    }

    [Fact]
    public void KeepsEveryPriceAndReadsYearlyTaxesAsMonthly()
    {
        var home = ListingIndex.Build(Fixtures.ListingEntries())[0];
        Assert.Equal("269000", home.Fields["price"]);
        Assert.Equal("510", home.Fields["tax"]);
        Assert.False(home.Fields.ContainsKey("taxes"));
        Assert.Equal(
            ["Price $320,000 → $269,000", "Home insurance per month set to $188"],
            home.Changes[0].Fields.Select(ListingFields.ChangeText));
        Assert.Equal(
            "Property taxes per month set to $510 (entered as Taxes per year $6,120)",
            ListingFields.ChangeText(home.Changes[1].Fields[1]));
        Assert.Equal("Price cleared (was $450,000)", ListingFields.ChangeText(home.Changes[2].Fields[0]));
    }

    [Theory]
    [InlineData("6120", "510")]
    [InlineData("6126", "511")]
    [InlineData("6125", "510")]
    [InlineData("5", "0")]
    [InlineData("6", "1")]
    [InlineData("99999999999", "8333333333")]
    [InlineData("", "")]
    public void ConvertsYearlyTaxesToMonthly(string yearly, string monthly)
    {
        Assert.Equal(new FieldValue("tax", monthly), ListingFields.Current(new FieldValue("taxes", yearly)));
    }

    [Fact]
    public void LeavesCurrentFieldsAlone()
    {
        var price = new FieldValue("price", "1");
        Assert.Same(price, ListingFields.Current(price));
        Assert.DoesNotContain(ListingFields.Editable, field => field.Key == "taxes");
        Assert.Contains(ListingFields.Editable, field => field.Key == "tax");
    }

    [Fact]
    public void IgnoresEntriesWithoutKeys()
    {
        Assert.Empty(ListingIndex.Build([new Entry(Guid.CreateVersion7(), EntryKinds.Comment, [], Text: "lost")]));
    }

    private static void AssertMatches(IReadOnlyList<ListingVector> expected, IReadOnlyList<Listing> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            var want = expected[i];
            var have = actual[i];
            Assert.Equal(want.Key, have.Key);
            Assert.Equal(want.Keys, have.Keys);
            Assert.Equal(want.Links, have.Links.Select(link => link.Url));
            Assert.Equal(want.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal), have.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal));
            Assert.Equal(want.Comments, have.Comments.Select(comment => comment.Id.ToString("D")));
            Assert.Equal(want.Changes.Select(change => change.Id), have.Changes.Select(change => change.Id.ToString("D")));
            Assert.Equal(want.Changes.SelectMany(change => change.Fields), have.Changes.SelectMany(change => change.Fields));
            Assert.Equal(want.Updated, have.Updated.ToString("D"));
            Assert.Equal(want.Title, have.Title);
        }
    }
}
