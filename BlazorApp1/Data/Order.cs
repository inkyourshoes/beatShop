namespace BlazorApp1.Data;

public enum OrderStatus
{
    Pending,
    Paid,
    Failed,
    Refunded
}

public class Order
{
    public int Id { get; set; }
    public string PayPalOrderId { get; set; } = "";
    public string? PayPalCaptureId { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Pending;

    public int BeatId { get; set; }
    public Beat? Beat { get; set; }

    /// <summary>Snapshot of what was bought, so later price/name edits don't rewrite history.</summary>
    public string LicenseName { get; set; } = "";
    public bool IsExclusive { get; set; }
    public bool IncludesMp3 { get; set; }
    public bool IncludesWav { get; set; }
    public bool IncludesStems { get; set; }

    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";

    public string? BuyerEmail { get; set; }
    public string? BuyerName { get; set; }

    /// <summary>Secret token used in the buyer's download link.</summary>
    public string DownloadToken { get; set; } = "";
    public int DownloadCount { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? PaidUtc { get; set; }
}
