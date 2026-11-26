using System.Security.Claims;
using Bisuteria.Application.Interfaces;
using Bisuteria.Domain.Enums;
using Bisuteria.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Bisuteria.Web.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class NotificationsController(
    ICustomerNotificationService notifications,
    IOrderService orders,
    ISettingService settings,
    IPaymentProofService proofs,
    IOrderNotificationChannel orderContact) : Controller
{
    private string? CustomerId => User.FindFirstValue(ClaimTypes.NameIdentifier);
    private bool WantsJson => Request.Headers.Accept.Any(value => value?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true);

    [HttpGet]
    public async Task<IActionResult> Index(int page = 1, CancellationToken ct = default)
    {
        if (CustomerId is not { Length: > 0 } userId) return Challenge();
        if (!ModelState.IsValid || page is < 1 or > 100_000) return BadRequest("La página no es válida.");
        var result = await notifications.GetPageAsync(userId, page, 20, ct);
        ViewData["Title"] = "Mis notificaciones";
        ViewData["Robots"] = "noindex, nofollow";
        ViewData["CustomerNotificationUnreadCount"] = result.UnreadCount;
        return View(result);
    }

    [HttpGet]
    public async Task<IActionResult> Count(CancellationToken ct)
    {
        if (CustomerId is not { Length: > 0 } userId) return Challenge();
        return Json(new { unreadCount = await notifications.GetUnreadCountAsync(userId, ct) });
    }

    [HttpGet]
    public async Task<IActionResult> Recent(CancellationToken ct)
    {
        if (CustomerId is not { Length: > 0 } userId) return Challenge();
        var result = await notifications.GetPageAsync(userId, 1, 5, ct);
        // El menú entrega una vista breve: los datos bancarios se consultan únicamente en el detalle privado.
        return Json(new
        {
            unreadCount = result.UnreadCount,
            items = result.Items.Select(item => new
            {
                item.Id, item.Title, item.IsRead,
                message = item.Message.Length > 180 ? item.Message[..180] + "…" : item.Message,
                createdAtUtc = CustomerNotificationDisplay.UtcIso(item.CreatedAtUtc),
                localTime = CustomerNotificationDisplay.LocalTime(item.CreatedAtUtc),
                url = Url.Action(nameof(Details), "Notifications", new { area = "", id = item.Id })
            })
        });
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        if (CustomerId is not { Length: > 0 } userId) return Challenge();
        if (!ModelState.IsValid || id <= 0) return BadRequest("La notificación no es válida.");
        var notification = await notifications.GetAsync(userId, id, ct);
        if (notification is null) return NotFound();
        var order = await orders.GetByNumberAsync(notification.OrderNumber, ct);
        // No se permite usar permisos administrativos para leer la bandeja de otro cliente.
        if (order is null || !string.Equals(order.UserId, userId, StringComparison.Ordinal)) return NotFound();

        IReadOnlyDictionary<string, string> bankDetails = new Dictionary<string, string>();
        if (order.PaymentMethod == PaymentMethod.BankTransfer)
        {
            var allSettings = await settings.GetAllAsync(ct);
            bankDetails = new[] { "BankName", "BankAccountType", "BankAccountNumber", "BankAccountHolder", "BankAccountId" }
                .ToDictionary(key => key, key => allSettings.GetValueOrDefault(key) ?? "");
        }

        var canUploadProof = order.PaymentMethod == PaymentMethod.BankTransfer && !order.ShippingToConfirm &&
            order.PaymentStatus == PaymentStatus.Pending && order.Status != OrderStatus.Cancelled &&
            new[] { "BankName", "BankAccountType", "BankAccountNumber", "BankAccountHolder" }
                .All(key => !string.IsNullOrWhiteSpace(bankDetails.GetValueOrDefault(key))) &&
            (await proofs.GetForOrderAsync(order.OrderNumber, ct)).Count < 3;
        var whatsapp = orderContact.CreateWhatsAppUrl(order, await settings.GetAsync("WhatsApp", "", ct));
        ViewData["Title"] = "Notificación de tu pedido";
        ViewData["Robots"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return View(new CustomerNotificationDetailsViewModel(notification, order, bankDetails, whatsapp, canUploadProof));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(int id, bool returnToDetails = false, CancellationToken ct = default)
    {
        if (CustomerId is not { Length: > 0 } userId) return Challenge();
        if (!ModelState.IsValid || id <= 0) return BadRequest("La notificación no es válida.");
        if (!await notifications.MarkReadAsync(userId, id, ct)) return NotFound();
        if (WantsJson) return Json(new { success = true, id, unreadCount = await notifications.GetUnreadCountAsync(userId, ct) });
        return returnToDetails ? RedirectToAction(nameof(Details), new { id }) : RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        if (CustomerId is not { Length: > 0 } userId) return Challenge();
        await notifications.MarkAllReadAsync(userId, ct);
        if (WantsJson) return Json(new { success = true, unreadCount = await notifications.GetUnreadCountAsync(userId, ct) });
        return RedirectToAction(nameof(Index));
    }
}
