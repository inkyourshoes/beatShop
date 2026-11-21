using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace BlazorApp1.Services;

public class PayPalOptions
{
    /// <summary>"sandbox" for testing, "live" for real money.</summary>
    public string Mode { get; set; } = "sandbox";
    public string ClientId { get; set; } = "";

    /// <summary>Set via environment variable PayPal__ClientSecret or user-secrets. Never commit it.</summary>
    public string ClientSecret { get; set; } = "";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    public string ApiBase => Mode.Equals("live", StringComparison.OrdinalIgnoreCase)
        ? "https://api-m.paypal.com"
        : "https://api-m.sandbox.paypal.com";
}

public record PayPalCapture(bool Completed, string? CaptureId, decimal Amount, string Currency, string? PayerEmail, string? PayerName);

/// <summary>Minimal PayPal Orders v2 client: create an order, then capture it after the buyer approves.</summary>
public class PayPalClient(HttpClient http, IOptions<PayPalOptions> options, ILogger<PayPalClient> logger)
{
    private readonly PayPalOptions _opt = options.Value;
    // Static so the token survives across transient typed-client instances.
    private static string? _token;
    private static DateTime _tokenExpiresUtc;

    public async Task<string> CreateOrderAsync(decimal amount, string currency, string description, string referenceId)
    {
        var body = new
        {
            intent = "CAPTURE",
            purchase_units = new[]
            {
                new
                {
                    reference_id = referenceId,
                    description = Truncate(description, 127),
                    amount = new { currency_code = currency, value = amount.ToString("0.00", CultureInfo.InvariantCulture) }
                }
            },
            payment_source = new
            {
                paypal = new
                {
                    experience_context = new { shipping_preference = "NO_SHIPPING", user_action = "PAY_NOW" }
                }
            }
        };

        using var doc = await SendAsync(HttpMethod.Post, "/v2/checkout/orders", body);
        return doc.RootElement.GetProperty("id").GetString()!;
    }

    public async Task<PayPalCapture> CaptureOrderAsync(string orderId)
    {
        using var doc = await SendAsync(HttpMethod.Post, $"/v2/checkout/orders/{Uri.EscapeDataString(orderId)}/capture", new { });
        var root = doc.RootElement;

        var completed = root.GetProperty("status").GetString() == "COMPLETED";
        var capture = root.GetProperty("purchase_units")[0].GetProperty("payments").GetProperty("captures")[0];
        var amountEl = capture.GetProperty("amount");

        string? email = null, name = null;
        if (root.TryGetProperty("payer", out var payer))
        {
            if (payer.TryGetProperty("email_address", out var e)) email = e.GetString();
            if (payer.TryGetProperty("name", out var n))
                name = $"{Str(n, "given_name")} {Str(n, "surname")}".Trim();
        }

        return new PayPalCapture(
            completed && capture.GetProperty("status").GetString() == "COMPLETED",
            capture.GetProperty("id").GetString(),
            decimal.Parse(amountEl.GetProperty("value").GetString()!, CultureInfo.InvariantCulture),
            amountEl.GetProperty("currency_code").GetString()!,
            email,
            name);
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object body)
    {
        using var req = new HttpRequestMessage(method, _opt.ApiBase + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync());
        req.Content = JsonContent.Create(body);

        using var res = await http.SendAsync(req);
        var json = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            logger.LogError("PayPal {Method} {Path} failed: {Status} {Body}", method, path, res.StatusCode, json);
            throw new InvalidOperationException("PayPal request failed.");
        }
        return JsonDocument.Parse(json);
    }

    private async Task<string> GetTokenAsync()
    {
        if (_token is not null && DateTime.UtcNow < _tokenExpiresUtc) return _token;

        using var req = new HttpRequestMessage(HttpMethod.Post, _opt.ApiBase + "/v1/oauth2/token");
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{_opt.ClientId}:{_opt.ClientSecret}")));
        req.Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]);

        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogError("PayPal auth failed: {Status} {Body}", res.StatusCode, await res.Content.ReadAsStringAsync());
            throw new InvalidOperationException("PayPal authentication failed. Check ClientId/ClientSecret and Mode.");
        }

        var token = (await res.Content.ReadFromJsonAsync<TokenResponse>())!;
        _token = token.AccessToken;
        _tokenExpiresUtc = DateTime.UtcNow.AddSeconds(token.ExpiresIn - 60);
        return _token;
    }

    private static string Str(JsonElement el, string prop) => el.TryGetProperty(prop, out var v) ? v.GetString() ?? "" : "";
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
