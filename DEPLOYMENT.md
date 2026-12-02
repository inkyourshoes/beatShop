# Deploying the beat store

The repository includes a .NET 10 container definition. It has not been deployed to a hosting account. Hosting access, the final domain, the producer's admin password, and PayPal credentials must come from the owner.

## Recommended setup: one small server with Docker + Caddy

The `deploy/` folder contains a ready-made setup for one Linux server (VPS):

| File | What it does |
| --- | --- |
| `deploy/docker-compose.yml` | Runs the store plus Caddy. Caddy gets/renews the HTTPS certificate automatically, allows 512 MB uploads with no upload time limit, and is the only proxy the store trusts (fixed private IP `172.30.0.10`). The store's data lives in the `beatstore_store-data` volume. Logs are size-capped. |
| `deploy/Caddyfile` | HTTPS, `www` → main domain redirect, upload size, security headers. |
| `deploy/make-env.sh` | Asks for the domain, producer password and PayPal values (hidden input) and writes `deploy/.env` (owner-only, ignored by git). Local User Secrets do **not** transfer; this is how the server gets them. |
| `deploy/backup.sh` | SQLite-safe online backup of the whole store (database, uploads, login keys) into `/var/backups/beatstore`, keeps 14 days. |
| `deploy/restore.sh` | Restores a backup into a test volume (safe default) or, with `--replace-live`, into the stopped live store. |

Steps (the owner chooses and pays for the server and domain):

