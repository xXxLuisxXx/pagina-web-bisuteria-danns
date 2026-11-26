namespace Bisuteria.Application.DTOs.Notifications;

public sealed record CustomerNotificationDto(
    int Id,
    int OrderId,
    string OrderNumber,
    string Title,
    string Message,
    string Type,
    DateTime CreatedAtUtc,
    bool IsRead,
    DateTime? ReadAtUtc);

public sealed record CustomerNotificationPageDto(
    IReadOnlyList<CustomerNotificationDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int UnreadCount);
