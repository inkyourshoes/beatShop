using BlazorApp1.Components.Pages;
using BlazorApp1.Components.Shared;
using BlazorApp1.Data;
using BlazorApp1.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace BlazorApp1.Tests;

public class SoldBeatTests
{
    [Fact]
    public async Task PublishedSoldBeatStaysInCatalogWithoutPurchaseLink()
    {
        await using var store = await RenderStore.CreateAsync(published: true, sold: true);

        var html = await store.RenderAsync<Beats>();

        Assert.Contains("Archive Beat", html);
        Assert.Contains("href=\"/beats/archive-beat\"", html);
        Assert.Matches(@">\s*Sold\s*<", html);
        Assert.DoesNotContain("href=\"/beats/archive-beat#buy\"", html);
        Assert.DoesNotContain(">Buy</a>", html);
    }

    [Fact]
    public async Task PublishedSoldBeatDetailHasNoCheckoutOrPayPalButtons()
    {
        await using var store = await RenderStore.CreateAsync(published: true, sold: true);

        var html = await store.RenderAsync<BeatDetail>(new() { [nameof(BeatDetail.Slug)] = store.Beat.Slug });

        Assert.Contains("Archive Beat", html);
        Assert.Contains("sold exclusively", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data-checkout", html);
        Assert.DoesNotContain("paypal-buttons", html);
        Assert.DoesNotContain("name=\"license\"", html);
    }

    [Fact]
    public async Task SoldCardShowsStatusInsteadOfLeaseOrBuyButton()
    {
        await using var store = await RenderStore.CreateAsync(published: true, sold: true);

        var html = await store.RenderAsync<BeatCard>(new() { [nameof(BeatCard.Beat)] = store.Beat });

        Assert.Matches(@">\s*Sold\s*<", html);
        Assert.DoesNotContain("Lease / Buy", html);
        Assert.DoesNotContain("href=\"/beats/archive-beat#buy\"", html);
    }

    [Fact]
    public async Task UnpublishedSoldBeatRemainsHiddenFromCatalog()
    {
        await using var store = await RenderStore.CreateAsync(published: false, sold: true);

        var html = await store.RenderAsync<Beats>();

        Assert.DoesNotContain("Archive Beat", html);
        Assert.DoesNotContain("href=\"/beats/archive-beat\"", html);
        Assert.Contains("No beats found", html);
    }

    [Fact]
    public async Task UnpublishedSoldBeatHasNoPublicDetailOrCheckout()
    {
        await using var store = await RenderStore.CreateAsync(published: false, sold: true);

        var html = await store.RenderAsync<BeatDetail>(new() { [nameof(BeatDetail.Slug)] = store.Beat.Slug });

        Assert.Contains("Beat not found", html);
        Assert.DoesNotContain("data-checkout", html);
        Assert.DoesNotContain("Archive Beat", html);
    }

    [Fact]
    public async Task UnsoldBeatStillOffersConfiguredLeaseAndCheckout()
    {
        await using var store = await RenderStore.CreateAsync(published: true, sold: false);

        var html = await store.RenderAsync<BeatDetail>(new() { [nameof(BeatDetail.Slug)] = store.Beat.Slug });

        Assert.Contains("MP3 Lease", html);
        Assert.Contains("$27.99", html);
        Assert.Contains("data-checkout", html);
        Assert.Contains("id=\"paypal-buttons\"", html);
    }

    private sealed class RenderStore : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "beatstore-render-tests-" + Guid.NewGuid().ToString("N"));
        private ServiceProvider _services = null!;
        private AppDbContext _db = null!;
        public Beat Beat { get; private set; } = null!;

        public static async Task<RenderStore> CreateAsync(bool published, bool sold)
        {
            var store = new RenderStore();
            Directory.CreateDirectory(store._root);
            store._db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(store._root, "store.db") }.ToString()).Options);
            await store._db.Database.EnsureCreatedAsync();
            store.Beat = new Beat
            {
                Title = "Archive Beat", Slug = "archive-beat", IsPublished = published,
                IsSoldExclusive = sold, PreviewFile = "preview.mp3", ExclusivePrice = 200m
            };
            store._db.Beats.Add(store.Beat);
            await store._db.SaveChangesAsync();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(store._db);
            services.AddSingleton<IOptions<StoreOptions>>(Options.Create(new StoreOptions()));
            services.AddSingleton<IOptions<PayPalOptions>>(Options.Create(new PayPalOptions
            {
                ClientId = "fake-render-client", ClientSecret = "fake-render-secret"
            }));
            services.AddSingleton<NavigationManager>(new RenderNavigationManager());
            store._services = services.BuildServiceProvider();
            return store;
        }

        public async Task<string> RenderAsync<TComponent>(Dictionary<string, object?>? parameters = null)
            where TComponent : IComponent
        {
            await using var renderer = new HtmlRenderer(_services, _services.GetRequiredService<ILoggerFactory>());
            return await renderer.Dispatcher.InvokeAsync(async () =>
            {
                var component = await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters ?? new()));
                return component.ToHtmlString();
            });
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _db.DisposeAsync();
            SqliteConnection.ClearAllPools();
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class RenderNavigationManager : NavigationManager
    {
        public RenderNavigationManager() => Initialize("http://localhost/", "http://localhost/beats");
        protected override void NavigateToCore(string uri, bool forceLoad) =>
            Initialize(BaseUri, ToAbsoluteUri(uri).AbsoluteUri);
    }
}
