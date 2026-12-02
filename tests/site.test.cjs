const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const source = fs.readFileSync(path.join(__dirname, "../BlazorApp1/wwwroot/js/site.js"), "utf8");
const purchaseUrl = "/order/" + "a".repeat(48);
const tick = () => new Promise(resolve => setImmediate(resolve));

// Only browser surfaces site.js uses are represented. Fetch and PayPal stay
// isolated, so these cases cannot create orders or contact payment services.
class Element {
    constructor(tag = "div") {
        this.tagName = tag.toUpperCase();
        this.dataset = {};
        this.children = [];
        this.listeners = new Map();
        this.hidden = false;
        this.disabled = false;
        this.textContent = "";
        this.style = {};
        this.htmlWrites = [];
        const classes = new Set();
        this.classList = {
            add: name => classes.add(name),
            remove: name => classes.delete(name),
            toggle: (name, enabled) => enabled ? classes.add(name) : classes.delete(name)
        };
    }

    addEventListener(name, handler) {
        const handlers = this.listeners.get(name) || [];
        handlers.push(handler);
        this.listeners.set(name, handlers);
    }

    async dispatch(name, event = {}) {
        await Promise.all((this.listeners.get(name) || []).map(handler => handler(event)));
        await tick();
    }

    appendChild(child) {
        this.children.push(child);
        if (child.tagName === "SCRIPT") child.onload();
        return child;
    }

    replaceChildren(...children) { this.children = children; }
    set innerHTML(value) { this.htmlWrites.push(value); }
    get innerHTML() { return this.htmlWrites.at(-1) || ""; }
}

function browser({ checkout = true, savedOrders = false, receipt = null, playButtons = [],
    title = "Jevelin", storage = {}, storageDisabled = false, responses = [] } = {}) {
    const ids = new Map();
    for (const id of ["player-audio", "player", "player-toggle", "player-prev", "player-next",
        "player-volume", "player-progress", "player-title", "player-buy", "player-meta", "player-cover", "checkout-name", "checkout-price", "paypal-buttons",
        "checkout-error", "checkout-retry"]) ids.set(id, new Element());
    const audio = ids.get("player-audio");
    audio.paused = true;
    audio.play = async () => { audio.paused = false; };
    audio.pause = () => { audio.paused = true; };
    ids.get("player-volume").value = "0.9";
    ids.get("player-progress").firstElementChild = new Element();
    ids.get("checkout-error").hidden = true;
    ids.get("checkout-retry").hidden = true;
    const picker = new Element();
    picker.dataset = { beatId: "7", clientId: "test-client", currency: "USD" };
    const lease = new Element("input");
    lease.value = "lease";
    lease.dataset = { price: "$27.99", name: "MP3 Lease" };
    picker.querySelector = selector => selector === "input[name=license]:checked" ? lease : null;
    const heading = new Element("h1");
    heading.textContent = title;
    const list = savedOrders ? new Element() : null;
    const receiptElement = receipt ? new Element() : null;
    if (receiptElement) receiptElement.dataset = { orderTitle: receipt.title, orderUrl: receipt.url };
    const document = new Element("document");
    document.getElementById = id => ids.get(id) || null;
    document.querySelector = selector => ({
        "[data-checkout]": checkout ? picker : null,
        ".beat-detail-info h1": heading,
        "[data-saved-orders]": list,
        "[data-order-receipt]": receiptElement
    })[selector] || null;
    document.querySelectorAll = selector => selector.includes("[data-play]") ? playButtons : [];
    document.createElement = tag => new Element(tag);
    document.head = new Element("head");
    document.body = new Element("body");
    const values = new Map(Object.entries(storage));
    const localStorage = {
        getItem(key) {
            if (storageDisabled) throw new Error("Storage disabled");
            return values.get(key) ?? null;
        },
        setItem(key, value) {
            if (storageDisabled) throw new Error("Storage disabled");
            values.set(key, String(value));
        }
    };
    const calls = [];
    let buttons;
    let markReady;
    const ready = new Promise(resolve => { markReady = resolve; });
    const window = {
        location: { href: "/beats/jevelin" },
        paypal: {
            Buttons(config) {
                buttons = config;
                return { render: async () => { markReady(); } };
            }
        }
    };
    const fetch = async (url, options) => {
        calls.push({ url, body: options.body ? JSON.parse(options.body) : null });
        if (url.endsWith("/play")) return { status: 204, ok: true };
        const response = responses.shift();
        if (!response) throw new Error("Unexpected fetch: " + url);
        if (response instanceof Error) throw response;
        const body = JSON.stringify(response.body);
        return {
            status: response.status,
            ok: response.status >= 200 && response.status < 300,
            text: async () => body,
            json: async () => JSON.parse(body)
        };
    };
    vm.runInNewContext(source, { document, localStorage, window, navigator: {}, fetch,
        setTimeout, clearTimeout, console }, { filename: "site.js" });
    return { ids, picker, audio, list, document, values, calls, window,
        ready: checkout ? ready : tick(), get buttons() { return buttons; } };
}

