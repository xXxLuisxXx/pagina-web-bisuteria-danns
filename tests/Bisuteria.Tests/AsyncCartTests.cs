using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed class AsyncCartTests(AuditFactory factory) : IClassFixture<AuditFactory>
{
    private async Task<HttpResponseMessage> Add(HttpClient client, Guid id, int quantity = 1, int? product = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["ProductId"] = (product ?? factory.ProductId).ToString(), ["Quantity"] = quantity.ToString(),
            ["RequestId"] = id.ToString(), ["__RequestVerificationToken"] = await AuditFactory.Token(client, "/Catalog")
        };
        var request = new HttpRequestMessage(HttpMethod.Post, "/Cart/Add") { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.ParseAdd("application/json");
        return await client.SendAsync(request);
    }

    private static async Task<int> Count(HttpClient client)
        => (await client.GetFromJsonAsync<JsonElement>("/Cart/Count")).GetProperty("count").GetInt32();

    [Fact]
    public async Task AddReturnsJsonAllowsIntentionalUnitsAndDeduplicatesReplays()
    {
        using var client = factory.Client();
        var id = Guid.NewGuid();
        using var added = await Add(client, id);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Null(added.Headers.Location);
        Assert.True((await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        using var replayed = await Add(client, id);
        Assert.True((await replayed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("replayed").GetBoolean());
        Assert.Equal(1, await Count(client));
        using var next = await Add(client, Guid.NewGuid(), 2);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        Assert.Equal(3, await Count(client));
        using var conflict = await Add(client, id, 2);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(3, await Count(client));
    }

    [Fact]
    public async Task ConcurrentReplayPreservesExactlyOneAddition()
    {
        using var client = factory.Client();
        using var initial = await Add(client, Guid.NewGuid());
        var id = Guid.NewGuid();
        var responses = await Task.WhenAll(Add(client, id), Add(client, id));
        foreach (var response in responses) { Assert.Equal(HttpStatusCode.OK, response.StatusCode); response.Dispose(); }
        Assert.Equal(2, await Count(client));
    }

    [Fact]
    public async Task InvalidUnavailableAndExcessiveQuantitiesDoNotChangeCart()
    {
        using var client = factory.Client();
        using var invalid = await Add(client, Guid.NewGuid(), 0);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var hidden = await Add(client, Guid.NewGuid(), product: factory.HiddenProductId);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var maximum = await Add(client, Guid.NewGuid(), 50);
        Assert.Equal(HttpStatusCode.OK, maximum.StatusCode);
        using var excess = await Add(client, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, excess.StatusCode);
        Assert.Equal(50, await Count(client));
    }

    [Fact]
    public async Task AsyncAddStillRequiresAntiforgeryAndFallbackRejectsExternalRedirect()
    {
        using var client = factory.Client();
        using var invalid = await client.PostAsync("/Cart/Add", new FormUrlEncodedContent(new Dictionary<string, string> { ["ProductId"] = factory.ProductId.ToString() }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var fallback = await AuditFactory.Post(client, "/Cart/Add", new()
        {
            ["ProductId"] = factory.ProductId.ToString(), ["Quantity"] = "1", ["ReturnUrl"] = "https://example.test/"
        });
        Assert.Equal(HttpStatusCode.Redirect, fallback.StatusCode);
        Assert.Equal("/Cart", fallback.Headers.Location?.OriginalString);
    }
}
