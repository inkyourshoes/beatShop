using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using BlazorApp1.Data;
using BlazorApp1.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BlazorApp1.Tests;

internal sealed class TestStore : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "beatstore-tests-" + Guid.NewGuid().ToString("N"));
    public Beat Beat { get; private set; } = null!;
    public FakePayPalHandler Provider { get; } = new();
    public BeatFileStore Files { get; }
    private readonly CheckoutGate _gate = new();

    private TestStore()
    {
        Directory.CreateDirectory(Root);
        Files = new BeatFileStore(Options.Create(new StorageOptions { Root = Root }), new TestEnvironment(Root));
    }

    public static async Task<TestStore> CreateAsync()
    {
        var store = new TestStore();
        await using var db = store.OpenDb();
        await db.Database.EnsureCreatedAsync();
        store.Beat = new Beat
        {
            Title = "Test beat", Slug = "test-beat", IsPublished = true, ExclusivePrice = 200m,
            PreviewFile = "preview.mp3", Mp3File = "mp3.mp3", WavFile = "wav.wav", StemsFile = "stems.zip"
        };
        db.Beats.Add(store.Beat);
        await db.SaveChangesAsync();
        var folder = Path.Combine(store.Root, "uploads", store.Beat.Id.ToString());
        Directory.CreateDirectory(folder);
        foreach (var name in new[] { store.Beat.PreviewFile!, store.Beat.Mp3File!, store.Beat.WavFile!, store.Beat.StemsFile! })
            await File.WriteAllBytesAsync(Path.Combine(folder, name), Encoding.ASCII.GetBytes("nonempty-test-fixture"));
        return store;
    }

    public AppDbContext OpenDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Root, "test.db") }.ToString()).Options);

    public CheckoutService Checkout(AppDbContext db, CheckoutGate? gate = null) => new(db, Provider.CreateClient(),
        Files, gate ?? _gate, NullLogger<CheckoutService>.Instance);

    public async Task<Order> AddOrderAsync(string paypalId, bool exclusive)
    {
        await using var db = OpenDb();
        var order = new Order
        {
            BeatId = Beat.Id, PayPalOrderId = paypalId, Amount = exclusive ? 200m : 27.99m,
            Currency = "USD", DownloadToken = Guid.NewGuid().ToString("N")
        };
        if (exclusive) Licensing.ApplyExclusive(order); else Licensing.ApplyLease(order);
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        Provider.AddOrder(paypalId, order.Amount);
        return order;
    }

    public void Dispose()
    {
        Provider.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(Root, recursive: true);
    }

    private sealed class TestEnvironment(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "BlazorApp1.Tests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}

internal sealed class FakePayPalHandler : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, RemoteOrder> _orders = new();
    private int _charges;
    private int _captureRequests;
    private int _lookups;
    private int _totalRequests;
    public int Charges => Volatile.Read(ref _charges);
    public int CaptureRequests => Volatile.Read(ref _captureRequests);
    public int OrderLookups => Volatile.Read(ref _lookups);
    public int TotalRequests => Volatile.Read(ref _totalRequests);
    public bool LoseNextCaptureResponse { get; set; }
    public bool MinimalCaptureResponse { get; set; }
    public decimal? CaptureAmountOverride { get; set; }
    public bool HoldCapture { get; set; }
    public string? CaptureFailureIssue { get; set; }
    public bool FailCaptureWithTimeout { get; set; }
    public bool CompleteBeforeCaptureError { get; set; }
    public TaskCompletionSource CaptureStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ContinueCapture { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<string> CaptureRequestIds { get; } = new();

    public void AddOrder(string id, decimal amount, string status = "APPROVED") =>
        _orders[id] = new RemoteOrder { Id = id, Amount = amount, Status = status };

    public PayPalClient CreateClient() => ClientUsing(this);

    public static PayPalClient ClientUsing(HttpMessageHandler handler) => new(new HttpClient(handler, disposeHandler: false),
        Options.Create(new PayPalOptions { ClientId = "test-client", ClientSecret = "test-secret" }),
        NullLogger<PayPalClient>.Instance);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _totalRequests);
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/v1/oauth2/token") return TokenResponse();
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4 || !_orders.TryGetValue(Uri.UnescapeDataString(segments[3]), out var order))
            throw new InvalidOperationException("Unexpected fake-provider request.");
        if (request.Method == HttpMethod.Get)
        {
            Interlocked.Increment(ref _lookups);
            return JsonResponse(OrderJson(order));
        }
        if (request.Method != HttpMethod.Post || !path.EndsWith("/capture"))
            throw new InvalidOperationException("Unexpected provider mutation in test.");

        Interlocked.Increment(ref _captureRequests);
        CaptureRequestIds.Enqueue(request.Headers.GetValues("PayPal-Request-Id").Single());
        if (order.Status == "COMPLETED")
            return JsonResponse("""{"name":"UNPROCESSABLE_ENTITY","details":[{"issue":"ORDER_ALREADY_CAPTURED"}]}""",
                HttpStatusCode.UnprocessableEntity);
        CaptureStarted.TrySetResult();
        if (HoldCapture) await ContinueCapture.Task.WaitAsync(cancellationToken);
        if (FailCaptureWithTimeout) throw new TaskCanceledException("The capture outcome is unknown.");
        if (CaptureFailureIssue is not null && !CompleteBeforeCaptureError)
            return CaptureErrorResponse();
        order.CapturedAmount = CaptureAmountOverride ?? order.Amount;
        order.Status = "COMPLETED";
        Interlocked.Increment(ref _charges);
        if (CaptureFailureIssue is not null) return CaptureErrorResponse();
        if (LoseNextCaptureResponse)
        {
            LoseNextCaptureResponse = false;
            throw new HttpRequestException("The provider captured the payment, but its response was lost.");
        }
        return JsonResponse(MinimalCaptureResponse ? """{"status":"COMPLETED"}""" : OrderJson(order));
    }

    private HttpResponseMessage CaptureErrorResponse() => JsonResponse(JsonSerializer.Serialize(new
    {
        name = "UNPROCESSABLE_ENTITY", details = new[] { new { issue = CaptureFailureIssue } }
    }), HttpStatusCode.UnprocessableEntity);

    private static string OrderJson(RemoteOrder order)
    {
        if (order.Status != "COMPLETED") return JsonSerializer.Serialize(new { status = order.Status });
        return JsonSerializer.Serialize(new
        {
            status = "COMPLETED",
            purchase_units = new[]
            {
                new { payments = new { captures = new[]
                {
                    new { id = "CAPTURE-" + order.Id, status = "COMPLETED",
                        amount = new { currency_code = "USD", value = order.CapturedAmount.ToString("0.00", CultureInfo.InvariantCulture) } }
                } } }
            },
            payer = new { email_address = "buyer@example.test", name = new { given_name = "Test", surname = "Buyer" } }
        });
    }

    public static HttpResponseMessage TokenResponse() => JsonResponse("""{"access_token":"test-token","expires_in":3600}""");
    public static HttpResponseMessage JsonResponse(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class RemoteOrder
    {
        public required string Id { get; init; }
        public decimal Amount { get; init; }
        public string Status { get; set; } = "APPROVED";
        public decimal CapturedAmount { get; set; }
    }
}

internal sealed class CallbackHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request));
}
