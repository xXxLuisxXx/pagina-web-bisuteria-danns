using System.Net;
using Bisuteria.Application.Interfaces;
using Bisuteria.Domain.Entities;
using Bisuteria.Domain.Enums;
using Bisuteria.Infrastructure.Data;
using Bisuteria.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class CustomerNotificationPersistenceTests(AuditFactory factory) : IClassFixture<AuditFactory>
{
    private async Task<(string UserId, string OtherId, int OrderId, int OtherOrderId)> SeedOrdersAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = "notification-" + suffix + "@example.test", Email = "notification-" + suffix + "@example.test", IsActive = true };
        var other = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = "other-notification-" + suffix + "@example.test", Email = "other-notification-" + suffix + "@example.test", IsActive = true };
        db.AddRange(user, other);
        await db.SaveChangesAsync();
        var customerRole = await db.Roles.Where(role => role.Name == "Customer").Select(role => role.Id).SingleAsync();
        db.UserRoles.AddRange(new IdentityUserRole<string> { UserId = user.Id, RoleId = customerRole },
            new IdentityUserRole<string> { UserId = other.Id, RoleId = customerRole });
        var order = new Order { OrderNumber = "NSTORE-" + suffix[..20], UserId = user.Id, CustomerName = "Cliente ficticio", CustomerEmail = user.Email!, CustomerPhone = "2025550100", DeliveryMethod = DeliveryMethod.Pickup, Total = 20m, Subtotal = 20m,
            Items = [new OrderItem { ProductId = factory.ProductId, ProductName = "Pieza de prueba", UnitPrice = 20m, Quantity = 1 }] };
        var otherOrder = new Order { OrderNumber = "NOTHER-" + suffix[..20], UserId = other.Id, CustomerName = "Otro cliente ficticio", CustomerEmail = other.Email!, CustomerPhone = "2025550100", DeliveryMethod = DeliveryMethod.Pickup, Total = 20m, Subtotal = 20m,
            Items = [new OrderItem { ProductId = factory.ProductId, ProductName = "Otra pieza de prueba", UnitPrice = 20m, Quantity = 1 }] };
        db.AddRange(order, otherOrder);
        await db.SaveChangesAsync();
        return (user.Id, other.Id, order.Id, otherOrder.Id);
    }

    private static CustomerNotification Notification(string userId, int orderId, string title, DateTime createdAt, bool read = false)
        => new()
        {
            UserId = userId, OrderId = orderId, Title = title, Message = "Mensaje ficticio de la prueba de persistencia.",
            Type = "PersistenceTest", EventKey = "persistence:" + Guid.NewGuid().ToString("N"), CreatedAt = createdAt,
            IsRead = read, ReadAtUtc = read ? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null
        };

    [Fact]
    public async Task NotificationsArePagedNewestFirstPersistAcrossScopesAndBelongOnlyToCustomer()
    {
        var seed = await SeedOrdersAsync();
        int olderId, newestId, previousId, malformedId;
        int initialTotal, initialUnread;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var service = scope.ServiceProvider.GetRequiredService<ICustomerNotificationService>();
            var baseline = await service.GetPageAsync(seed.UserId);
            initialTotal = baseline.TotalCount;
            initialUnread = baseline.UnreadCount;
            var future = DateTime.UtcNow.AddDays(1);
            var older = Notification(seed.UserId, seed.OrderId, "Anterior", future.AddMinutes(-1), true);
            var previous = Notification(seed.UserId, seed.OrderId, "Nueva A", future);
            var newest = Notification(seed.UserId, seed.OrderId, "Nueva B", future);
            var other = Notification(seed.OtherId, seed.OtherOrderId, "Privado de otro cliente", future.AddMinutes(1));
            // Incluso una fila incoherente insertada fuera del flujo de negocio no debe revelar otro pedido.
            var malformed = Notification(seed.UserId, seed.OtherOrderId, "Incoherente y reservada", future.AddMinutes(2));
            db.AddRange(older, previous, newest, other, malformed);
            await db.SaveChangesAsync();
            olderId = older.Id; previousId = previous.Id; newestId = newest.Id; malformedId = malformed.Id;
        }

        using (var scope = factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ICustomerNotificationService>();
            var page = await service.GetPageAsync(seed.UserId, 1, 2);
            Assert.Equal(initialTotal + 3, page.TotalCount);
            Assert.Equal(initialUnread + 2, page.UnreadCount);
            Assert.Equal(new[] { newestId, previousId }.OrderByDescending(id => id), page.Items.Select(item => item.Id));
            Assert.All(page.Items, item => Assert.Equal(DateTimeKind.Utc, item.CreatedAtUtc.Kind));
            var next = await service.GetPageAsync(seed.UserId, 2, 2);
            Assert.Equal(olderId, next.Items[0].Id);
            Assert.Equal(DateTimeKind.Utc, next.Items[0].ReadAtUtc!.Value.Kind);
            Assert.Null(await service.GetAsync(seed.OtherId, newestId));
            Assert.Null(await service.GetAsync(seed.UserId, malformedId));
            Assert.NotNull(await service.GetAsync(seed.UserId, newestId));
            var bounded = await service.GetPageAsync(seed.UserId, int.MaxValue, int.MaxValue);
            Assert.Equal(50, bounded.PageSize);
            Assert.Equal(1, bounded.Page);
            Assert.Equal(0, (await service.GetPageAsync("")).TotalCount);
        }
    }

    [Fact]
    public async Task ReadOperationsAreIdempotentAndCannotMarkAnotherCustomersNotification()
    {
        var seed = await SeedOrdersAsync();
        int unreadId, alreadyReadId, otherId;
        int initialUnread;
        var knownReadAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            initialUnread = await scope.ServiceProvider.GetRequiredService<ICustomerNotificationService>().GetUnreadCountAsync(seed.UserId);
            var unread = Notification(seed.UserId, seed.OrderId, "Sin leer", DateTime.UtcNow);
            var alreadyRead = Notification(seed.UserId, seed.OrderId, "Ya leída", DateTime.UtcNow, true);
            var other = Notification(seed.OtherId, seed.OtherOrderId, "Solo para otro cliente", DateTime.UtcNow);
            db.AddRange(unread, alreadyRead, other);
            await db.SaveChangesAsync();
            unreadId = unread.Id; alreadyReadId = alreadyRead.Id; otherId = other.Id;
        }
        using (var scope = factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<ICustomerNotificationService>();
            Assert.False(await service.MarkReadAsync(seed.UserId, otherId));
            Assert.False(await service.MarkReadAsync(seed.OtherId, unreadId));
            Assert.False(await service.MarkReadAsync(seed.UserId, int.MaxValue));
            Assert.True(await service.MarkReadAsync(seed.UserId, unreadId));
            var readAt = (await service.GetAsync(seed.UserId, unreadId))!.ReadAtUtc;
            Assert.NotNull(readAt);
            Assert.True(await service.MarkReadAsync(seed.UserId, unreadId));
            Assert.Equal(readAt, (await service.GetAsync(seed.UserId, unreadId))!.ReadAtUtc);
            Assert.True(await service.MarkReadAsync(seed.UserId, alreadyReadId));
            Assert.Equal(knownReadAt, (await service.GetAsync(seed.UserId, alreadyReadId))!.ReadAtUtc);
            Assert.Equal(initialUnread, await service.MarkAllReadAsync(seed.UserId));
            Assert.Equal(0, await service.GetUnreadCountAsync(seed.UserId));
            Assert.Equal(0, await service.MarkAllReadAsync(seed.UserId));
            Assert.False((await service.GetAsync(seed.OtherId, otherId))!.IsRead);
        }
    }

    [Fact]
    public async Task ConcurrentReadKeepsOnePersistentNotificationAndConsistentReadState()
    {
        var seed = await SeedOrdersAsync();
        int id;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var notification = Notification(seed.UserId, seed.OrderId, "Lectura simultánea", DateTime.UtcNow);
            db.Add(notification);
            await db.SaveChangesAsync();
            id = notification.Id;
        }
        using var first = factory.Services.CreateScope();
        using var second = factory.Services.CreateScope();
        var results = await Task.WhenAll(
            first.ServiceProvider.GetRequiredService<ICustomerNotificationService>().MarkReadAsync(seed.UserId, id),
            second.ServiceProvider.GetRequiredService<ICustomerNotificationService>().MarkReadAsync(seed.UserId, id));
        Assert.All(results, result => Assert.True(result));
        using var verification = factory.Services.CreateScope();
        var row = await verification.ServiceProvider.GetRequiredService<AppDbContext>().CustomerNotifications.AsNoTracking().SingleAsync(notification => notification.Id == id);
        Assert.True(row.IsRead);
        Assert.NotNull(row.ReadAtUtc);
    }

    [Fact]
    public async Task DatabaseRejectsDuplicateEventsInvalidReadStateAndMissingOrder()
    {
        var seed = await SeedOrdersAsync();
        var eventKey = "constraint:" + Guid.NewGuid().ToString("N");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var notification = Notification(seed.UserId, seed.OrderId, "Única", DateTime.UtcNow);
            notification.EventKey = eventKey;
            db.Add(notification);
            await db.SaveChangesAsync();
        }
        using (var duplicateScope = factory.Services.CreateScope())
        {
            var db = duplicateScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var duplicate = Notification(seed.UserId, seed.OrderId, "Duplicada", DateTime.UtcNow);
            duplicate.EventKey = eventKey;
            db.Add(duplicate);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        using (var invalidScope = factory.Services.CreateScope())
        {
            var db = invalidScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var invalid = Notification(seed.UserId, seed.OrderId, "Lectura inválida", DateTime.UtcNow);
            invalid.IsRead = true;
            db.Add(invalid);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        using (var missingScope = factory.Services.CreateScope())
        {
            var db = missingScope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Add(Notification(seed.UserId, int.MaxValue, "Pedido inexistente", DateTime.UtcNow));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task AuthorizedAccountDeletionRemovesOnlyItsPrivateNotificationsAndPreservesOrders()
    {
        var seed = await SeedOrdersAsync();
        string email;
        int privateNotificationId, otherNotificationId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            email = await db.Users.Where(user => user.Id == seed.UserId).Select(user => user.Email!).SingleAsync();
            var own = Notification(seed.UserId, seed.OrderId, "Privada de cuenta eliminada", DateTime.UtcNow);
            var other = Notification(seed.OtherId, seed.OtherOrderId, "Permanece privada", DateTime.UtcNow);
            db.AddRange(own, other);
            await db.SaveChangesAsync();
            privateNotificationId = own.Id;
            otherNotificationId = other.Id;
        }
        using var owner = await factory.Login("Owner");
        var route = "/Admin/Users/Delete?id=" + Uri.EscapeDataString(seed.UserId);
        using var wrong = await AuditFactory.Post(owner, route, new()
        { ["Id"] = seed.UserId, ["ConfirmationEmail"] = "wrong@example.test" }, route);
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        using (var scope = factory.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AppDbContext>().CustomerNotifications.AnyAsync(notification => notification.Id == privateNotificationId));
        using var removed = await AuditFactory.Post(owner, route, new()
        { ["Id"] = seed.UserId, ["ConfirmationEmail"] = email }, route);
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        using var verification = factory.Services.CreateScope();
        var dbVerify = verification.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await dbVerify.Users.AnyAsync(user => user.Id == seed.UserId));
        Assert.False(await dbVerify.CustomerNotifications.AnyAsync(notification => notification.UserId == seed.UserId));
        Assert.True(await dbVerify.CustomerNotifications.AnyAsync(notification => notification.Id == otherNotificationId));
        var order = await dbVerify.Orders.AsNoTracking().Include(item => item.Items).SingleAsync(item => item.Id == seed.OrderId);
        Assert.Null(order.UserId);
        Assert.Equal("Cliente eliminado", order.CustomerName);
        Assert.Equal(20m, order.Total);
        Assert.Single(order.Items);
        Assert.Equal(20m, order.Items.Single().UnitPrice);
    }
}
