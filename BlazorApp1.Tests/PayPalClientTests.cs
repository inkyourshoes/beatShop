using System.Net;
using BlazorApp1.Services;
using Xunit;

namespace BlazorApp1.Tests;

public class PayPalClientTests
{
    [Fact]
    public async Task DuplicateCaptureAfterClientRestartUsesSameRequestKeyAndExistingPayment()
    {
        using var provider = new FakePayPalHandler();
        provider.AddOrder("DUPLICATE", 27.99m);

        var first = await provider.CreateClient().CaptureOrderAsync("DUPLICATE");
        var duplicate = await provider.CreateClient().CaptureOrderAsync("DUPLICATE");

        Assert.True(first.Completed && duplicate.Completed);
        Assert.Equal(first.CaptureId, duplicate.CaptureId);
        Assert.Equal(1, provider.Charges);
        Assert.Equal(2, provider.CaptureRequests);
        var keys = provider.CaptureRequestIds.ToArray();
        Assert.Equal(2, keys.Length);
        Assert.False(string.IsNullOrWhiteSpace(keys[0]));
        Assert.InRange(keys[0].Length, 1, 108);
        Assert.Equal(keys[0], keys[1]);
    }

    [Theory]
    [InlineData("APPROVED")]
    [InlineData("CREATED")]
    public async Task ReadOnlyLookupAcceptsMissingCapturesAndPayer(string status)
    {
        using var provider = new FakePayPalHandler();
        provider.AddOrder("NO_CAPTURE", 27.99m, status);

        var result = await provider.CreateClient().GetOrderAsync("NO_CAPTURE");

        Assert.Equal(status, result.Status);
        Assert.Null(result.Capture);
        Assert.Equal(0, provider.CaptureRequests);
        Assert.Equal(0, provider.Charges);
    }

    [Fact]
    public async Task MinimalCaptureResponseIsCompletedThroughReadOnlyLookup()
    {
        using var provider = new FakePayPalHandler { MinimalCaptureResponse = true };
        provider.AddOrder("MINIMAL", 27.99m);

        var capture = await provider.CreateClient().CaptureOrderAsync("MINIMAL");

        Assert.True(capture.Completed);
        Assert.Equal(27.99m, capture.Amount);
        Assert.Equal("USD", capture.Currency);
        Assert.Equal(1, provider.CaptureRequests);
        Assert.Equal(1, provider.Charges);
        Assert.Equal(1, provider.OrderLookups);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("server")]
    [InlineData("malformed")]
    public async Task ProviderFailuresHaveTypedSafeErrors(string failure)
    {
        using var handler = new CallbackHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/token")) return FakePayPalHandler.TokenResponse();
            if (failure == "timeout") throw new TaskCanceledException("simulated timeout");
            if (failure == "malformed") return FakePayPalHandler.JsonResponse("not json");
            return FakePayPalHandler.JsonResponse("""
                {"name":"INTERNAL_SERVER_ERROR","details":[{"issue":"PROVIDER_FAILURE","description":"private-buyer@example.test"}]}
                """, HttpStatusCode.InternalServerError);
        });
        var client = FakePayPalHandler.ClientUsing(handler);

        var error = await Assert.ThrowsAsync<PayPalException>(() => client.GetOrderAsync("FAILURE"));

        Assert.True(error.IsTransient);
        Assert.DoesNotContain("private-buyer", error.Message);
        if (failure == "timeout") Assert.Equal("REQUEST_TIMEOUT", error.Issue);
        if (failure == "server") Assert.Equal(HttpStatusCode.InternalServerError, error.StatusCode);
        if (failure == "malformed") Assert.Equal("INVALID_PROVIDER_RESPONSE", error.Issue);
    }
}
