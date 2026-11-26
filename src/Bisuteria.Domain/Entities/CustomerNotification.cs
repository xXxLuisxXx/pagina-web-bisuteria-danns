using Bisuteria.Domain.Common;

namespace Bisuteria.Domain.Entities;

/// <summary>Historial privado y persistente de un acontecimiento de compra.</summary>
public sealed class CustomerNotification : BaseEntity
{
    public string UserId { get; set; } = string.Empty;
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string EventKey { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public DateTime? ReadAtUtc { get; set; }
}
