using System.Globalization;
using Bisuteria.Application.DTOs.Notifications;
using Bisuteria.Application.DTOs.Orders;
using Bisuteria.Application.Services;
using Bisuteria.Domain.Enums;

namespace Bisuteria.Web.Models;

public sealed record CustomerNotificationDetailsViewModel(
    CustomerNotificationDto Notification,
    OrderDto Order,
    IReadOnlyDictionary<string, string> BankDetails,
    string? WhatsAppUrl,
    bool CanUploadProof)
{
    public decimal Deposit => Pricing.CalculateDeposit(Order.Total);
    public bool IsClosed => Order.Status == OrderStatus.Cancelled || Order.PaymentStatus is PaymentStatus.Paid or PaymentStatus.Refunded;
    public decimal OutstandingBalance => IsClosed ? 0m
        : Order.PaymentStatus == PaymentStatus.PartiallyPaid ? Math.Max(0m, Order.Total - Deposit) : Order.Total;
    public decimal BalanceAfterDeposit => IsClosed ? 0m : Math.Max(0m, Order.Total - Deposit);
    public decimal? AmountToTransfer => IsClosed ? 0m : Order.ShippingToConfirm ? null
        : Order.PaymentStatus == PaymentStatus.PartiallyPaid ? OutstandingBalance : Deposit;
}

public static class CustomerNotificationDisplay
{
    public static string UtcIso(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
    public static string LocalTime(DateTime value) => SalesCriteria.Local(value).ToString("dd/MM/yyyy HH:mm", CultureInfo.GetCultureInfo("es-EC"));
}
