# Beat Store

A beat-selling site built with ASP.NET Core Blazor (.NET 10): a public catalog with a persistent audio
player, license tiers, PayPal checkout with instant downloads, and a phone-friendly producer dashboard
for uploading and managing beats.

## Run locally

```bash
cd BlazorApp1
dotnet run
```

- Store: http://localhost:5xxx
- Producer dashboard: `/admin` (dev login: `admin` / `dev-only-change-me`, set in `appsettings.Development.json`)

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
- Every beat is either a **Lease** (untagged MP3 + WAV) or **Exclusive Rights** (MP3 + WAV + stems).
  Both prices are set per beat on its edit page. The default lease price is `Store:DefaultLeasePrice`.
  Leave the exclusive price empty to show "Make an offer" (links to email/Instagram).
- What each option includes is defined in `Services/Licensing.cs`.
- Once an exclusive sells, the beat is pulled from the store automatically.
- Beats with sales can't be hard-deleted. They're hidden instead, so buyers keep their downloads.

## Hosting notes

- Needs a host that runs .NET 10 **with a persistent disk** (database, uploads, and login keys live in
  `App_Data/`, configurable with `Storage__Root`). Examples: a small VPS, Azure App Service, Railway/Fly.io with a volume.
- Must be served over **HTTPS** (required for PayPal and secure logins).
- Back up the `App_Data` folder regularly.
- Default upload limit is 500 MB per save (`Storage__MaxUploadMegabytes`). If you run behind nginx,
  raise `client_max_body_size` to match.
