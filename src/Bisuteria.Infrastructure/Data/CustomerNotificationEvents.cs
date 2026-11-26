using System.Globalization;
using Bisuteria.Application.Services;
using Bisuteria.Domain.Entities;
using Bisuteria.Domain.Enums;
using Bisuteria.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Bisuteria.Infrastructure.Data;

public partial class AppDbContext
{
    private readonly List<CustomerNotification> _generatedCustomerNotifications = [];

    private async Task QueueCustomerNotificationsAsync(IReadOnlyList<EntityEntry<Order>> orders,
        IReadOnlyList<EntityEntry<PaymentProof>> proofs, CancellationToken ct)
    {
        // Si un SaveChanges anterior falló, reconstruir sus mensajes con los valores actuales.
        foreach (var notification in _generatedCustomerNotifications)
            if (Entry(notification).State == EntityState.Added) Entry(notification).State = EntityState.Detached;
        _generatedCustomerNotifications.Clear();
        if (orders.Count == 0 && proofs.Count == 0) return;
        var pending = new List<CustomerNotification>();
        var createdAt = DateTime.UtcNow;

        void Queue(Order order, string type, string title, string message, string? discriminator = null)
        {
            if (string.IsNullOrWhiteSpace(order.UserId)) return;
            var key = $"order:{order.OrderNumber}:{type}" + (discriminator is null ? "" : ":" + discriminator);
            pending.Add(new CustomerNotification
            {
                UserId = order.UserId, OrderId = order.Id,
                // La navegación conserva la FK temporal hasta que SQL genere el Id del pedido.
                Order = Entry(order).State == EntityState.Added ? order : null,
                Type = type, EventKey = key, Title = title, Message = message,
                CreatedAt = createdAt
            });
        }

        foreach (var entry in orders)
        {
            var order = entry.Entity;
            if (string.IsNullOrWhiteSpace(order.UserId)) continue;
            if (entry.State == EntityState.Added)
            {
                Queue(order, CustomerNotificationTypes.OrderRegistered, "Pedido registrado",
                    "Registramos tu pedido correctamente.\n" + CustomerFinancialSummary(order));
                if (order.PaymentMethod == PaymentMethod.BankTransfer)
                    Queue(order, CustomerNotificationTypes.TransferPending, "Transferencia pendiente",
                        "Tu transferencia permanecerá pendiente hasta que la tienda confirme el abono.\n" + CustomerFinancialSummary(order));
                continue;
            }

            if (entry.Property(o => o.Status).OriginalValue != order.Status)
            {
                var statusEvent = order.Status switch
                {
                    OrderStatus.Confirmed => (CustomerNotificationTypes.OrderConfirmed, "Pedido confirmado"),
                    OrderStatus.Preparing => (CustomerNotificationTypes.OrderPreparing, "Pedido en preparación"),
                    OrderStatus.Ready => (CustomerNotificationTypes.OrderReady, "Pedido listo para entregar"),
                    OrderStatus.Shipped => (CustomerNotificationTypes.OrderShipped, "Pedido enviado"),
                    OrderStatus.Delivered => (CustomerNotificationTypes.OrderDelivered, "Pedido entregado"),
                    OrderStatus.Cancelled => (CustomerNotificationTypes.OrderCancelled, "Pedido cancelado"),
                    _ => ((string?)null, (string?)null)
                };
                if (statusEvent.Item1 is not null)
                    Queue(order, statusEvent.Item1, statusEvent.Item2!,
                        $"El pedido {order.OrderNumber} está {order.Status.GetLabel().ToLowerInvariant()}.\n" + CustomerFinancialSummary(order));
            }

            if (entry.Property(o => o.PaymentStatus).OriginalValue != order.PaymentStatus)
            {
                var summary = CustomerFinancialSummary(order);
                if (order.PaymentStatus == PaymentStatus.PartiallyPaid)
                {
                    Queue(order, CustomerNotificationTypes.DepositConfirmed, "Abono confirmado",
                        "La tienda confirmó el abono inicial del 50%. Tu pedido ya puede pasar a preparación.\n" + summary);
                    Queue(order, CustomerNotificationTypes.BalancePending, "Saldo pendiente",
                        $"El saldo pendiente del pedido es {CustomerMoney(Math.Max(0m, order.Total - Pricing.CalculateDeposit(order.Total)))}.\n" + summary);
                }
                else if (order.PaymentStatus == PaymentStatus.Paid)
                    Queue(order, CustomerNotificationTypes.PaymentCompleted, "Pago completo confirmado",
                        "La tienda confirmó el pago completo. No tienes un saldo pendiente en este pedido.\n" + summary);
                else if (order.PaymentStatus == PaymentStatus.Refunded)
                    Queue(order, CustomerNotificationTypes.PaymentRefunded, "Reembolso registrado",
                        "La tienda registró el reembolso de tu pedido.\n" + summary);
            }

            if (!order.ShippingToConfirm && (entry.Property(o => o.ShippingToConfirm).OriginalValue ||
                entry.Property(o => o.ShippingCost).OriginalValue != order.ShippingCost))
                Queue(order, CustomerNotificationTypes.QuoteAvailable, "Cotización disponible",
                    "La tienda confirmó el costo de envío y el total del pedido. Ya puedes consultar las instrucciones de pago.\n" + CustomerFinancialSummary(order),
                    // La fecha de la operación distingue volver a un importe anterior de reintentar la misma cotización.
                    (order.UpdatedAt?.Ticks.ToString(CultureInfo.InvariantCulture) ?? "legacy") + ":" +
                    order.ShippingCost.ToString("0.00", CultureInfo.InvariantCulture) + ":" + order.Total.ToString("0.00", CultureInfo.InvariantCulture));
        }

        if (proofs.Count > 0)
        {
            var trackedOrders = ChangeTracker.Entries<Order>().Where(entry => entry.State is not (EntityState.Deleted or EntityState.Detached) && entry.Entity.Id > 0)
                .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity);
            var missingIds = proofs.Where(entry => entry.Entity.Order is null && !trackedOrders.ContainsKey(entry.Entity.OrderId))
                .Select(entry => entry.Entity.OrderId).Where(id => id > 0).Distinct().ToArray();
            if (missingIds.Length > 0)
            {
                var savedOrders = await Orders.AsNoTracking().Where(order => missingIds.Contains(order.Id))
                    .Select(order => new Order
                    {
                        Id = order.Id, UserId = order.UserId, OrderNumber = order.OrderNumber, CreatedAt = order.CreatedAt,
                        Subtotal = order.Subtotal, Discount = order.Discount, ShippingCost = order.ShippingCost,
                        Total = order.Total, ShippingToConfirm = order.ShippingToConfirm, Status = order.Status,
                        PaymentMethod = order.PaymentMethod, PaymentStatus = order.PaymentStatus, DeliveryMethod = order.DeliveryMethod
                    }).ToListAsync(ct);
                foreach (var order in savedOrders) trackedOrders[order.Id] = order;
            }
            foreach (var entry in proofs)
            {
                var proof = entry.Entity;
                var order = proof.Order ?? trackedOrders.GetValueOrDefault(proof.OrderId);
                if (order is null || string.IsNullOrWhiteSpace(order.UserId)) continue;
                var summary = CustomerFinancialSummary(order);
                if (entry.State == EntityState.Added)
                {
                    Queue(order, CustomerNotificationTypes.ProofReceived, "Comprobante recibido",
                        "Recibimos tu comprobante. Recibir el archivo no confirma una transferencia.\n" + summary, proof.StorageKey);
                    Queue(order, CustomerNotificationTypes.ProofPendingReview, "Comprobante pendiente de revisión",
                        "La tienda revisará el comprobante antes de confirmar el abono y preparar el pedido.\n" + summary, proof.StorageKey);
                }
                else if (entry.Property(p => p.Status).OriginalValue != proof.Status && proof.Status is PaymentProofStatus.Approved or PaymentProofStatus.Rejected)
                {
                    var approved = proof.Status == PaymentProofStatus.Approved;
                    var note = string.IsNullOrWhiteSpace(proof.ReviewNote) ? "" : "\nObservación de la revisión: " + proof.ReviewNote;
                    Queue(order, approved ? CustomerNotificationTypes.ProofApproved : CustomerNotificationTypes.ProofRejected,
                        approved ? "Comprobante aprobado" : "Comprobante rechazado",
                        $"La tienda {(approved ? "aprobó" : "rechazó")} el comprobante del pedido {order.OrderNumber}.{note}\n" + summary, proof.StorageKey);
                }
            }
        }

