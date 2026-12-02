using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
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

public record PayPalOrderDetails(string Status, PayPalCapture? Capture);

/// <summary>Provider failures with safe public messages and no raw response bodies.</summary>
public class PayPalException(HttpStatusCode? statusCode = null, string? issue = null, Exception? innerException = null)
    : Exception("PayPal could not complete this request. Please try again shortly.", innerException)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
    public string? Issue { get; } = issue;
    public bool IsTransient => StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        or HttpStatusCode.Conflict || (int?)StatusCode >= 500;
}

/// <summary>Minimal PayPal Orders v2 client: create an order, then capture it after the buyer approves.</summary>
public class PayPalClient(HttpClient http, IOptions<PayPalOptions> options, ILogger<PayPalClient> logger)
{
    private readonly PayPalOptions _opt = options.Value;
    // A token belongs to this credential set and environment, never to every client in the process.
    private string? _token;
    private DateTime _tokenExpiresUtc;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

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
        var id = Str(doc.RootElement, "id");
        if (string.IsNullOrWhiteSpace(id)) throw new PayPalException(issue: "INVALID_PROVIDER_RESPONSE");
        return id;
    }

    public async Task<PayPalCapture> CaptureOrderAsync(string orderId)
    {
        try
        {
            using var doc = await SendAsync(HttpMethod.Post, $"/v2/checkout/orders/{Uri.EscapeDataString(orderId)}/capture", new { });
            var details = ParseOrder(doc.RootElement);
            // A provider can return a minimal response even after a successful capture.
            // Read its current state instead of ever attempting a second charge to obtain details.
            return details.Capture ?? (await GetOrderAsync(orderId)).Capture
                ?? new PayPalCapture(false, null, 0, "", null, null);
        }
        catch (PayPalException ex) when (ex.Issue is "ORDER_ALREADY_CAPTURED" or "ALREADY_CAPTURED")
        {
            return (await GetOrderAsync(orderId)).Capture
                ?? new PayPalCapture(false, null, 0, "", null, null);
        }
    }

    /// <summary>Reads an order without authorizing or capturing payment.</summary>
    public async Task<PayPalOrderDetails> GetOrderAsync(string orderId)
    {
        using var doc = await SendAsync(HttpMethod.Get, $"/v2/checkout/orders/{Uri.EscapeDataString(orderId)}", new { });
        return ParseOrder(doc.RootElement);
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, object body)
    {
        try
        {
            using var req = new HttpRequestMessage(method, _opt.ApiBase + path);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync());
            if (method != HttpMethod.Get)
            {
                req.Content = JsonContent.Create(body);
                req.Headers.TryAddWithoutValidation("Prefer", "return=representation");
                // Capture retries, including retries after a restart, use the same 72-character key.
                // Create requests cannot charge a buyer and get a new key for each local attempt.
                var requestId = path.EndsWith("/capture", StringComparison.Ordinal)
                    ? "capture-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_opt.ApiBase + path))).ToLowerInvariant()
                    : "create-" + Guid.NewGuid().ToString("N");
                req.Headers.TryAddWithoutValidation("PayPal-Request-Id", requestId);
            }

            using var res = await http.SendAsync(req);
            var json = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                var issue = ReadIssue(json);
                logger.LogWarning("PayPal API request failed with status {Status} and issue {Issue}.", (int)res.StatusCode, issue);
                throw new PayPalException(res.StatusCode, issue);
            }
            return JsonDocument.Parse(json);
        }
        catch (HttpRequestException ex)
        {
            throw new PayPalException(ex.StatusCode, "TRANSPORT_ERROR", ex);
        }
        catch (OperationCanceledException ex)
        {
            throw new PayPalException(issue: "REQUEST_TIMEOUT", innerException: ex);
        }
        catch (IOException ex)
        {
            throw new PayPalException(issue: "TRANSPORT_ERROR", innerException: ex);
        }
        catch (JsonException ex)
        {
            throw new PayPalException(issue: "INVALID_PROVIDER_RESPONSE", innerException: ex);
        }
    }

    private async Task<string> GetTokenAsync()
    {
        if (!_opt.IsConfigured) throw new PayPalException(issue: "CHECKOUT_NOT_CONFIGURED");
        if (_token is not null && DateTime.UtcNow < _tokenExpiresUtc) return _token;

        await _tokenLock.WaitAsync();
        try
        {
            if (_token is not null && DateTime.UtcNow < _tokenExpiresUtc) return _token;
            using var req = new HttpRequestMessage(HttpMethod.Post, _opt.ApiBase + "/v1/oauth2/token");
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_opt.ClientId}:{_opt.ClientSecret}")));
            req.Content = new FormUrlEncodedContent([new("grant_type", "client_credentials")]);

            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode)
            {
                logger.LogWarning("PayPal authentication failed with status {Status}.", (int)res.StatusCode);
                throw new PayPalException(res.StatusCode, "AUTHENTICATION_FAILED");
            }

            var token = JsonSerializer.Deserialize<TokenResponse>(await res.Content.ReadAsStringAsync());
            if (token is null || string.IsNullOrWhiteSpace(token.AccessToken) || token.ExpiresIn <= 0)
                throw new PayPalException(issue: "INVALID_PROVIDER_RESPONSE");
            _token = token.AccessToken;
            _tokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(0, token.ExpiresIn - 60));
            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static PayPalOrderDetails ParseOrder(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new PayPalException(issue: "INVALID_PROVIDER_RESPONSE");

        var status = Str(root, "status");
        if (string.IsNullOrWhiteSpace(status)) throw new PayPalException(issue: "INVALID_PROVIDER_RESPONSE");
        if (!root.TryGetProperty("purchase_units", out var units) || units.ValueKind != JsonValueKind.Array || units.GetArrayLength() != 1)
            return new PayPalOrderDetails(status, null);
        var unit = units[0];
        if (unit.ValueKind != JsonValueKind.Object || !unit.TryGetProperty("payments", out var payments)
            || payments.ValueKind != JsonValueKind.Object || !payments.TryGetProperty("captures", out var captures)
            || captures.ValueKind != JsonValueKind.Array || captures.GetArrayLength() != 1)
            return new PayPalOrderDetails(status, null);

        var capture = captures[0];
        if (capture.ValueKind != JsonValueKind.Object || !capture.TryGetProperty("amount", out var amount)
            || amount.ValueKind != JsonValueKind.Object)
            return new PayPalOrderDetails(status, null);
        var validAmount = decimal.TryParse(Str(amount, "value"), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value);
        var id = Str(capture, "id");
        var currency = Str(amount, "currency_code");

        string? email = null, name = null;
        if (root.TryGetProperty("payer", out var payer) && payer.ValueKind == JsonValueKind.Object)
        {
            email = NullIfEmpty(Str(payer, "email_address"));
            if (payer.TryGetProperty("name", out var payerName) && payerName.ValueKind == JsonValueKind.Object)
                name = NullIfEmpty($"{Str(payerName, "given_name")} {Str(payerName, "surname")}".Trim());
        }
        // Newer responses may put PayPal account data in payment_source rather than payer.
        if (root.TryGetProperty("payment_source", out var source) && source.ValueKind == JsonValueKind.Object
            && source.TryGetProperty("paypal", out var paypal) && paypal.ValueKind == JsonValueKind.Object)
        {
            email ??= NullIfEmpty(Str(paypal, "email_address"));
            if (name is null && paypal.TryGetProperty("name", out var payerName) && payerName.ValueKind == JsonValueKind.Object)
                name = NullIfEmpty($"{Str(payerName, "given_name")} {Str(payerName, "surname")}".Trim());
        }

        var completed = status == "COMPLETED" && Str(capture, "status") == "COMPLETED"
            && validAmount && value > 0 && !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(currency);
        return new PayPalOrderDetails(status,
            new PayPalCapture(completed, NullIfEmpty(id), value, currency, email, name));
    }

    private static string? ReadIssue(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var issue = "";
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("details", out var details)
                && details.ValueKind == JsonValueKind.Array && details.GetArrayLength() > 0)
                issue = Str(details[0], "issue");
            if (issue.Length == 0) issue = Str(root, "name");
            // Error messages can include personal information. Keep only an API error-code token.
            return issue.Length is > 0 and <= 100 && issue.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
                ? issue : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Str(JsonElement el, string prop) => el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
