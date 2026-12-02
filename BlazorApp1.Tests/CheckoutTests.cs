using BlazorApp1.Data;
using BlazorApp1.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BlazorApp1.Tests;

public class CheckoutTests
{
    [Fact]
    public async Task TwoExclusiveBuyersAcrossAppInstancesCannotBothBeCharged()
    {
        using var store = await TestStore.CreateAsync();
        var firstOrder = await store.AddOrderAsync("FIRST", exclusive: true);
        await store.AddOrderAsync("SECOND", exclusive: true);
        store.Provider.HoldCapture = true;
        await using var firstDb = store.OpenDb();
        await using var secondDb = store.OpenDb();
        // Distinct gates model two processes. The persisted claim must protect the beat.
        var first = store.Checkout(firstDb, new CheckoutGate()).ProcessAsync("FIRST", allowCapture: true);
        await store.Provider.CaptureStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        CheckoutOutcome second;
        try
        {
            second = await store.Checkout(secondDb, new CheckoutGate())
                .ProcessAsync("SECOND", allowCapture: true).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            store.Provider.ContinueCapture.TrySetResult();
        }
        var paid = await first.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(409, second.StatusCode);
        Assert.Equal(200, paid.StatusCode);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        await using var check = store.OpenDb();
        Assert.Equal(1, await check.Orders.CountAsync(o => o.Status == OrderStatus.Paid));
        Assert.True((await check.Beats.SingleAsync()).IsSoldExclusive);
        Assert.Equal(firstOrder.Id, (await check.Orders.SingleAsync(o => o.Status == OrderStatus.Paid)).Id);
    }

    [Fact]
    public async Task LostCaptureResponseIsRecoveredAfterRestartWithoutAnotherCharge()
    {
        using var store = await TestStore.CreateAsync();
        var order = await store.AddOrderAsync("LOST", exclusive: true);
        store.Provider.LoseNextCaptureResponse = true;
        await using (var originalDb = store.OpenDb())
        {
            var uncertain = await store.Checkout(originalDb).ProcessAsync("LOST", allowCapture: true);
            Assert.Equal(202, uncertain.StatusCode);
        }
        await using (var check = store.OpenDb())
        {
            Assert.Equal(OrderStatus.Pending, (await check.Orders.SingleAsync()).Status);
            Assert.NotNull((await check.CheckoutClaims.SingleAsync()).CaptureStartedUtc);
        }

        // A new DB context, client and gate simulate a restarted application.
        await using var recoveredDb = store.OpenDb();
        var recovered = await store.Checkout(recoveredDb, new CheckoutGate())
            .ProcessAsync("LOST", allowCapture: false);

        Assert.Equal(200, recovered.StatusCode);
        Assert.Equal($"/order/{order.DownloadToken}", recovered.Redirect);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        await using var verifiedDb = store.OpenDb();
        var paid = await verifiedDb.Orders.Include(o => o.Beat).SingleAsync();
        Assert.Equal(OrderStatus.Paid, paid.Status);
        Assert.True(paid.IncludesMp3 && paid.IncludesWav && paid.IncludesStems);
        Assert.NotNull(store.Files.GetPath(paid.BeatId, paid.Beat!.Mp3File));
        Assert.NotNull(store.Files.GetPath(paid.BeatId, paid.Beat.WavFile));
        Assert.NotNull(store.Files.GetPath(paid.BeatId, paid.Beat.StemsFile));
        Assert.Empty(await verifiedDb.CheckoutClaims.ToListAsync());
    }

    [Fact]
    public async Task RepeatedPaidCallbackReturnsSameDownloadWithoutCallingProviderAgain()
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("REPEAT", exclusive: false);
        CheckoutOutcome first;
        await using (var firstDb = store.OpenDb())
            first = await store.Checkout(firstDb).ProcessAsync("REPEAT", allowCapture: true);
        var calls = store.Provider.TotalRequests;
        await using var nextDb = store.OpenDb();
        var again = await store.Checkout(nextDb, new CheckoutGate()).ProcessAsync("REPEAT", allowCapture: true);

