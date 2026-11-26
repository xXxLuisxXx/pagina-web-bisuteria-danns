using System.Net;
using System.Text.RegularExpressions;
using Xunit;

public sealed class FloatingCartTests(AuditFactory factory) : IClassFixture<AuditFactory>
{
    private static void AssertCounters(string html, int expected)
    {
        foreach (var id in new[] { "cartCount", "floatingCartCount" })
        {
            var match = Regex.Match(html, "id=\"" + id + "\"[^>]*>([0-9]+)</span>");
            Assert.True(match.Success, "Falta el contador " + id);
            Assert.Equal(expected, int.Parse(match.Groups[1].Value));
        }
    }

    [Theory]
    [InlineData("/")][InlineData("/Catalog")][InlineData("/Cart")][InlineData("/Home/Shipping")]
    public async Task PublicPagesRenderFloatingCartEvenWhenEmpty(string path)
    {
        using var client = factory.Client();
        var html = await client.GetStringAsync(path);
        Assert.Contains("class=\"storefront-actions\"", html);
        Assert.Contains("class=\"floating-cart\"", html);
        AssertCounters(html, 0);
    }

    [Fact]
    public async Task AddQuantityRemoveAndClearKeepBothCountersConsistent()
    {
        using var client = factory.Client();
        using var added = await AuditFactory.Post(client, "/Cart/Add", new() { ["ProductId"] = factory.ProductId.ToString(), ["Quantity"] = "2" });
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        AssertCounters(await client.GetStringAsync("/Catalog"), 2);
        using var updated = await AuditFactory.Post(client, "/Cart/UpdateQuantity", new() { ["ProductId"] = factory.ProductId.ToString(), ["Quantity"] = "3" });
        AssertCounters(await client.GetStringAsync("/Cart"), 3);
        using var removed = await AuditFactory.Post(client, "/Cart/Remove", new() { ["ProductId"] = factory.ProductId.ToString() });
        AssertCounters(await client.GetStringAsync("/Cart"), 0);
        using var next = await AuditFactory.Post(client, "/Cart/Add", new() { ["ProductId"] = factory.ProductId.ToString(), ["Quantity"] = "1" });
        using var cleared = await AuditFactory.Post(client, "/Cart/Clear", new());
        AssertCounters(await client.GetStringAsync("/Catalog"), 0);
        using var count = await client.GetAsync("/Cart/Count");
        Assert.True(count.Headers.CacheControl?.NoStore);
    }
}
