# Beat Store

A beat-selling site built with ASP.NET Core Blazor (.NET 10): a public catalog with a persistent audio
player, license tiers, PayPal checkout with instant downloads, and a phone-friendly producer dashboard
for uploading and managing beats.

See [DEPLOYMENT.md](DEPLOYMENT.md) for production setup (`deploy/` folder: Docker + Caddy HTTPS, server settings, backups),
credentials and the device/payment launch checks. Draft refund/privacy text for owner review is in
[POLICIES-DRAFT.md](POLICIES-DRAFT.md) (not yet published on the site).

## Run locally

```bash
cd BlazorApp1
dotnet run
```

- Store: http://localhost:5xxx
- Producer dashboard: `/admin` (username: `ShaneAlexander12`). Login stays disabled until you set a private password.

Set the local password from the inner `BlazorApp1/` project folder, then restart the site:

```bash
dotnet user-secrets set "Admin:Password" "YOUR_PRIVATE_PASSWORD"
```

The project is configured for User Secrets. Keep actual passwords out of source control.

## Branding

Edit the `Store` section in `BlazorApp1/appsettings.json` (name, catalog name "The Medicine Cabinet",
tagline, bio, contact email, social links). Theme colors are at the top of `wwwroot/app.css`.

The hero shows an illustrated studio mixer. To use a real photo instead, put it in `wwwroot/images/`
and set `Store:HeroImage` to e.g. `images/studio.jpg`.

There's a hidden character peeking out in a few spots (header, hero mixer, featured, catalog, checkout,
player, footer). He's drawn in `Components/Shared/PeekerArt.razor`, and spots are placed with `<Peeker Spot="..."/>`.

## Connect PayPal

1. Go to https://developer.paypal.com → Apps & Credentials → create an app.
2. Test with **Sandbox** credentials first (`PayPal:Mode = sandbox`) and sandbox buyer accounts.
3. When ready, switch to **Live** credentials and set `PayPal:Mode = live`.

Keep the secret out of git. Set it as environment variables on the server:

```
PayPal__ClientId=...
PayPal__ClientSecret=...
PayPal__Mode=live
Admin__Password=<a long, unique password>
```

Or locally: `dotnet user-secrets set "PayPal:ClientSecret" "..."` (run inside `BlazorApp1/`).

Money goes straight to the PayPal account that owns the app. Refunds are issued from PayPal.

## How selling works

- **Preview** (tagged MP3) streams publicly. **Untagged MP3 / WAV / stems** are stored outside `wwwroot` and
  can only be downloaded through a paid order's secret link (`/order/{token}`).
- Every beat is either an **MP3 Lease** (untagged MP3 + WAV) or **Exclusive Rights** (MP3 + WAV + stems).
  MP3 Leases cost **$27.99** across the store, configured with `Store:DefaultLeasePrice`; older per-beat
  lease prices no longer override it. Exclusive prices are set per beat on its edit page.
  Leave the exclusive price empty to show "Make an offer" (links to email/Instagram).
- What each option includes is defined in `Services/Licensing.cs`.
- Full lease terms appear before checkout and on `/licenses`: multiple songs, a 20,000-stream limit
  per song, a two-year term, and a $50 renewal for another two years that does not reset stream limits.
  Exceeding a song's limit requires the exclusive license; if it is unavailable, further streaming must stop.
  If someone else buys the exclusive, prior leaseholders must stop all monetization. Unmonetized uploads
  remain subject to the lease term and each song's stream limit. Renewals and stream/monetization limits
  are terms displayed to buyers; the app does not automate renewal payments or monitor streaming platforms.
- Once an exclusive sells, the beat stays visible as **Sold**, with preview playback but no further
  lease or exclusive purchase options. The producer can still hide it using the dashboard.
- Drafts may be incomplete. Publishing requires a non-empty preview, MP3 and WAV; priced exclusives
  also require stems. Checkout checks the actual files again before requesting payment.
- Beats with any orders can't be hard-deleted. They're hidden instead, so payment recovery and buyer downloads stay intact.
- Durable per-beat checkout claims prevent competing exclusive purchases. PayPal capture retries use a
  stable request ID, and a background GET-only check reconciles uncertain payments every 30 seconds.
  Uncertain charges keep the beat reserved until PayPal confirms the outcome; the Sales page lets the
  producer check pending orders without charging the buyer. Refunds still require manual PayPal review.
- Paid links are saved on the buyer's browser when storage is available. `/recover-order` also accepts
  the store receipt's payment reference or PayPal order ID plus the matching buyer email. A buyer's
  PayPal transaction ID can differ from the seller's reference; support may need to look it up manually.
  Email receipts require a mail provider and are not sent automatically.

## Regression checks

```bash
dotnet test BlazorApp1.Tests/BlazorApp1.Tests.csproj
node --test tests/site.test.cjs
```

Tests use temporary SQLite databases and a fake PayPal transport; they never move real money.

## Hosting notes

- Needs a host that runs .NET 10 **with a persistent disk** (database, uploads, and login keys live in
  `App_Data/`, configurable with `Storage__Root`). Examples: a small VPS, Azure App Service, Railway/Fly.io with a volume.
- Must be served over **HTTPS** (required for PayPal and secure logins).
- Back up the `App_Data` folder regularly.
- Default upload limit is 500 MB per save (`Storage__MaxUploadMegabytes`). If you run behind nginx,
  raise `client_max_body_size` to match.
