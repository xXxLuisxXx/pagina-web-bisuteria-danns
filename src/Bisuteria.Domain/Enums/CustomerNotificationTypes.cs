namespace Bisuteria.Domain.Enums;

/// <summary>Tipos estables del historial privado de compra.</summary>
public static class CustomerNotificationTypes
{
    public const string OrderRegistered = "OrderRegistered";
    public const string TransferPending = "TransferPending";
    public const string QuoteAvailable = "QuoteAvailable";
    public const string ProofReceived = "ProofReceived";
    public const string ProofPendingReview = "ProofPendingReview";
    public const string ProofApproved = "ProofApproved";
    public const string ProofRejected = "ProofRejected";
    public const string DepositConfirmed = "DepositConfirmed";
    public const string BalancePending = "BalancePending";
    public const string PaymentCompleted = "PaymentCompleted";
    public const string PaymentRefunded = "PaymentRefunded";
    public const string OrderConfirmed = "OrderConfirmed";
    public const string OrderPreparing = "OrderPreparing";
    public const string OrderReady = "OrderReady";
    public const string OrderShipped = "OrderShipped";
    public const string OrderDelivered = "OrderDelivered";
    public const string OrderCancelled = "OrderCancelled";
}