        Assert.Equal(200, first.StatusCode);
        Assert.Equal(first.Redirect, again.Redirect);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(calls, store.Provider.TotalRequests);
    }

    [Fact]
    public async Task StaleTrackedBeatCannotCaptureAnotherExclusiveAfterOtherInstanceSoldIt()
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("WINNER", exclusive: true);
        await store.AddOrderAsync("STALE_BUYER", exclusive: true);
        await using var staleDb = store.OpenDb();
        var tracked = await staleDb.Orders.Include(o => o.Beat).SingleAsync(o => o.PayPalOrderId == "STALE_BUYER");
        Assert.False(tracked.Beat!.IsSoldExclusive);
        await using (var winnerDb = store.OpenDb())
        {
            var paid = await store.Checkout(winnerDb, new CheckoutGate()).ProcessAsync("WINNER", allowCapture: true);
            Assert.Equal(200, paid.StatusCode);
        }

        var result = await store.Checkout(staleDb, new CheckoutGate()).ProcessAsync("STALE_BUYER", allowCapture: true);

        Assert.Equal(409, result.StatusCode);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        Assert.True(tracked.Beat!.IsSoldExclusive);
    }

    [Fact]
    public async Task StaleTrackedPendingOrderRecognizesPaymentFromOtherInstanceWithoutOrphanClaim()
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("STALE_ORDER", exclusive: true);
        await using var staleDb = store.OpenDb();
        var tracked = await staleDb.Orders.Include(o => o.Beat).SingleAsync();
        Assert.Equal(OrderStatus.Pending, tracked.Status);
        CheckoutOutcome first;
        await using (var winnerDb = store.OpenDb())
            first = await store.Checkout(winnerDb, new CheckoutGate()).ProcessAsync("STALE_ORDER", allowCapture: true);

        var again = await store.Checkout(staleDb, new CheckoutGate()).ProcessAsync("STALE_ORDER", allowCapture: true);

        Assert.Equal(200, first.StatusCode);
        Assert.Equal(200, again.StatusCode);
        Assert.Equal(first.Redirect, again.Redirect);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        await using var verifiedDb = store.OpenDb();
        Assert.Empty(await verifiedDb.CheckoutClaims.ToListAsync());
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("wav")]
    [InlineData("stems")]
    public async Task MissingPromisedFileNeverReachesCapture(string kind)
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("MISSING", exclusive: true);
        File.Delete(Path.Combine(store.Root, "uploads", store.Beat.Id.ToString(), kind switch
        {
            "mp3" => store.Beat.Mp3File!,
            "wav" => store.Beat.WavFile!,
            _ => store.Beat.StemsFile!
        }));
        await using var db = store.OpenDb();

        var result = await store.Checkout(db).ProcessAsync("MISSING", allowCapture: true);

        Assert.Equal(409, result.StatusCode);
        Assert.Equal(0, store.Provider.Charges);
        Assert.Equal(0, store.Provider.CaptureRequests);
        Assert.Equal(OrderStatus.Pending, (await db.Orders.SingleAsync()).Status);
        Assert.Empty(await db.CheckoutClaims.ToListAsync());
    }

    [Fact]
    public async Task WrongCapturedAmountNeverUnlocksDownloadsAndKeepsClaimForReview()
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("MISMATCH", exclusive: false);
        store.Provider.CaptureAmountOverride = 0.01m;
        await using var db = store.OpenDb();

        var result = await store.Checkout(db).ProcessAsync("MISMATCH", allowCapture: true);

        Assert.Equal(202, result.StatusCode);
        Assert.Null(result.Redirect);
        Assert.Equal(OrderStatus.Pending, (await db.Orders.SingleAsync()).Status);
        Assert.NotNull((await db.CheckoutClaims.SingleAsync()).CaptureStartedUtc);
        Assert.Equal(1, store.Provider.Charges);
    }

    [Fact]
    public async Task BackgroundCheckNeverCapturesAnApprovedOrder()
    {
        using var store = await TestStore.CreateAsync();
        var order = await store.AddOrderAsync("BACKGROUND", exclusive: false);
        await using var db = store.OpenDb();
        db.CheckoutClaims.Add(new CheckoutClaim { BeatId = order.BeatId, OrderId = order.Id, CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var result = await store.Checkout(db).ProcessAsync("BACKGROUND", allowCapture: false);

        Assert.Equal(202, result.StatusCode);
        Assert.Equal(0, store.Provider.Charges);
        Assert.Equal(0, store.Provider.CaptureRequests);
        Assert.Equal(OrderStatus.Pending, (await db.Orders.SingleAsync()).Status);
    }

    [Theory]
    [InlineData("INSTRUMENT_DECLINED")]
    [InlineData("ORDER_NOT_APPROVED")]
    public async Task ConfirmedDeclineReleasesClaimAndAllowsCheckoutToRestart(string issue)
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("DECLINED", exclusive: true);
        store.Provider.CaptureFailureIssue = issue;
        await using var db = store.OpenDb();

        var result = await store.Checkout(db).ProcessAsync("DECLINED", allowCapture: true);

        Assert.Equal(422, result.StatusCode);
        Assert.True(result.RestartCheckout);
        Assert.Null(result.Redirect);
        Assert.Equal(0, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        Assert.Equal(2, store.Provider.OrderLookups);
        Assert.Equal(OrderStatus.Pending, (await db.Orders.SingleAsync()).Status);
        Assert.Empty(await db.CheckoutClaims.ToListAsync());
    }

    [Theory]
    [InlineData("unknown-422")]
    [InlineData("timeout")]
    public async Task UncertainCaptureFailureKeepsClaimAndDoesNotInviteAnotherPurchase(string failure)
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("UNCERTAIN", exclusive: true);
        store.Provider.CaptureFailureIssue = failure == "unknown-422" ? "UNEXPECTED_PAYMENT_FAILURE" : null;
        store.Provider.FailCaptureWithTimeout = failure == "timeout";
        await using var db = store.OpenDb();

        var result = await store.Checkout(db).ProcessAsync("UNCERTAIN", allowCapture: true);

        Assert.Equal(202, result.StatusCode);
        Assert.False(result.RestartCheckout);
        Assert.Null(result.Redirect);
        Assert.Equal(0, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        Assert.NotNull((await db.CheckoutClaims.SingleAsync()).CaptureStartedUtc);
        Assert.Equal(OrderStatus.Pending, (await db.Orders.SingleAsync()).Status);
    }

    [Fact]
    public async Task DeclineResponseWithCompletedFollowupLookupRecoversPaidOrder()
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("COMPLETED_DESPITE_ERROR", exclusive: true);
        store.Provider.CaptureFailureIssue = "INSTRUMENT_DECLINED";
        store.Provider.CompleteBeforeCaptureError = true;
        await using var db = store.OpenDb();

        var result = await store.Checkout(db).ProcessAsync("COMPLETED_DESPITE_ERROR", allowCapture: true);

        Assert.Equal(200, result.StatusCode);
        Assert.False(result.RestartCheckout);
        Assert.NotNull(result.Redirect);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        Assert.Equal(2, store.Provider.OrderLookups);
        Assert.Equal(OrderStatus.Paid, (await db.Orders.SingleAsync()).Status);
        Assert.Empty(await db.CheckoutClaims.ToListAsync());
    }

    [Fact]
    public async Task LeaseApprovedBeforeExclusiveSaleCannotBeCapturedAfterSale()
    {
        using var store = await TestStore.CreateAsync();
        await store.AddOrderAsync("OLD_LEASE", exclusive: false);
        await store.AddOrderAsync("EXCLUSIVE_FIRST", exclusive: true);
        await using var staleDb = store.OpenDb();
        await staleDb.Orders.Include(o => o.Beat).SingleAsync(o => o.PayPalOrderId == "OLD_LEASE");
        await using (var exclusiveDb = store.OpenDb())
        {
            var paid = await store.Checkout(exclusiveDb, new CheckoutGate())
                .ProcessAsync("EXCLUSIVE_FIRST", allowCapture: true);
            Assert.Equal(200, paid.StatusCode);
        }

        var result = await store.Checkout(staleDb, new CheckoutGate()).ProcessAsync("OLD_LEASE", allowCapture: true);

        Assert.Equal(409, result.StatusCode);
        Assert.Null(result.Redirect);
        Assert.Equal(1, store.Provider.Charges);
        Assert.Equal(1, store.Provider.CaptureRequests);
        await using var verifiedDb = store.OpenDb();
        Assert.Equal(OrderStatus.Pending, (await verifiedDb.Orders.SingleAsync(o => o.PayPalOrderId == "OLD_LEASE")).Status);
        Assert.Empty(await verifiedDb.CheckoutClaims.ToListAsync());
    }

    [Fact]
    public void CurrentLeasePriceAndDeliveryDoNotInheritLegacyBeatPricing()
    {
        var beat = new Beat { LeasePrice = 999m };
        var lease = new Order();

        Licensing.ApplyLease(lease);

        Assert.Equal(27.99m, Licensing.LeasePrice(beat, new StoreOptions()));
        Assert.Equal("MP3 Lease", lease.LicenseName);
        Assert.True(lease.IncludesMp3 && lease.IncludesWav);
        Assert.False(lease.IncludesStems || lease.IsExclusive);
    }
}
