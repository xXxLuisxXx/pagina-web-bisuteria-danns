using System.Linq.Expressions;
using Bisuteria.Application.DTOs.Notifications;
using Bisuteria.Application.Interfaces;
using Bisuteria.Domain.Entities;
using Bisuteria.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bisuteria.Infrastructure.Services;

public sealed class CustomerNotificationService(AppDbContext db) : ICustomerNotificationService
{
    private static readonly Expression<Func<CustomerNotification, CustomerNotificationDto>> Projection = notification => new(
        notification.Id, notification.OrderId, notification.Order!.OrderNumber, notification.Title, notification.Message,
        notification.Type, DateTime.SpecifyKind(notification.CreatedAt, DateTimeKind.Utc), notification.IsRead,
        notification.ReadAtUtc.HasValue ? DateTime.SpecifyKind(notification.ReadAtUtc.Value, DateTimeKind.Utc) : null);

    private IQueryable<CustomerNotification> Owned(string userId)
        => db.CustomerNotifications.Where(notification => userId != "" && notification.UserId == userId &&
            notification.Order != null && notification.Order.UserId == userId);

    public async Task<CustomerNotificationPageDto> GetPageAsync(string userId, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, 50);
        var query = Owned(userId).AsNoTracking();
        var total = await query.CountAsync(ct);
        var unread = await query.CountAsync(notification => !notification.IsRead, ct);
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        page = Math.Clamp(page, 1, lastPage);
        var items = await query.OrderByDescending(notification => notification.CreatedAt)
            .ThenByDescending(notification => notification.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(Projection).ToListAsync(ct);
        return new(items, page, pageSize, total, unread);
    }

    public Task<CustomerNotificationDto?> GetAsync(string userId, int id, CancellationToken ct = default)
        => Owned(userId).AsNoTracking().Where(notification => notification.Id == id).Select(Projection).SingleOrDefaultAsync(ct);

    public Task<int> GetUnreadCountAsync(string userId, CancellationToken ct = default)
        => Owned(userId).CountAsync(notification => !notification.IsRead, ct);

    public async Task<bool> MarkReadAsync(string userId, int id, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        // La actualización condicional conserva la primera fecha aunque se repita o compita la petición.
        var updated = await Owned(userId).Where(notification => notification.Id == id && !notification.IsRead)
            .ExecuteUpdateAsync(setters => setters.SetProperty(notification => notification.IsRead, true)
                .SetProperty(notification => notification.ReadAtUtc, (DateTime?)now)
                .SetProperty(notification => notification.UpdatedAt, (DateTime?)now), ct);
        return updated > 0 || await Owned(userId).AnyAsync(notification => notification.Id == id, ct);
    }

    public Task<int> MarkAllReadAsync(string userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return Owned(userId).Where(notification => !notification.IsRead)
            .ExecuteUpdateAsync(setters => setters.SetProperty(notification => notification.IsRead, true)
                .SetProperty(notification => notification.ReadAtUtc, (DateTime?)now)
                .SetProperty(notification => notification.UpdatedAt, (DateTime?)now), ct);
    }
}