        if (pending.Count == 0) return;
        // Un identificador legado sin cuenta Identity no representa un cliente registrado.
        var userIds = pending.Select(notification => notification.UserId).Distinct().ToArray();
        var registered = (await Users.AsNoTracking().Where(user => userIds.Contains(user.Id)).Select(user => user.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        foreach (var user in ChangeTracker.Entries<ApplicationUser>().Where(entry => entry.State == EntityState.Added)) registered.Add(user.Entity.Id);
        pending = pending.Where(notification => registered.Contains(notification.UserId)).ToList();
        if (pending.Count == 0) return;

        var eventKeys = pending.Select(notification => notification.EventKey).Distinct().ToArray();
        var existing = (await Set<CustomerNotification>().AsNoTracking()
            .Where(notification => userIds.Contains(notification.UserId) && eventKeys.Contains(notification.EventKey))
            .Select(notification => new { notification.UserId, notification.EventKey }).ToListAsync(ct))
            .Select(notification => (notification.UserId, notification.EventKey)).ToHashSet();
        foreach (var notification in Set<CustomerNotification>().Local.Where(notification => Entry(notification).State != EntityState.Deleted))
            existing.Add((notification.UserId, notification.EventKey));
        foreach (var notification in pending)
            if (existing.Add((notification.UserId, notification.EventKey)))
            {
                Add(notification);
                _generatedCustomerNotifications.Add(notification);
            }
    }

    private static string CustomerMoney(decimal amount)
        => amount.ToString("0.00", CultureInfo.InvariantCulture) + " USD";

    private static string CustomerFinancialSummary(Order order)
    {
        var method = order.PaymentMethod == PaymentMethod.BankTransfer ? "Transferencia bancaria" : "Efectivo coordinado con la tienda";
        var summary = $"Pedido: {order.OrderNumber}\nFecha del pedido: {order.CreatedAt:yyyy-MM-dd HH:mm} UTC\n" +
            $"Subtotal de productos: {CustomerMoney(order.Subtotal)}\nDescuentos: {CustomerMoney(order.Discount)}\n";
        var closed = order.Status == OrderStatus.Cancelled || order.PaymentStatus is PaymentStatus.Paid or PaymentStatus.Refunded;
        if (order.ShippingToConfirm && closed)
            return summary + $"Envío: no se confirmó una cotización.\nTotal parcial registrado: {CustomerMoney(order.Total)}\n" +
                $"Valor a pagar: {CustomerMoney(0m)}\nSaldo pendiente: {CustomerMoney(0m)}\n" +
                $"Método de pago: {method}.\nEstado del pago: {order.PaymentStatus.GetLabel()}.\nNo debes realizar una transferencia para este pedido cerrado.";
        if (order.ShippingToConfirm)
            return summary + $"Envío: pendiente de cotización.\nTotal parcial, sin envío confirmado: {CustomerMoney(order.Total)}\n" +
                "Abono inicial (50%): por calcular al confirmar el envío.\nValor definitivo a pagar: por confirmar.\nSaldo: por confirmar.\n" +
                $"Método de pago: {method}.\nEstado del pago: {order.PaymentStatus.GetLabel()}.\nEspera la cotización antes de transferir.";

        var deposit = Pricing.CalculateDeposit(order.Total);
        var due = closed ? 0m : order.PaymentStatus == PaymentStatus.PartiallyPaid ? Math.Max(0m, order.Total - deposit) : deposit;
        var balance = closed ? 0m : Math.Max(0m, order.Total - deposit);
        var delivery = order.DeliveryMethod == DeliveryMethod.Pickup ? "No aplica (retiro en tienda)" : CustomerMoney(order.ShippingCost);
        var instruction = closed ? "No hay un importe pendiente de pago en este pedido."
            : order.PaymentMethod == PaymentMethod.BankTransfer
                ? "Consulta los datos bancarios actuales en el detalle privado, usa el número de pedido como referencia y envía el comprobante."
                : "Coordina el pago con la tienda.";
        return summary + $"Envío confirmado: {delivery}\nTotal del pedido: {CustomerMoney(order.Total)}\n" +
            $"Abono inicial (50%): {CustomerMoney(deposit)}\nValor {(order.PaymentMethod == PaymentMethod.BankTransfer ? "a transferir" : "a pagar")}: {CustomerMoney(due)}\n" +
            $"Saldo {(order.PaymentStatus == PaymentStatus.PartiallyPaid ? "pendiente" : "después del abono")}: {CustomerMoney(balance)}\n" +
            $"Método de pago: {method}.\nEstado del pago: {order.PaymentStatus.GetLabel()}.\n{instruction}" +
            (order.Status == OrderStatus.Pending && !closed ? "\nLa preparación comienza después de que la tienda confirme el abono inicial." : "");
    }
}