test("202 keeps a pending payment recoverable and blocks a second purchase", async () => {
    const page = browser({ responses: [{ status: 202, body: { detail: "Payment is being checked." } }] });
    await page.ready;
    await page.buttons.onApprove({ orderID: "PAYPAL-ONE" }, { restart: assert.fail });
    assert.equal(page.window.location.href, "/beats/jevelin");
    assert.equal(page.ids.get("checkout-retry").hidden, false);
    assert.equal(page.ids.get("checkout-retry").disabled, false);
    assert.equal(page.ids.get("paypal-buttons").hidden, true);
    assert.equal(JSON.parse(page.values.get("beatstore-pending-7")), "PAYPAL-ONE");
    assert.match(page.ids.get("checkout-error").textContent, /being checked/);
    await assert.rejects(page.buttons.createOrder(), /pending payment/);
    assert.equal(page.calls.length, 1);
});

test("retry of the same payment redirects after confirmation and saves the purchase", async () => {
    const page = browser({ responses: [
        { status: 202, body: { detail: "Still checking." } },
        { status: 200, body: { redirect: purchaseUrl } }
    ] });
    await page.ready;
    await page.buttons.onApprove({ orderID: "PAYPAL-ONE" }, { restart: assert.fail });
    await page.ids.get("checkout-retry").dispatch("click");
    assert.equal(page.window.location.href, purchaseUrl);
    assert.deepEqual(page.calls.map(call => call.body.orderId), ["PAYPAL-ONE", "PAYPAL-ONE"]);
    assert.equal(JSON.parse(page.values.get("beatstore-pending-7")), null);
    assert.deepEqual(JSON.parse(page.values.get("beatstore-purchases")), [{ title: "Jevelin", url: purchaseUrl }]);
});

test("a stored pending payment is checked without initiating another capture on reload", async () => {
    const page = browser({
        storage: { "beatstore-pending-7": JSON.stringify("PENDING-ORDER") },
        responses: [{ status: 202, body: { detail: "Still checking." } }]
    });
    await page.ready;
    assert.equal(page.calls[0].url, "/api/checkout/check");
    assert.equal(page.window.location.href, "/beats/jevelin");
    assert.equal(page.ids.get("checkout-retry").hidden, false);
});

test("disabled browser storage does not prevent checkout or an in-memory retry", async () => {
    const page = browser({ storageDisabled: true, responses: [
        { status: 202, body: { detail: "Still checking." } },
        { status: 200, body: { redirect: purchaseUrl } }
    ] });
    await page.ready;
    assert.equal(page.audio.volume, 0.9);
    await page.buttons.onApprove({ orderID: "MEMORY-ORDER" }, { restart: assert.fail });
    await page.ids.get("checkout-retry").dispatch("click");
    assert.equal(page.window.location.href, purchaseUrl);
    assert.deepEqual(page.calls.map(call => call.body.orderId), ["MEMORY-ORDER", "MEMORY-ORDER"]);
});

test("corrupt storage falls back safely and is replaced by a confirmed purchase", async () => {
    const page = browser({ storage: {
        vol: "NaN", "beatstore-pending-7": "{broken", "beatstore-purchases": "{broken"
    }, responses: [{ status: 200, body: { redirect: purchaseUrl } }] });
    await page.ready;
    assert.equal(page.audio.volume, 0.9);
    await page.buttons.onApprove({ orderID: "NEW-ORDER" }, { restart: assert.fail });
    assert.equal(page.window.location.href, purchaseUrl);
    assert.deepEqual(JSON.parse(page.values.get("beatstore-purchases")), [{ title: "Jevelin", url: purchaseUrl }]);
});

