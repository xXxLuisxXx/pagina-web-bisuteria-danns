using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bisuteria.Application.Interfaces;
using Bisuteria.Domain.Entities;
using Bisuteria.Domain.Enums;
using Bisuteria.Infrastructure.Data;
using Bisuteria.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class CustomerNotificationWebTests(AuditFactory factory) : IClassFixture<AuditFactory>
{
    private async Task<CustomerNotification> Seed(string role = "Customer", PaymentStatus payment = PaymentStatus.Pending,
        bool pendingShipping = false, OrderStatus status = OrderStatus.Pending, PaymentMethod method = PaymentMethod.BankTransfer)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>()
            .FindByEmailAsync(role.ToLowerInvariant() + "@example.test"))!;
        var marker = Guid.NewGuid().ToString("N");
        var order = new Order
        {
            UserId = user.Id, OrderNumber = "NOTICE-" + marker[..20], CustomerName = "Cliente ficticio",
            CustomerEmail = "notice@example.test", CustomerPhone = "2025550100", DeliveryMethod = DeliveryMethod.Pickup,
            Subtotal = 20m, Total = 20m, PaymentMethod = method, PaymentStatus = payment, ShippingToConfirm = pendingShipping,
            Status = status, Items = [new OrderItem { ProductId = factory.ProductId, ProductName = "Pieza de prueba", Quantity = 1, UnitPrice = 20m }]
        };
        var notice = new CustomerNotification
        {
            UserId = user.Id, Order = order, Title = "Aviso de prueba " + marker,
            Message = "Mensaje ficticio <script>alert('prueba')</script>", Type = "WebTest", EventKey = "web-" + marker
        };
        db.CustomerNotifications.Add(notice);
        await db.SaveChangesAsync();
        return notice;
    }

    private static async Task<int> Count(HttpClient client)
        => (await client.GetFromJsonAsync<JsonElement>("/Notifications/Count")).GetProperty("unreadCount").GetInt32();

    [Fact]
    public async Task NotificationRoutesRequireAuthenticationAndNeverGrantStaffAccessToAnotherInbox()
    {
        var owned = await Seed();
        var foreign = await Seed("Owner");
        using var guest = factory.Client();
        foreach (var path in new[] { "/Notifications", "/Notifications/Recent", "/Notifications/Count", "/Notifications/Details/" + owned.Id })
            Assert.Equal(HttpStatusCode.Redirect, (await guest.GetAsync(path)).StatusCode);
        using var customer = await factory.Login("Customer");
        var ownResponse = await customer.GetAsync("/Notifications/Details/" + owned.Id);
        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
        Assert.True(ownResponse.Headers.CacheControl?.NoStore);
        var html = await ownResponse.Content.ReadAsStringAsync();
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<script>alert('prueba')</script>", html);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync("/Notifications/Details/" + foreign.Id)).StatusCode);
        using var staff = await factory.Login("Owner");
        Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync("/Notifications/Details/" + owned.Id)).StatusCode);
        var staffWrite = await AuditFactory.Post(staff, "/Notifications/MarkRead", new() { ["id"] = owned.Id.ToString() }, "/Notifications");
        Assert.Equal(HttpStatusCode.NotFound, staffWrite.StatusCode);
    }

    [Fact]
    public async Task MarkingReadRequiresAntiforgeryIsIdempotentAndDoesNotChangeAnotherCustomer()
    {
        var owned = await Seed();
        var foreign = await Seed("Owner");
        using var client = await factory.Login("Customer");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        var initialCount = await Count(client);
        var rejected = await client.PostAsync("/Notifications/MarkRead", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = owned.Id.ToString() }));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var rejectedAll = await client.PostAsync("/Notifications/MarkAllRead", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, rejectedAll.StatusCode);
        var foreignWrite = await AuditFactory.Post(client, "/Notifications/MarkRead", new() { ["id"] = foreign.Id.ToString() }, "/Notifications");
        Assert.Equal(HttpStatusCode.NotFound, foreignWrite.StatusCode);
        var first = await AuditFactory.Post(client, "/Notifications/MarkRead", new() { ["id"] = owned.Id.ToString() }, "/Notifications");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(initialCount - 1, await Count(client));
        DateTime? readAt;
        using (var scope = factory.Services.CreateScope())
            readAt = await scope.ServiceProvider.GetRequiredService<AppDbContext>().CustomerNotifications
                .Where(item => item.Id == owned.Id).Select(item => item.ReadAtUtc).SingleAsync();
        Assert.NotNull(readAt);
        var repeated = await AuditFactory.Post(client, "/Notifications/MarkRead", new() { ["id"] = owned.Id.ToString() }, "/Notifications");
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(initialCount - 1, await Count(client));
        var all = await AuditFactory.Post(client, "/Notifications/MarkAllRead", new(), "/Notifications");
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Equal(0, await Count(client));
        using var verification = factory.Services.CreateScope();
        var db = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(readAt, await db.CustomerNotifications.Where(item => item.Id == owned.Id).Select(item => item.ReadAtUtc).SingleAsync());
        Assert.False(await db.CustomerNotifications.Where(item => item.Id == foreign.Id).Select(item => item.IsRead).SingleAsync());
    }

    [Fact]
    public async Task RecentPayloadIsBoundedPrivateAndUsesUtcDatesWhileEmptyInboxIsUseful()
    {
        var owned = await Seed();
        var foreign = await Seed("Owner");
        using var customer = await factory.Login("Customer");
        var response = await customer.GetAsync("/Notifications/Recent");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = json.GetProperty("items").EnumerateArray().ToArray();
        Assert.InRange(items.Length, 1, 5);
        Assert.Contains(items, item => item.GetProperty("id").GetInt32() == owned.Id);
        Assert.DoesNotContain(foreign.Title, json.GetRawText());
        Assert.All(items, item => Assert.EndsWith("Z", item.GetProperty("createdAtUtc").GetString()));
        using var empty = await factory.Login("Operator");
        Assert.Equal(0, await Count(empty));
        Assert.Contains("Todavía no tienes notificaciones", await empty.GetStringAsync("/Notifications"));
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.GetAsync("/Notifications?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync("/Notifications/Details/-1")).StatusCode);
    }

    [Theory]
    [InlineData(PaymentStatus.Pending, false, OrderStatus.Pending, "10.00", "20.00")]
    [InlineData(PaymentStatus.PartiallyPaid, false, OrderStatus.Confirmed, "10.00", "10.00")]
    [InlineData(PaymentStatus.Paid, false, OrderStatus.Confirmed, "0.00", "0.00")]
    [InlineData(PaymentStatus.Refunded, false, OrderStatus.Cancelled, "0.00", "0.00")]
    [InlineData(PaymentStatus.Pending, false, OrderStatus.Cancelled, "0.00", "0.00")]
    [InlineData(PaymentStatus.Pending, true, OrderStatus.Cancelled, "0.00", "0.00")]
    [InlineData(PaymentStatus.Pending, true, OrderStatus.Pending, null, null)]
    public async Task TransferDetailsUseServerAmountsAndWaitForShippingQuote(PaymentStatus payment, bool pendingShipping, OrderStatus status, string? transfer, string? balance)
    {
        var notice = await Seed(payment: payment, pendingShipping: pendingShipping, status: status);
        using var client = await factory.Login("Customer");
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Notifications/Details/" + notice.Id));
        Assert.Contains(notice.Order!.OrderNumber, html);
        if (pendingShipping && status != OrderStatus.Cancelled)
        {
            Assert.Contains("No transfieras todavía", html);
            Assert.DoesNotContain("id=\"notification-transfer-amount\"", html);
            Assert.DoesNotContain("Enviar comprobante", html);
        }
        else
        {
            Assert.Equal(decimal.Parse(transfer!, CultureInfo.InvariantCulture), ReadAmount(html, "notification-transfer-amount"));
            Assert.Equal(decimal.Parse(balance!, CultureInfo.InvariantCulture), ReadAmount(html, "notification-outstanding-balance"));
        }
    }

    [Fact]
    public async Task BankInstructionsArePrivateAndCashDetailsDoNotRenderThem()
    {
        var transfer = await Seed();
        var cash = await Seed(method: PaymentMethod.CashOnDelivery);
        using var scope = factory.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingService>();
        var values = new Dictionary<string, string> { ["BankName"] = "Banco ficticio", ["BankAccountType"] = "Cuenta de prueba", ["BankAccountNumber"] = "SOLO-PRUEBAS-" + Guid.NewGuid().ToString("N"), ["BankAccountHolder"] = "Titular ficticio" };
        var previous = await settings.GetAllAsync();
        try
        {
            await settings.SetManyAsync(values.Select(pair => (pair.Key, (string?)pair.Value, (string?)"Pagos")));
            using var client = await factory.Login("Customer");
            var transferHtml = await client.GetStringAsync("/Notifications/Details/" + transfer.Id);
            Assert.Contains(values["BankAccountNumber"], transferHtml);
            Assert.Contains("#proof-file", transferHtml);
            Assert.Contains("Contactar por WhatsApp", transferHtml);
            Assert.DoesNotContain(values["BankAccountNumber"], await client.GetStringAsync("/Notifications/Recent"));
            Assert.DoesNotContain(values["BankAccountNumber"], await client.GetStringAsync("/Notifications/Details/" + cash.Id));
            using var staff = await factory.Login("Owner");
            Assert.Equal(HttpStatusCode.NotFound, (await staff.GetAsync("/Notifications/Details/" + transfer.Id)).StatusCode);
        }
        finally
        {
            await settings.SetManyAsync(values.Keys.Select(key => (key, (string?)previous.GetValueOrDefault(key), (string?)"Pagos")));
        }
    }

    private static decimal ReadAmount(string html, string id)
    {
        var match = Regex.Match(html, "id=\"" + id + "\">([^<]+)</strong>");
        Assert.True(match.Success, "Falta el importe " + id);
        var culture = new CultureInfo("es-EC");
        culture.NumberFormat.CurrencySymbol = "$";
        return decimal.Parse(match.Groups[1].Value, NumberStyles.Currency, culture);
    }
}
