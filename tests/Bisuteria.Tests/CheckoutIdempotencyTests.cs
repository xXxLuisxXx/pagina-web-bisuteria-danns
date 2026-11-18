using Bisuteria.Application.DTOs.Cart;
using Bisuteria.Application.Interfaces;
using Bisuteria.Domain.Entities;
using Bisuteria.Infrastructure.Data;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public partial class AuditTests
{
    [Fact]
    public async Task ReplayedCheckoutRedirectsToCartWithoutCreatingAnotherOrder()
    {
        using var client = f.Client();
        await AuditFactory.Post(client, "/Cart/Add", new() { ["ProductId"] = f.ProductId.ToString(), ["Quantity"] = "1" });
        var html = await client.GetStringAsync("/Checkout");
        var token = Regex.Match(html, "name=\"CheckoutToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        var fields = new Dictionary<string, string>
        {
            ["CheckoutToken"] = token,
            ["__RequestVerificationToken"] = await AuditFactory.Token(client, "/Checkout"),
            ["CustomerName"] = "Reenvío de prueba", ["CustomerEmail"] = "replay@example.test",
            ["CustomerPhone"] = "2025550100", ["DeliveryMethod"] = "Pickup", ["PaymentMethod"] = "CashOnDelivery"
        };
        var first = await client.PostAsync("/Checkout", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Contains("Confirmation", first.Headers.Location!.OriginalString);
        var replay = await client.PostAsync("/Checkout", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.Equal("/Cart", replay.Headers.Location!.OriginalString);
        var cart = WebUtility.HtmlDecode(await client.GetStringAsync("/Cart"));
        Assert.Contains("Este formulario de compra ya no está vigente", cart);
        using var scope = f.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.CountAsync(order => order.CheckoutToken == Guid.Parse(token)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task ExpiredCheckoutKeepsCartAndRedirectsWithUsefulMessage(string token)
    {
        using var client = f.Client();
        await AuditFactory.Post(client, "/Cart/Add", new() { ["ProductId"] = f.ProductId.ToString(), ["Quantity"] = "1" });
        var response = await AuditFactory.Post(client, "/Checkout", new() { ["CheckoutToken"] = token });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Cart", response.Headers.Location!.OriginalString);
        var cart = WebUtility.HtmlDecode(await client.GetStringAsync("/Cart"));
        Assert.Contains("Este formulario de compra ya no está vigente", cart);
        Assert.Contains("Pieza de ensayo aislada", cart);
    }

    [Fact]
    public async Task ConcurrentCheckoutTokenCreatesExactlyOneOrder()
    {
        var token = Guid.NewGuid();
        int productId;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var product = new Product { Name = "Idempotencia", Slug = Guid.NewGuid().ToString("N"), CategoryId = f.CategoryId, Price = 20, Stock = 10, IsActive = true };
            db.Add(product);
            await db.SaveChangesAsync();
            productId = product.Id;
        }
        async Task<int> Submit()
        {
            using var scope = f.Services.CreateScope();
            var checkout = Checkout();
            checkout.CheckoutToken = token;
            return (await scope.ServiceProvider.GetRequiredService<IOrderService>().CreateAsync(checkout,
                new CartDto { Items = [new CartItemDto { ProductId = productId, Quantity = 2 }] }, null)).Id;
        }
        var ids = await Task.WhenAll(Submit(), Submit());
        Assert.Equal(ids[0], ids[1]);
        using var verify = f.Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await context.Orders.CountAsync(o => o.CheckoutToken == token));
        Assert.Equal(8, (await context.Products.SingleAsync(p => p.Id == productId)).Stock);
        Assert.Equal(1, await context.StockMovements.CountAsync(m => m.ProductId == productId));
    }
}
