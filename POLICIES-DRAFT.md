# Refund & privacy information — DRAFT for Shane's review

**Status: not published on the site.** Nothing here is legal advice. Items marked **[DECIDE]** are business
choices only Shane can make; the suggested wording is a placeholder, not a recommendation. Everything else
describes what the store's software actually does today (checked against the code on 2026-12-02).
Once approved, the text can be added as a `/policies` page linked from the footer and checkout.

---

## Part 1 — Refunds & digital delivery (customer-facing draft)

**What you're buying.** Beats are digital downloads delivered instantly after PayPal confirms payment.
An MP3 Lease ($27.99) includes the untagged MP3 and WAV files under the lease terms shown at checkout.
Exclusive Rights include MP3, WAV and track stems, and the beat is then marked Sold.

**Previews.** Every beat has a free tagged preview so you can hear it fully before buying.

**Refunds.** **[DECIDE — pick one, or write your own]**
- (a) "All sales are final because files are delivered immediately. If a file is missing, broken, or not
  what was described, contact us within **[N] days** and we'll fix it or refund you."
- (b) "Refunds are available within **[N] days** of purchase if you haven't used the beat in a released song."
- (c) Something else.

**Duplicate or accidental purchases.** **[DECIDE]** Suggested: "If you were charged twice for the same
beat and license, contact us and we'll refund the duplicate."

**Exclusive purchases.** **[DECIDE]** Whether an exclusive can ever be refunded, and if so, what happens
to the beat (see the manual-process note below).

**How refunds are paid.** Refunds are issued through PayPal to the original payment method.
**[DECIDE]** How fast you aim to answer requests (e.g. "within 3 business days").

**What a refund means for your license.** **[DECIDE]** Suggested: "A refunded purchase ends your license.
You must stop using the beat and delete the files."

**Lost download links.** Your private download page is shown right after payment and saved in your browser.
You can also go to **Find your downloads** and enter your payment email plus the reference shown on the
store receipt. If you only have your PayPal email receipt, contact us and we'll locate your order.

**Contact.** Shanealexanderdmv@gmail.com · Instagram @Shane.Alexander

### Manual processes behind this policy (for Shane, not customers)

- Refunds are done **in your PayPal account**, not in the store dashboard. The store does **not** learn
  about refunds or disputes automatically.
- After a refund, the buyer's **download link keeps working** and the Sales page still shows "Paid".
  There is currently no "revoke"/"mark refunded" button. **[DECIDE]** whether you want one added
  (small change: it would switch the order to Refunded and disable its downloads).
- Refunding an **exclusive** does **not** put the beat back on sale; it stays Sold. Re-listing it would
  need a small code change **[DECIDE]** — and would affect prior leaseholders who were told to stop monetizing.
- PayPal chargebacks/disputes are handled in PayPal's Resolution Center.
- **[DECIDE]** Whether to also review PayPal's Seller Protection rules for digital goods (they generally
  cover less for intangible items).

---

## Part 2 — Privacy notice (customer-facing draft)

**Who we are.** This store is run by Shane Alexander (The Medicine Cabinet).
Contact: Shanealexanderdmv@gmail.com. **[DECIDE]** Whether to list a business name/location
(some laws expect a contact address).

**What we collect when you buy.** PayPal processes your payment. We never see or store your card or bank
details. After payment, PayPal tells us and we store:
- your name and email address as provided by PayPal,
- what you bought, the price, the date, and PayPal's order/payment reference numbers,
- how many times your download link has been used.

**Why.** To deliver your files, let you recover your downloads, provide support, keep business/tax records,
and handle refunds or disputes.

**How long.** **[DECIDE]** The store currently keeps order records **indefinitely** (there is no automatic
deletion). Suggested: "We keep order records for **[7] years** for tax and licensing records," and Shane
deletes older ones manually on request.

**What's stored in your browser.** No advertising or analytics cookies. The site uses:
- a security cookie that protects forms (required for the site to work),
- your browser's local storage for: links to purchases made in this browser, your player volume, a
  checkout-in-progress marker, and the hidden-character game progress. These stay on your device;
  clearing site data removes them.

**Services that receive data.**
- **PayPal** — payment processing, and PayPal's checkout script loads on beat pages
  ([PayPal Privacy Statement](https://www.paypal.com/us/legalhub/privacy-full)).
- **Google Fonts** — the site's fonts load from Google's servers, which receive your IP address and browser
  details. **[DECIDE]** Keep this, or have the fonts served from the store's own server instead
  (a small change that removes Google from the list).
- **Hosting provider** — **[FILL IN once chosen]** stores the site and its data.

**What we don't do.** We don't sell your information, don't send marketing email (the store sends no
emails at all), and don't use analytics or advertising trackers.
Play counts on beats are anonymous totals.

**Security.** Download links are long random secrets — anyone with the link can download, so keep it private.
Payment details stay with PayPal. **[DECIDE]** Whether to state anything about backups (backups contain
order records and are kept for **[14] days** on the server by default, plus any off-site copy).

**Your choices.** Email us to ask for a copy of, or deletion of, your order information. **[DECIDE]**
Note that deleting an order also removes your ability to recover your downloads, and some records may need
to be kept for tax purposes. (Deletion is a manual task for Shane today; there is no self-service button.)

**Age.** **[DECIDE]** e.g. "This store is not directed to children under 13."

**Changes.** We'll update this page and the date at the top when this notice changes.

---

## Part 3 — What is automated vs. manual (for Shane)

| Area | Automated by the store | Manual for Shane |
| --- | --- | --- |
| Payment capture & instant download page | Yes | — |
| Correct price ($27.99 lease / per-beat exclusive) | Yes, checked against PayPal's captured amount | — |
| Exclusive → beat marked Sold, no more sales | Yes | — |
| Payment recovery if a browser closes mid-checkout | Yes (checks PayPal every 30 s, never charges twice) | Check "Pending" orders on the Sales page if one stays stuck |
| Buyer finds lost downloads | Yes (saved in browser, or email + receipt reference) | Buyers with only a PayPal receipt: look up the order on the Sales page and send the link |
| Receipt / download emails | **No** — no email is sent | Email the download link if a buyer asks |
| Refunds & disputes | **No** | Done in PayPal; access is not revoked automatically |
| $50 lease renewals | **No** | Invoice/collect manually (e.g. a PayPal invoice) |
| 20,000-stream limits, monetization rules | **No** monitoring | Enforcement is manual |
| Telling leaseholders an exclusive sold | **No** | Their emails are on the Sales page |
| Backups | Script provided; runs nightly once scheduled on the server | Copy backups off the server; test a restore |
