using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Bisuteria.Application.DTOs.Cart;
using Bisuteria.Application.Interfaces;
using Bisuteria.Domain.Entities;
using Bisuteria.Domain.Enums;
using Bisuteria.Domain.Security;
using Bisuteria.Infrastructure.Data;
using Bisuteria.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public partial class AuditTests
{
    [Fact]
    public async Task CustomerRetainsAccessToOwnOrderAndPrivatePagesAreNotCached()
    {
        string number;
        using (var scope = f.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync("customer@example.test"))!;
            var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
            var checkout = Checkout();
            checkout.CheckoutToken = Guid.NewGuid();
            checkout.DeliveryMethod = DeliveryMethod.Pickup;
            var order = await orders.CreateAsync(checkout, new CartDto
            { Items = [new CartItemDto { ProductId = f.ProductId, Quantity = 1 }] }, user.Id);
            number = order.OrderNumber;
        }
        using var customer = await f.Login(StoreRoles.Customer);
        foreach (var path in new[] { "/Order", "/Order/Details?orderNumber=" + number, "/Checkout/Confirmation?orderNumber=" + number })
        {
            var response = await customer.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        }
    }

    [Theory]
    [InlineData(StoreRoles.Operator, false)]
    [InlineData(StoreRoles.Owner, true)]
    [InlineData(StoreRoles.Developer, true)]
    public async Task StaffUsesPrivatePanelAndCannotBypassCustomerMaskingThroughPublicOrderRoutes(string role, bool canReadCustomer)
    {
        var marker = "Private" + Guid.NewGuid().ToString("N");
        var email = marker + "@example.test";
        var dashboardDay = new DateTime(2035, 1, role == StoreRoles.Operator ? 1 : role == StoreRoles.Owner ? 2 : 3);
        string number;
        int productId;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = new Order
            {
                OrderNumber = "SEC-" + Guid.NewGuid().ToString("N")[..20], CustomerName = marker,
                CustomerEmail = email, CustomerPhone = "2025550100", AddressLine1 = "Dirección ficticia privada",
                City = "Manta", Province = "Manabí", DeliveryMethod = DeliveryMethod.Shipping,
                CreatedAt = Bisuteria.Application.Services.SalesCriteria.Utc(dashboardDay.AddHours(12))
            };
            var product = new Product { Name = "Producto de búsqueda ficticio", Slug = Guid.NewGuid().ToString("N"), Sku = marker, Price = 10m, Stock = 1, CategoryId = f.CategoryId, IsActive = true };
            db.Add(order);
            db.Add(product);
            await db.SaveChangesAsync();
            number = order.OrderNumber;
            productId = product.Id;
        }

        using var staff = await f.Login(role);
        foreach (var path in new[] { "/Order/Details", "/Checkout/Confirmation" })
        {
            var response = await staff.GetAsync(path + "?orderNumber=" + number);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/Admin/Orders/Details", response.Headers.Location!.OriginalString);
            Assert.DoesNotContain(email, await response.Content.ReadAsStringAsync());
            var panel = await staff.GetAsync(response.Headers.Location);
            Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
            Assert.Contains("no-store", panel.Headers.CacheControl!.ToString());
            var html = WebUtility.HtmlDecode(await panel.Content.ReadAsStringAsync());
            Assert.Equal(canReadCustomer, html.Contains(email, StringComparison.Ordinal));
            if (!canReadCustomer) Assert.Contains("Datos reservados", html);
        }

        var listing = await staff.GetAsync("/Admin/Orders?search=" + number);
        Assert.Equal(HttpStatusCode.OK, listing.StatusCode);
        var listingHtml = await listing.Content.ReadAsStringAsync();
        Assert.Equal(canReadCustomer, listingHtml.Contains(email, StringComparison.Ordinal));
        var globalByNumber = await staff.GetStringAsync("/Admin/Search?q=" + number);
        Assert.Contains("/Admin/Orders/Details?orderNumber=" + number, globalByNumber);
        Assert.Equal(canReadCustomer, globalByNumber.Contains(marker, StringComparison.Ordinal));
        var globalByCustomer = await staff.GetStringAsync("/Admin/Search?q=" + marker);
        Assert.Equal(canReadCustomer, globalByCustomer.Contains("/Admin/Orders/Details?orderNumber=" + number, StringComparison.Ordinal));
        Assert.Contains(role == StoreRoles.Operator ? "href=\"/Admin/Inventory\"" : "href=\"/Admin/Products/Edit/" + productId + "\"", globalByCustomer);
        if (role == StoreRoles.Operator) Assert.DoesNotContain("/Admin/Products/Edit/" + productId, globalByCustomer);

        var dashboardPath = "/Admin?from=" + dashboardDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "&to=" + dashboardDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // La lectura privilegiada prepara una entrada de caché antes de visitar con el otro rol.
        using (var cacheWarmer = await f.Login(StoreRoles.Owner))
            Assert.Contains(marker, await cacheWarmer.GetStringAsync(dashboardPath));
        var dashboardHtml = await staff.GetStringAsync(dashboardPath);
        Assert.Equal(canReadCustomer, dashboardHtml.Contains(marker, StringComparison.Ordinal));
        if (!canReadCustomer)
        {
            var privateSearch = await staff.GetStringAsync("/Admin/Orders?search=" + marker);
            Assert.DoesNotContain(number, privateSearch);
        }
        else
        {
            using var verify = f.Services.CreateScope();
            var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.Set<AuditLog>().AnyAsync(entry => entry.Action == "CustomerData.OrderDetailsViewed" && entry.ActorRole.Contains(role)));
            Assert.True(await db.Set<AuditLog>().AnyAsync(entry => entry.Action == "CustomerData.OrderListViewed" && entry.ActorRole.Contains(role)));
            Assert.True(await db.Set<AuditLog>().AnyAsync(entry => entry.Action == "CustomerData.OrderSearchViewed" && entry.ActorRole.Contains(role)));
            Assert.True(await db.Set<AuditLog>().AnyAsync(entry => entry.Action == "CustomerData.DashboardViewed" && entry.ActorRole.Contains(role)));
        }
    }

    [Fact]
    public async Task GlobalSearchDoesNotReturnOrdersWhenOrderViewPermissionIsRevoked()
    {
        string number;
        int grantId;
        int inventoryGrantId;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = new Order
            {
                OrderNumber = "SRC-" + Guid.NewGuid().ToString("N")[..20], CustomerName = "Cliente de búsqueda ficticio",
                CustomerEmail = "search@example.test", CustomerPhone = "2025550100", DeliveryMethod = DeliveryMethod.Pickup
            };
            var grant = await db.RolePermissions.SingleAsync(item => item.RoleName == StoreRoles.Operator && item.Permission == StorePermissions.OrdersView);
            grantId = grant.Id;
            inventoryGrantId = await db.RolePermissions.Where(item => item.RoleName == StoreRoles.Operator && item.Permission == StorePermissions.InventoryAdjust)
                .Select(item => item.Id).SingleAsync();
            grant.Permission = "AuditRevoked." + Guid.NewGuid().ToString("N");
            db.Add(order);
            db.Add(new Product { Name = "Producto restringido ficticio", Slug = Guid.NewGuid().ToString("N"), Sku = order.OrderNumber, Price = 10m, Stock = 1, CategoryId = f.CategoryId, IsActive = true });
            await db.SaveChangesAsync();
            number = order.OrderNumber;
        }
        try
        {
            using var staff = await f.Login(StoreRoles.Operator);
            var response = await staff.GetAsync("/Admin/Search?q=" + number);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("/Admin/Orders/Details?orderNumber=" + number, html);
            Assert.Contains("Producto restringido ficticio", html);
            Assert.Contains("href=\"/Admin/Inventory\"", html);
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/Admin/Orders")).StatusCode);
            using (var scope = f.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var inventoryGrant = await db.RolePermissions.SingleAsync(item => item.Id == inventoryGrantId);
                inventoryGrant.Permission = "AuditRevoked." + Guid.NewGuid().ToString("N");
                await db.SaveChangesAsync();
            }
            Assert.DoesNotContain("Producto restringido ficticio", await staff.GetStringAsync("/Admin/Search?q=" + number));
        }
        finally
        {
            using var restore = f.Services.CreateScope();
            var db = restore.ServiceProvider.GetRequiredService<AppDbContext>();
            var grant = await db.RolePermissions.SingleAsync(item => item.Id == grantId);
            grant.Permission = StorePermissions.OrdersView;
            var inventoryGrant = await db.RolePermissions.SingleAsync(item => item.Id == inventoryGrantId);
            inventoryGrant.Permission = StorePermissions.InventoryAdjust;
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task RepeatingFinalPaymentPreservesDepositBalanceHistoryAndNotificationCount()
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var checkout = Checkout();
        checkout.CheckoutToken = Guid.NewGuid();
        checkout.CustomerEmail = "repeat-" + Guid.NewGuid().ToString("N") + "@example.test";
        checkout.DeliveryMethod = DeliveryMethod.Pickup;
        var order = await orders.CreateAsync(checkout, new CartDto
        { Items = [new CartItemDto { ProductId = f.ProductId, Quantity = 1 }] }, null);
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.PartiallyPaid));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.Paid));

        var before = await db.Payments.AsNoTracking().Where(payment => payment.OrderId == order.Id)
            .OrderBy(payment => payment.Id).Select(payment => new { payment.Id, payment.Amount, payment.Status, payment.PaidAt }).ToListAsync();
        var notificationCount = await db.Set<EmailOutbox>().CountAsync(message => message.Recipient == checkout.CustomerEmail && message.Subject == "Estado de tu pago");
        Assert.Equal(2, before.Count);
        Assert.Equal(order.Total, before.Sum(payment => payment.Amount));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.Paid));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.Paid));
        var after = await db.Payments.AsNoTracking().Where(payment => payment.OrderId == order.Id)
            .OrderBy(payment => payment.Id).Select(payment => new { payment.Id, payment.Amount, payment.Status, payment.PaidAt }).ToListAsync();
        Assert.Equal(before, after);
        Assert.Equal(notificationCount, await db.Set<EmailOutbox>().CountAsync(message => message.Recipient == checkout.CustomerEmail && message.Subject == "Estado de tu pago"));
    }

    [Theory]
    [InlineData(PaymentStatus.Pending, OrderStatus.Pending, "20.00")]
    [InlineData(PaymentStatus.Failed, OrderStatus.Pending, "20.00")]
    [InlineData(PaymentStatus.PartiallyPaid, OrderStatus.Confirmed, "10.00")]
    [InlineData(PaymentStatus.Paid, OrderStatus.Confirmed, "0.00")]
    [InlineData(PaymentStatus.Refunded, OrderStatus.Confirmed, "0.00")]
    [InlineData(PaymentStatus.Pending, OrderStatus.Cancelled, "0.00")]
    public async Task AdminOrderBalanceMatchesFinancialAndCancellationStatus(PaymentStatus payment, OrderStatus status, string expected)
    {
        string number;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = new Order
            {
                OrderNumber = "BAL-" + Guid.NewGuid().ToString("N")[..20], CustomerName = "Cliente ficticio",
                CustomerEmail = "balance@example.test", CustomerPhone = "2025550100", DeliveryMethod = DeliveryMethod.Pickup,
                Total = 20m, Subtotal = 20m, PaymentStatus = payment, Status = status
            };
            db.Add(order);
            await db.SaveChangesAsync();
            number = order.OrderNumber;
        }
        using var owner = await f.Login(StoreRoles.Owner);
        var html = WebUtility.HtmlDecode(await owner.GetStringAsync("/Admin/Orders/Details?orderNumber=" + number));
        var match = Regex.Match(html, @"<strong>Saldo restante:</strong>\s*([^<]+)");
        Assert.True(match.Success);
        var culture = new CultureInfo("es-EC");
        culture.NumberFormat.CurrencySymbol = "$";
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), decimal.Parse(match.Groups[1].Value, NumberStyles.Currency, culture));
    }
}
