namespace BlazorApp1.Data;

// A durable per-beat lock. An uncertain charge keeps its claim until PayPal can
// confirm the outcome, including across application restarts.
public class CheckoutClaim
{
    public int BeatId { get; set; }
    public int OrderId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? CaptureStartedUtc { get; set; }
}
