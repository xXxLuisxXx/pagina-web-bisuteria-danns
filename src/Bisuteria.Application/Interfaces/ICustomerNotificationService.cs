using Bisuteria.Application.DTOs.Notifications;

namespace Bisuteria.Application.Interfaces;

/// <summary>Consultas y lecturas privadas; los eventos se crean junto a su transacción de negocio.</summary>
public interface ICustomerNotificationService
{
    Task<CustomerNotificationPageDto> GetPageAsync(string userId, int page = 1, int pageSize = 20, CancellationToken ct = default);
    Task<CustomerNotificationDto?> GetAsync(string userId, int id, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(string userId, CancellationToken ct = default);
    Task<bool> MarkReadAsync(string userId, int id, CancellationToken ct = default);
    Task<int> MarkAllReadAsync(string userId, CancellationToken ct = default);
}