1. Create an Ubuntu 24.04 server with at least 2 GB RAM and 40+ GB disk (beats and stems add up) at any VPS provider. Install Docker Engine with the Compose plugin ([Docker's Ubuntu guide](https://docs.docker.com/engine/install/ubuntu/)). Allow only ports 22, 80 and 443 in the provider's firewall.
2. At the domain registrar, create `A` records for `@` and `www` pointing to the server's IP. Wait until they resolve.
3. Copy this repository to `/opt/beatstore` on the server (e.g. `git clone`, or `scp`/`rsync` of the folder without `App_Data`).
4. `cd /opt/beatstore && bash deploy/make-env.sh` — use **sandbox** PayPal values first.
5. `docker compose -f deploy/docker-compose.yml --env-file deploy/.env up -d --build`
6. Open `https://your-domain/healthz` (should say ok), then run the Sandbox checklist below on the real domain.
7. Schedule backups: `sudo crontab -e`, add `15 4 * * * cd /opt/beatstore && bash deploy/backup.sh >> /var/log/beatstore-backup.log 2>&1`. Copy backups off the server regularly (provider snapshots, or download them) and practise a restore with `deploy/restore.sh` into a test volume.
8. Go live: re-run `bash deploy/make-env.sh` with **live** PayPal credentials (it asks you to type LIVE), then `docker compose ... up -d` again.

Updating the site later: take a backup, `git pull` (or copy the new files), then run step 5 again. The data volume is reused.

## Hosting configuration

Use one application instance with a persistent local disk. SQLite, uploaded audio, checkout recovery records, and login encryption keys must survive container replacements and deployments.

| Setting | Required value |
| --- | --- |
| Runtime | .NET 10; the Dockerfile uses Microsoft's SDK and ASP.NET images |
| Container HTTP port | `8080`, reachable by the HTTPS reverse proxy |
| Public address | Your domain with a valid HTTPS certificate |
| Persistent mount | A named volume or persistent disk mounted at `/data` |
| Storage root | `Storage__Root=/data` |
| Replicas | One |
| Environment | `ASPNETCORE_ENVIRONMENT=Production` |
| Secrets | Host secret settings, or a private environment file outside source control |

Build from the repository root:

```sh
docker build --pull --tag beat-store:local .
```

The final image runs as the built-in non-root `app` user. `/data` is created with that user's ownership in the image. If a host bind mount or platform disk replaces that directory, give the mounted directory write access for the image's `APP_UID`; do not run the app as root to work around permissions. Microsoft's [container documentation](https://learn.microsoft.com/en-us/dotnet/core/docker/) describes the supplied runtime images and non-root user.

The build excludes `App_Data`, `.git`, environment files, local app settings, credentials, and common private key files. Set production secrets at runtime. Keep private audio outside `wwwroot`.

## Domain, HTTPS and reverse proxy

Replace the example domains in `.env.example` with the actual allowed hostnames. Configure the proxy to preserve `Host` and supply `X-Forwarded-For` and `X-Forwarded-Proto`. Set `Hosting__KnownProxies__0` to the exact immediate proxy IP that the app actually sees. The proxy's public address may differ from that internal peer address.

Keep the app's HTTP port private to the proxy. Do not enable unrestricted forwarding with `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, clear trust lists, or guess a proxy IP. Proper trust configuration lets HTTPS redirects, secure login cookies and per-client rate limits use the original request information. See Microsoft's [forwarded header guidance](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0).

The app's default limit is **500 MiB for the complete upload request**, including all selected files. Configure the proxy and hosting platform for at least **512 MiB**, and allow enough request time for large WAV/stem uploads from a phone. For nginx, `client_max_body_size 512m;` is a suitable size allowance; configure read/send timeouts for the slowest upload connection you intend to support. If the host has a lower hard limit, choose a different plan or lower the app's limit and communicate it to the producer.

## Owner-provided settings

Copy `.env.example` into the host's configuration and fill in:

- A long, unique `Admin__Password`. An empty password disables producer login. The store has one shared producer account; there is no seller signup.
- The producer username is `ShaneAlexander12`; `.env.example` and the app configuration use this value.
- The real `AllowedHosts` domain names and verified proxy IP.
- `PayPal__ClientId` and `PayPal__ClientSecret` from the producer's PayPal app. Keep the mode set to `sandbox` during testing.
- The bio, contact email (`Shanealexanderdmv@gmail.com`), and Instagram (`@Shane.Alexander`) are already configured with the owner's supplied details. `Store__About` is the introduction; `Store__AboutTagline` is the larger, centered line beneath it. Update these only if the bio changes.

The MP3 Lease is **$27.99** across the store and includes MP3 + WAV. Each beat's full terms are displayed before checkout. Do not change that price or the supplied lease terms as part of deployment.

## Sandbox test before taking payments

Use a Sandbox business app and a separate Sandbox buyer account. [PayPal's sandbox guide](https://developer.paypal.com/sandbox-testing/overview) explains these test accounts and the switch to live credentials.

1. Open the public HTTPS domain on the producer's own phone or computer. Sign in at `/admin/login`, upload a tagged preview, clean MP3 and WAV, and publish a beat. Confirm missing required files cannot be published or purchased. A priced exclusive also needs its stems archive.
2. As a customer, search the catalog, play/pause and seek a preview, navigate between pages, and confirm the audio player remains usable. Test on both a phone and a desktop browser.
3. Buy an MP3 Lease with the Sandbox buyer. Confirm the displayed and captured amount is `$27.99 USD`, the receipt identifies the right beat/license, and both MP3 and WAV download correctly. Try an unpaid or altered download link and confirm it is refused.
4. Save or print the store receipt. Open **Find your downloads** in the same browser; confirm the saved purchase link works. In another browser, use the payment email plus the **store payment reference or PayPal order ID shown on the store receipt**. Verify wrong details do not reveal a purchase.
5. Test an exclusive with two Sandbox buyers attempting payment at the same time. Only one exclusive may complete; the beat must stay visible as Sold with no lease or exclusive purchase options afterward. Existing paid download links must continue working.
6. Close the checkout tab after approving a Sandbox payment, interrupt a network request, and restart the app. Confirm the stored order is reconciled with PayPal before a buyer is told to pay again. Use the pending-order check in the producer dashboard if a payment needs review.
7. Upload a large WAV/stems request within the complete 500 MiB allowance. Check progress reporting and clear failure messages. Restart/redeploy the app and confirm uploaded audio, receipts, paid downloads, and admin login keys survive.
8. Restore a backup into an isolated test instance and check the catalog and a prior paid download. Do not test recovery against an empty replacement disk.

When all steps pass, replace both PayPal credentials with the **Live** app credentials and set `PayPal__Mode=live` together. Restart the app, verify the correct account will receive payments, and complete an owner-approved live purchase/refund check before announcing the store. This project uses PayPal's [standard checkout](https://developer.paypal.com/checkout).

## Payment recovery and customer support

The app polls uncertain payments against PayPal in rotating batches on a 30-second timer while it is running. A pending-order action also lets the producer request a check. These checks query payment state; they do not capture another payment. Webhook registration is not required for this implementation.

If PayPal's payment state cannot be verified, the beat's checkout claim stays locked. Check the order and PayPal account, restore connectivity, and retry reconciliation. Do not delete the database or manually release a claim merely because a request timed out; the customer may already have paid.

Recovery links saved in a browser only work on that device/browser until storage is cleared. Cross-device recovery requires the payment email plus a reference from this store's saved receipt. PayPal's buyer transaction ID can differ from the merchant capture ID, so customers with only their PayPal receipt may need producer help locating the transaction. PayPal explains the [different buyer and seller IDs](https://www.paypal.com/pn/cshelp/article/why-are-there-different-buyer-and-seller-transaction-ids-for-the-same-transaction-ts2265).

Automatic receipt/download emails are not configured. Adding them requires a mail service and a verified sender. Refunds are issued through PayPal; review refund and dispute handling before launch rather than assuming the app automatically synchronizes every account event.

The two-year lease, $50 renewal, stream limits, and monetization restrictions are customer-facing license terms. Renewal collection, stream monitoring, and enforcement remain manual. Complete owner-approved refund/privacy information and any additional sale documents before public launch.

## Backups and releases

Back up the **whole `/data` directory**, including `store.db`, uploaded files and the `keys` directory. Keep the backup private and separate from the host. Do not replace a deployment's persistent disk with a fresh volume.

For a straightforward consistent backup, stop the app, copy the entire directory including any SQLite sidecar files, then restart it. For backups while the app is serving requests, use a SQLite-aware backup mechanism rather than copying only a live database file. Verify restores periodically and before relying on a hosting provider's snapshot feature.

Before a release, take a restorable backup and preserve the runtime settings. Deploy the new image against the same persistent volume. Check the home page, producer login, preview audio and a known paid download after startup. Keep the prior image available, but do not roll application code back across a database schema change without checking compatibility.
