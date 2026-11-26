using Bisuteria.Application.DTOs.Cart;
using Bisuteria.Application.DTOs.Orders;
using Bisuteria.Application.Interfaces;
using Bisuteria.Application.Services;
using Bisuteria.Domain.Entities;
using Bisuteria.Domain.Enums;
using Bisuteria.Domain.Security;
using Bisuteria.Infrastructure.Data;
using Bisuteria.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class CustomerNotificationEventTests(AuditFactory factory) : IClassFixture<AuditFactory>
{
    private static async Task<string> CustomerId(IServiceProvider services)
        => (await services.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync("customer@example.test"))!.Id;

    private CheckoutDto Checkout(bool bank = true, bool shipping = false) => new()
    {
        CheckoutToken = Guid.NewGuid(), CustomerName = "Cliente de notificaciones", CustomerEmail = "notice@example.test",
        CustomerPhone = "2025550100", DeliveryMethod = shipping ? DeliveryMethod.Shipping : DeliveryMethod.Pickup,
        AddressLine1 = "Dirección ficticia", City = "Manta", DeliverySector = "Otro sector (por confirmar)",
        DeliveryZoneId = shipping ? factory.DeliveryZoneId : null,
        PaymentMethod = bank ? PaymentMethod.BankTransfer : PaymentMethod.CashOnDelivery
    };

    private CartDto Cart() => new() { Items = [new CartItemDto { ProductId = factory.ProductId, Quantity = 1, UnitPrice = 0.01m }] };

    [Fact]
    public async Task RegisteredCheckoutRecordsServerAmountsAndReplayDoesNotDuplicateEvents()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var userId = await CustomerId(scope.ServiceProvider);
        var checkout = Checkout();
        var order = await orders.CreateAsync(checkout, Cart(), userId);
        var replay = await orders.CreateAsync(checkout, Cart(), userId);
        Assert.Equal(order.Id, replay.Id);
        var notifications = await db.CustomerNotifications.AsNoTracking().Where(notification => notification.OrderId == order.Id).ToListAsync();
        Assert.Equal(2, notifications.Count);
        Assert.Single(notifications, notification => notification.Type == CustomerNotificationTypes.OrderRegistered);
        var transfer = Assert.Single(notifications, notification => notification.Type == CustomerNotificationTypes.TransferPending);
        Assert.Equal(userId, transfer.UserId);
        Assert.Contains("Total del pedido: 20.00 USD", transfer.Message);
        Assert.Contains("Abono inicial (50%): 10.00 USD", transfer.Message);
        Assert.Contains("Valor a transferir: 10.00 USD", transfer.Message);
        Assert.Contains("Saldo después del abono: 10.00 USD", transfer.Message);
        Assert.DoesNotContain("0.01 USD", transfer.Message);
        Assert.All(notifications, notification => { Assert.False(notification.IsRead); Assert.Null(notification.ReadAtUtc); });
    }

    [Fact]
    public async Task GuestAndLegacyUnregisteredIdentifierDoNotCreateInternalNotifications()
    {
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var guest = await orders.CreateAsync(Checkout(), Cart(), null);
        var legacy = await orders.CreateAsync(Checkout(), Cart(), "audit-unregistered-" + Guid.NewGuid().ToString("N"));
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.CustomerNotifications.AnyAsync(notification => notification.OrderId == guest.Id || notification.OrderId == legacy.Id));
        Assert.True(await db.Set<EmailOutbox>().AnyAsync(message => message.Subject == "Confirmación de pedido" && message.TextBody.Contains(guest.OrderNumber)));
    }

    [Fact]
    public async Task PaymentAndOrderLifecycleEventsRemainUniqueAcrossRepeatedUpdates()
    {
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var order = await orders.CreateAsync(Checkout(bank: false), Cart(), await CustomerId(scope.ServiceProvider));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.PartiallyPaid));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.PartiallyPaid));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.Paid));
        Assert.True(await orders.UpdatePaymentStatusAsync(order.Id, PaymentStatus.Paid));
        foreach (var status in new[] { OrderStatus.Preparing, OrderStatus.Ready, OrderStatus.Shipped, OrderStatus.Delivered })
        {
            Assert.True(await orders.UpdateStatusAsync(order.Id, status));
            Assert.True(await orders.UpdateStatusAsync(order.Id, status));
        }
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var events = await db.CustomerNotifications.AsNoTracking().Where(notification => notification.OrderId == order.Id).ToListAsync();
        foreach (var type in new[]
        {
            CustomerNotificationTypes.OrderRegistered, CustomerNotificationTypes.OrderConfirmed,
            CustomerNotificationTypes.DepositConfirmed, CustomerNotificationTypes.BalancePending,
            CustomerNotificationTypes.PaymentCompleted, CustomerNotificationTypes.OrderPreparing,
            CustomerNotificationTypes.OrderReady, CustomerNotificationTypes.OrderShipped, CustomerNotificationTypes.OrderDelivered
        }) Assert.Single(events, notification => notification.Type == type);
        Assert.Equal(9, events.Count);
        Assert.Contains("Saldo pendiente: 10.00 USD", events.Single(notification => notification.Type == CustomerNotificationTypes.BalancePending).Message);
        Assert.Contains("Valor a pagar: 0.00 USD", events.Single(notification => notification.Type == CustomerNotificationTypes.PaymentCompleted).Message);
    }

    [Fact]
    public async Task PendingShippingDoesNotAnnounceDefinitiveTransferUntilQuoteIsConfirmed()
    {
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var order = await orders.CreateAsync(Checkout(shipping: true), Cart(), await CustomerId(scope.ServiceProvider));
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var transfer = await db.CustomerNotifications.AsNoTracking().SingleAsync(notification => notification.OrderId == order.Id && notification.Type == CustomerNotificationTypes.TransferPending);
        Assert.Contains("Valor definitivo a pagar: por confirmar", transfer.Message);
        Assert.DoesNotContain("Valor a transferir:", transfer.Message);
        Assert.Contains("Espera la cotización antes de transferir", transfer.Message);
        Assert.True(await orders.ConfirmShippingAsync(order.Id, 2.50m, "audit-owner", StoreRoles.Owner));
        Assert.True(await orders.ConfirmShippingAsync(order.Id, 2.50m, "audit-owner", StoreRoles.Owner));
        var quote = Assert.Single(await db.CustomerNotifications.AsNoTracking().Where(notification => notification.OrderId == order.Id && notification.Type == CustomerNotificationTypes.QuoteAvailable).ToListAsync());
        Assert.Contains("Total del pedido: 22.50 USD", quote.Message);
        Assert.Contains("Valor a transferir: 11.25 USD", quote.Message);
        // Volver a una tarifa anterior es otro acontecimiento; repetir la tarifa vigente es un no-op.
        Assert.True(await orders.ConfirmShippingAsync(order.Id, 3m, "audit-owner", StoreRoles.Owner));
        Assert.True(await orders.ConfirmShippingAsync(order.Id, 2.50m, "audit-owner", StoreRoles.Owner));
        Assert.True(await orders.ConfirmShippingAsync(order.Id, 2.50m, "audit-owner", StoreRoles.Owner));
        Assert.Equal(3, await db.CustomerNotifications.CountAsync(notification => notification.OrderId == order.Id && notification.Type == CustomerNotificationTypes.QuoteAvailable));
        var tracked = await db.Orders.SingleAsync(entity => entity.Id == order.Id);
        db.Entry(tracked).Property(entity => entity.ShippingToConfirm).OriginalValue = true;
        db.Entry(tracked).Property(entity => entity.ShippingToConfirm).IsModified = true;
        await db.SaveChangesAsync();
        Assert.Equal(3, await db.CustomerNotifications.CountAsync(notification => notification.OrderId == order.Id && notification.Type == CustomerNotificationTypes.QuoteAvailable));
    }

    [Fact]
    public async Task ProofIsPendingUntilAuthorizedReviewAndReviewEventsAreIdempotent()
    {
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var userId = await CustomerId(scope.ServiceProvider);
        var order = await orders.CreateAsync(Checkout(), Cart(), userId);
        var proofs = scope.ServiceProvider.GetRequiredService<IPaymentProofService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var first = await proofs.AddAsync(order.OrderNumber, userId, null, Guid.NewGuid().ToString("N"), "image/jpeg", 128);
        Assert.NotNull(first);
        Assert.Equal(PaymentStatus.Pending, (await orders.GetByNumberAsync(order.OrderNumber))!.PaymentStatus);
        Assert.False(await db.CustomerNotifications.AnyAsync(notification => notification.OrderId == order.Id && notification.Type == CustomerNotificationTypes.DepositConfirmed));
        Assert.True(await proofs.ReviewAsync(first!.Value, false, "Revisión ficticia: falta un dato.", "audit-owner", StoreRoles.Owner));
        Assert.False(await proofs.ReviewAsync(first.Value, false, "Reintento", "audit-owner", StoreRoles.Owner));
        var second = await proofs.AddAsync(order.OrderNumber, userId, null, Guid.NewGuid().ToString("N"), "image/jpeg", 128);
        Assert.NotNull(second);
        Assert.False(await proofs.ReviewAsync(second!.Value, true, null, "audit-operator", StoreRoles.Operator));
        Assert.True(await proofs.ReviewAsync(second.Value, true, null, "audit-owner", StoreRoles.Owner));
        Assert.False(await proofs.ReviewAsync(second.Value, true, null, "audit-owner", StoreRoles.Owner));
        var events = await db.CustomerNotifications.AsNoTracking().Where(notification => notification.OrderId == order.Id).ToListAsync();
        Assert.Equal(2, events.Count(notification => notification.Type == CustomerNotificationTypes.ProofReceived));
        Assert.Equal(2, events.Count(notification => notification.Type == CustomerNotificationTypes.ProofPendingReview));
        Assert.Single(events, notification => notification.Type == CustomerNotificationTypes.ProofRejected);
        Assert.Single(events, notification => notification.Type == CustomerNotificationTypes.ProofApproved);
        Assert.Single(events, notification => notification.Type == CustomerNotificationTypes.DepositConfirmed);
        Assert.Equal(PaymentStatus.PartiallyPaid, (await orders.GetByNumberAsync(order.OrderNumber))!.PaymentStatus);
    }

    [Fact]
    public async Task CancellationAndStaleStateReplayKeepOneNotificationPerEvent()
    {
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
        var order = await orders.CreateAsync(Checkout(shipping: true), Cart(), await CustomerId(scope.ServiceProvider));
        Assert.True(await orders.UpdateStatusAsync(order.Id, OrderStatus.Cancelled));
        Assert.True(await orders.UpdateStatusAsync(order.Id, OrderStatus.Cancelled));
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tracked = await db.Orders.SingleAsync(entity => entity.Id == order.Id);
        // Simula el reenvío de una instantánea previa sin modificar el estado ya persistido.
        db.Entry(tracked).Property(entity => entity.Status).OriginalValue = OrderStatus.Pending;
        db.Entry(tracked).Property(entity => entity.Status).IsModified = true;
        await db.SaveChangesAsync();
        var cancelled = Assert.Single(await db.CustomerNotifications.AsNoTracking().Where(notification => notification.OrderId == order.Id && notification.Type == CustomerNotificationTypes.OrderCancelled).ToListAsync());
        Assert.Contains("Valor a pagar: 0.00 USD", cancelled.Message);
        Assert.Contains("Saldo pendiente: 0.00 USD", cancelled.Message);
        Assert.DoesNotContain("Espera la cotización", cancelled.Message);
    }

    [Fact]
    public async Task RollingBackTransactionDoesNotPublishCustomerNotification()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var userId = await CustomerId(scope.ServiceProvider);
        var number = "ROLL-" + Guid.NewGuid().ToString("N")[..24];
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.Add(new Order
            {
                OrderNumber = number, UserId = userId, CustomerEmail = "rollback@example.test", CustomerName = "Cliente ficticio",
                PaymentMethod = PaymentMethod.BankTransfer, DeliveryMethod = DeliveryMethod.Pickup, Total = 20, Subtotal = 20
            });
            await db.SaveChangesAsync();
            Assert.Equal(2, await db.CustomerNotifications.CountAsync(notification => notification.Order!.OrderNumber == number));
            await transaction.RollbackAsync();
            db.ChangeTracker.Clear();
        });
        Assert.False(await db.Orders.AnyAsync(order => order.OrderNumber == number));
        Assert.False(await db.CustomerNotifications.AnyAsync(notification => notification.Order!.OrderNumber == number));
    }

    [Fact]
    public async Task ConcurrentPaymentReplaysProduceOneConfirmedDeposit()
    {
        int orderId;
        using (var scope = factory.Services.CreateScope())
        {
            var orders = scope.ServiceProvider.GetRequiredService<IOrderService>();
            orderId = (await orders.CreateAsync(Checkout(), Cart(), await CustomerId(scope.ServiceProvider))).Id;
        }
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IOrderService>().UpdatePaymentStatusAsync(orderId, PaymentStatus.PartiallyPaid);
        }));
        Assert.All(outcomes, outcome => Assert.True(outcome));
        using var verification = factory.Services.CreateScope();
        var db = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        var events = await db.CustomerNotifications.AsNoTracking().Where(notification => notification.OrderId == orderId).ToListAsync();
        Assert.Single(events, notification => notification.Type == CustomerNotificationTypes.DepositConfirmed);
        Assert.Single(events, notification => notification.Type == CustomerNotificationTypes.BalancePending);
        Assert.Single(events, notification => notification.Type == CustomerNotificationTypes.OrderConfirmed);
    }
}