test("saved purchase titles render as text and unsafe links are filtered", async () => {
    const title = '<img src=x onerror="alert(1)">';
    const page = browser({ checkout: false, savedOrders: true, storage: {
        "beatstore-purchases": JSON.stringify([
            { title, url: purchaseUrl },
            { title: "Bad script", url: "javascript:alert(1)" },
            { title: "External", url: "https://example.com/order/" + "b".repeat(48) }
        ])
    } });
    await page.ready;
    const items = page.list.children[1];
    assert.equal(items.tagName, "UL");
    assert.equal(items.children.length, 1);
    const link = items.children[0].children[0];
    assert.equal(link.tagName, "A");
    assert.equal(link.href, purchaseUrl);
    assert.equal(link.textContent, title);
    assert.deepEqual(page.list.htmlWrites, []);
    assert.deepEqual(link.htmlWrites, []);
    assert.equal(link.children.length, 0);
});

test("a receipt saves its private download link for later browser recovery", async () => {
    const page = browser({ checkout: false, savedOrders: true, receipt: { title: "Jevelin", url: purchaseUrl } });
    await page.ready;
    assert.deepEqual(JSON.parse(page.values.get("beatstore-purchases")), [{ title: "Jevelin", url: purchaseUrl }]);
    assert.equal(page.list.children[1].children[0].children[0].href, purchaseUrl);
});

test("confirmed funding decline restarts PayPal and permits a new order", async () => {
    let restarts = 0;
    const page = browser({ responses: [
        { status: 409, body: { detail: "Choose another payment method.", restartCheckout: true } },
        { status: 200, body: { id: "NEW-PAYPAL-ORDER" } }
    ] });
    await page.ready;
    await page.buttons.onApprove({ orderID: "DECLINED-ORDER" }, { restart: () => { restarts++; } });
    assert.equal(restarts, 1);
    assert.equal(page.ids.get("checkout-retry").hidden, true);
    assert.equal(page.ids.get("paypal-buttons").hidden, false);
    assert.equal(JSON.parse(page.values.get("beatstore-pending-7")), null);
    assert.equal(await page.buttons.createOrder(), "NEW-PAYPAL-ORDER");
    assert.equal(page.calls[1].url, "/api/checkout/create");
    assert.deepEqual(page.calls[1].body, { beatId: 7, exclusive: false });
});

test("an invalid payment redirect is not followed or saved", async () => {
    const page = browser({ responses: [{ status: 200, body: { redirect: "https://example.com/steal" } }] });
    await page.ready;
    await page.buttons.onApprove({ orderID: "PAYPAL-ONE" }, { restart: assert.fail });
    assert.equal(page.window.location.href, "/beats/jevelin");
    assert.equal(page.values.has("beatstore-purchases"), false);
    assert.equal(page.ids.get("checkout-retry").hidden, false);
});

test("preview player shows Sold instead of Buy for an exclusive sale", async () => {
    const playButton = new Element("button");
    playButton.dataset = { id: "7", src: "/media/preview/7", title: "Jevelin", href: "/beats/jevelin", sold: "true" };
    const page = browser({ checkout: false, playButtons: [playButton] });
    await page.ready;
    await page.document.dispatch("click", {
        target: { closest: selector => selector === "[data-play]" ? playButton : null },
        preventDefault() {}
    });
    assert.equal(page.audio.paused, false);
    assert.equal(page.ids.get("player-buy").textContent, "Sold");
    assert.equal(page.ids.get("player-buy").href, "/beats/jevelin");
});

test("preview player restores Buy when switching from a sold beat to an available beat", async () => {
    const sold = new Element("button");
    sold.dataset = { id: "7", src: "/media/preview/7", title: "Sold beat", href: "/beats/sold", sold: "true" };
    const available = new Element("button");
    available.dataset = { id: "8", src: "/media/preview/8", title: "Available beat", href: "/beats/available", sold: "false" };
    const page = browser({ checkout: false, playButtons: [sold, available] });
    await page.ready;
    const event = button => ({ target: { closest: selector => selector === "[data-play]" ? button : null }, preventDefault() {} });
    await page.document.dispatch("click", event(sold));
    await page.document.dispatch("click", event(available));
    assert.equal(page.ids.get("player-buy").textContent, "Buy");
    assert.equal(page.ids.get("player-buy").href, "/beats/available#buy");
});
