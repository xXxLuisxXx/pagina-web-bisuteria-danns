using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Bisuteria.Application.DTOs.Cart;
using Bisuteria.Application.Interfaces;
using Bisuteria.Application.Services;
using Bisuteria.Domain.Enums;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

public partial class AuditTests
{
    [Theory]
    [InlineData(false, "10.00")]
    [InlineData(true, "0.00")]
    public async Task ConfirmationBalanceReflectsWhetherFinalPaymentWasReceived(bool fullyPaid, string expectedBalance)
    {
        string orderNumber;
        var accessToken = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using (var scope = f.Services.CreateScope())
        {
            var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
            var checkout = Checkout();
            checkout.CheckoutToken = Guid.NewGuid();
            checkout.GuestAccessToken = accessToken;
            checkout.DeliveryMethod = DeliveryMethod.Pickup;
            var order = await orders.CreateAsync(checkout,
                new CartDto { Items = [new CartItemDto { ProductId = f.ProductId, Quantity = 1 }] }, null);
            orderNumber = order.OrderNumber;
            Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.PartiallyPaid));
            if (fullyPaid) Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.Paid));
        }
        using var client = f.Client();
        var response = await client.GetAsync($"/Checkout/Confirmation?orderNumber={Uri.EscapeDataString(orderNumber)}&accessToken={Uri.EscapeDataString(accessToken)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        var balance = Regex.Match(html, "Saldo pendiente: <strong>([^<]+)</strong>");
        Assert.True(balance.Success);
        var currencyCulture = new CultureInfo("es-EC");
        currencyCulture.NumberFormat.CurrencySymbol = "$";
        Assert.Equal(decimal.Parse(expectedBalance, CultureInfo.InvariantCulture),
            decimal.Parse(balance.Groups[1].Value, NumberStyles.Currency, currencyCulture));
    }

    [Fact]
    public async Task CashConfirmationDoesNotRequestBankSettings()
    {
        string orderNumber;
        string accessToken;
        using (var scope = f.Services.CreateScope())
        {
            var checkout = Checkout();
            checkout.CheckoutToken = Guid.NewGuid();
            checkout.GuestAccessToken = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            checkout.PaymentMethod = PaymentMethod.CashOnDelivery;
            var order = await scope.ServiceProvider.GetRequiredService<IOrderService>().CreateAsync(checkout,
                new CartDto { Items = [new CartItemDto { ProductId = f.ProductId, Quantity = 1 }] }, null);
            orderNumber = order.OrderNumber;
            accessToken = order.GuestAccessToken!;
            Assert.False(string.IsNullOrEmpty(accessToken));
        }

        var requestedKeys = new ConcurrentBag<string>();
        using var application = f.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISettingService>();
            services.AddScoped<ISettingService>(provider => new BankQueryRecordingSettings(
                provider.GetRequiredService<IUnitOfWork>(), requestedKeys));
        }));
        using var client = application.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        var response = await client.GetAsync($"/Checkout/Confirmation?orderNumber={Uri.EscapeDataString(orderNumber)}&accessToken={Uri.EscapeDataString(accessToken)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Abono en efectivo", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(requestedKeys, key => key.StartsWith("Bank", StringComparison.Ordinal));
    }

    private sealed class BankQueryRecordingSettings(IUnitOfWork unitOfWork, ConcurrentBag<string> requestedKeys)
        : SettingService(unitOfWork), ISettingService
    {
        Task<string?> ISettingService.GetAsync(string key, string? fallback, CancellationToken cancellationToken)
        {
            requestedKeys.Add(key);
            return GetAsync(key, fallback, cancellationToken);
        }
    }
}
