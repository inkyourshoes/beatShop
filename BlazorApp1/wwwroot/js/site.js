// Beat store client script: audio player, PayPal checkout, admin upload progress.
// Pages are server-rendered; Blazor "enhanced navigation" swaps page content without a full reload,
// so per-page setup runs on both initial load and every 'enhancedload' event.
(() => {
    "use strict";

    // ---------------------------------------------------------------- Player
    const $ = (id) => document.getElementById(id);
    const readStored = (key, fallback) => {
        try { return JSON.parse(localStorage.getItem(key)) ?? fallback; } catch { return fallback; }
    };
    const writeStored = (key, value) => {
        try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* Bookmarks still work when storage is disabled. */ }
    };
    const purchaseUrl = (url) => typeof url === "string" && /^\/order\/[a-f0-9]{48}$/.test(url);
    function savePurchase(title, url) {
        if (!purchaseUrl(url)) return;
        const stored = readStored("beatstore-purchases", []);
        const purchases = Array.isArray(stored) ? stored.filter(p => p && purchaseUrl(p.url) && p.url !== url) : [];
        purchases.unshift({ title: String(title || "Beat purchase"), url });
        writeStored("beatstore-purchases", purchases.slice(0, 100));
    }
    const audio = $("player-audio");
    const bar = $("player");
    let current = null; // { id, src, title, meta, cover, href }
    let countedPlay = new Set();

    const fmt = (s) => {
        if (!isFinite(s)) return "0:00";
        const m = Math.floor(s / 60), sec = Math.floor(s % 60);
        return `${m}:${sec.toString().padStart(2, "0")}`;
    };

    const trackFrom = (btn) => ({
        id: btn.dataset.id, src: btn.dataset.src, title: btn.dataset.title,
        meta: btn.dataset.meta, cover: btn.dataset.cover, href: btn.dataset.href, sold: btn.dataset.sold === "true"
    });

    // Queue = the unique play buttons on the current page, in order.
    const queue = () => {
        const seen = new Set();
        return [...document.querySelectorAll("main [data-play]")].map(trackFrom)
            .filter(t => !seen.has(t.id) && seen.add(t.id));
    };

    function syncButtons() {
        const playing = !audio.paused;
        document.querySelectorAll("[data-play]").forEach(btn => {
            btn.classList.toggle("is-playing", playing && current && btn.dataset.id === current.id);
        });
        bar.classList.toggle("is-playing", playing);
    }

    function load(track) {
        current = track;
        audio.src = track.src;
        $("player-title").textContent = track.title;
        $("player-title").href = track.href;
        $("player-buy").href = track.sold ? track.href : track.href + "#buy";
        $("player-buy").textContent = track.sold ? "Sold" : "Buy";
        $("player-meta").textContent = track.meta || "";
        const cover = $("player-cover");
        cover.hidden = !track.cover;
        if (track.cover) cover.src = track.cover;
        bar.hidden = false;
        document.body.classList.add("has-player");
        if ("mediaSession" in navigator) {
            navigator.mediaSession.metadata = new MediaMetadata({
                title: track.title, artist: track.meta || "",
                artwork: track.cover ? [{ src: track.cover, sizes: "512x512" }] : []
            });
        }
    }

    function play(track) {
        if (!current || current.id !== track.id) load(track);
        audio.play().catch(() => { /* autoplay blocked; user can press play */ });
        if (!countedPlay.has(track.id)) {
            countedPlay.add(track.id);
            fetch(`/api/beats/${track.id}/play`, { method: "POST" }).catch(() => { });
        }
    }

    function step(dir) {
        const q = queue();
        if (!q.length) return;
        const i = current ? q.findIndex(t => t.id === current.id) : -1;
        play(q[(i + dir + q.length) % q.length]);
    }

    document.addEventListener("click", (e) => {
        const btn = e.target.closest("[data-play]");
        if (!btn) return;
        e.preventDefault();
        const track = trackFrom(btn);
        if (current && current.id === track.id && !audio.paused) audio.pause();
        else play(track);
    });

    $("player-toggle").addEventListener("click", () => audio.paused ? audio.play() : audio.pause());
    $("player-prev").addEventListener("click", () => step(-1));
    $("player-next").addEventListener("click", () => step(1));

    const vol = $("player-volume");
    let savedVolume;
    try { savedVolume = parseFloat(localStorage.getItem("vol")); } catch { /* Use the default. */ }
    audio.volume = Number.isFinite(savedVolume) && savedVolume >= 0 && savedVolume <= 1 ? savedVolume : +vol.value;
    vol.value = audio.volume;
    vol.addEventListener("input", () => { audio.volume = vol.value; writeStored("vol", +vol.value); });

    const progress = $("player-progress");
    const fill = progress.firstElementChild;
    audio.addEventListener("timeupdate", () => {
        fill.style.width = audio.duration ? `${(audio.currentTime / audio.duration) * 100}%` : "0";
        $("player-time").textContent = `${fmt(audio.currentTime)} / ${fmt(audio.duration)}`;
    });
    progress.addEventListener("click", (e) => {
        if (!audio.duration) return;
        const r = progress.getBoundingClientRect();
        audio.currentTime = ((e.clientX - r.left) / r.width) * audio.duration;
    });
    ["play", "pause"].forEach(ev => audio.addEventListener(ev, syncButtons));
    audio.addEventListener("ended", () => step(1));

    if ("mediaSession" in navigator) {
        navigator.mediaSession.setActionHandler("previoustrack", () => step(-1));
        navigator.mediaSession.setActionHandler("nexttrack", () => step(1));
    }

    // Spacebar toggles playback (unless typing).
    document.addEventListener("keydown", (e) => {
        if (e.code !== "Space" || !current || e.target.closest("input, textarea, select, button")) return;
        e.preventDefault();
        audio.paused ? audio.play() : audio.pause();
    });

    // ---------------------------------------------------------------- PayPal checkout
    let paypalSdk = null;
    function loadPayPal(clientId, currency) {
        paypalSdk ??= new Promise((resolve, reject) => {
            const s = document.createElement("script");
            s.src = `https://www.paypal.com/sdk/js?client-id=${encodeURIComponent(clientId)}&currency=${encodeURIComponent(currency)}&intent=capture`;
            s.onload = () => resolve(window.paypal);
            s.onerror = () => { paypalSdk = null; reject(new Error("PayPal failed to load")); };
            document.head.appendChild(s);
        });
        return paypalSdk;
    }

    async function initCheckout() {
        const picker = document.querySelector("[data-checkout]");
        if (!picker || picker.dataset.bound) return;
        picker.dataset.bound = "1";

        const selected = () => picker.querySelector("input[name=license]:checked");
        const showSelected = () => {
            const r = selected();
            $("checkout-name").textContent = r ? r.dataset.name : "—";
            $("checkout-price").textContent = r ? r.dataset.price : "";
        };
        picker.addEventListener("change", showSelected);
        showSelected();

        const container = $("paypal-buttons");
        const errorBox = $("checkout-error");
        if (!container || !picker.dataset.clientId) return;

        const showError = (msg) => { errorBox.textContent = msg; errorBox.hidden = false; };
        const readError = async (res) => {
            const body = await res.text();
            try { const j = JSON.parse(body); return j.detail || j.title || "Payment could not be completed."; }
            catch { return body || "Payment could not be completed."; }
        };
        const retry = $("checkout-retry");
        const pendingKey = `beatstore-pending-${picker.dataset.beatId}`;
        let pendingId = readStored(pendingKey, null);
        if (typeof pendingId !== "string" || pendingId.length > 128) pendingId = null;
        let checking = false;
        const forgetPending = () => {
            pendingId = null;
            writeStored(pendingKey, null);
            retry.hidden = true;
            container.hidden = false;
        };
        const finishPayment = async (orderId, capture = true) => {
            if (checking) return;
            checking = true;
            pendingId = orderId;
            writeStored(pendingKey, orderId);
            retry.hidden = false;
            retry.disabled = true;
            container.hidden = true;
            showError("Checking your payment… Please keep this page open.");
            try {
                const res = await fetch(capture ? "/api/checkout/capture" : "/api/checkout/check", {
                    method: "POST", headers: { "Content-Type": "application/json" },
                    body: JSON.stringify({ orderId })
                });
                const body = await res.text();
                let result;
                try { result = JSON.parse(body); } catch { result = {}; }
                if (res.status === 200 && purchaseUrl(result.redirect)) {
                    savePurchase(document.querySelector(".beat-detail-info h1")?.textContent, result.redirect);
                    forgetPending();
                    window.location.href = result.redirect;
                    return;
                }
                showError(result.detail || "Your payment could not be confirmed. Do not buy again; check payment again or contact the producer.");
                if (result.restartCheckout) { forgetPending(); return "restart"; }
                if (res.status === 404) forgetPending();
                return null;
            } catch {
                showError("Connection lost while checking payment. Do not buy again; use Check payment again.");
            } finally {
                checking = false;
                retry.disabled = false;
            }
        };
        retry.addEventListener("click", () => { if (pendingId) finishPayment(pendingId); });
        if (pendingId) {
            retry.hidden = false;
            container.hidden = true;
            await finishPayment(pendingId, false);
        }

        try {
            const paypal = await loadPayPal(picker.dataset.clientId, picker.dataset.currency || "USD");
            container.innerHTML = "";
            await paypal.Buttons({
                style: { layout: "vertical", color: "gold", shape: "pill", label: "pay" },
                createOrder: async () => {
                    if (pendingId) throw new Error("Check your pending payment before starting another purchase.");
                    errorBox.hidden = true;
                    const res = await fetch("/api/checkout/create", {
                        method: "POST", headers: { "Content-Type": "application/json" },
                        body: JSON.stringify({ beatId: +picker.dataset.beatId, exclusive: selected()?.value === "exclusive" })
                    });
                    if (!res.ok) { const msg = await readError(res); showError(msg); throw new Error(msg); }
                    return (await res.json()).id;
                },
                onApprove: async (data, actions) => {
                    if (await finishPayment(data.orderID) === "restart") return actions.restart();
                },
                onError: () => { if (errorBox.hidden) showError("Something went wrong with PayPal. Please try again."); }
            }).render(container);
        } catch {
            if (!pendingId) showError("Couldn't load PayPal. Check your connection and refresh the page.");
        }
    }

    function initReceipts() {
        const receipt = document.querySelector("[data-order-receipt]");
        if (receipt) savePurchase(receipt.dataset.orderTitle, receipt.dataset.orderUrl);
        const list = document.querySelector("[data-saved-orders]");
        if (!list) return;
        const stored = readStored("beatstore-purchases", []);
        const purchases = Array.isArray(stored) ? stored.filter(p => p && purchaseUrl(p.url)) : [];
        if (!purchases.length) return;
        list.replaceChildren();
        const heading = document.createElement("p");
        heading.textContent = "Saved on this browser. Keep these links private; clearing browser data removes this list.";
        list.appendChild(heading);
        const items = document.createElement("ul");
        for (const purchase of purchases) {
            const item = document.createElement("li");
            const link = document.createElement("a");
            link.href = purchase.url;
            link.textContent = String(purchase.title || "Beat purchase");
            item.appendChild(link);
            items.appendChild(item);
        }
        list.appendChild(items);
    }

    // ---------------------------------------------------------------- Admin upload progress
    // Big WAV/stem uploads from a phone can take a while; show real progress instead of a frozen page.
    function initUploadForms() {
        document.querySelectorAll("[data-upload-form]").forEach(form => {
            if (form.dataset.bound) return;
            form.dataset.bound = "1";
            form.addEventListener("submit", (e) => {
                e.preventDefault();
                const box = form.querySelector(".upload-progress");
                const fillBar = box.querySelector(".upload-bar > div");
                const label = box.querySelector(".upload-label");
                const submit = form.querySelector("button[type=submit]");
                box.classList.remove("is-error");
                fillBar.style.width = "0";
                box.hidden = false;
                const tooLarge = () => `These files are too large to save together. The limit is ${form.dataset.maxLabel || "the server's upload limit"} per save. Upload the WAV and stems in separate saves, or use smaller files.`;

                // Check the size before sending, so a phone doesn't upload for minutes only to be refused.
                const total = [...form.querySelectorAll("input[type=file]")]
                    .reduce((sum, input) => sum + [...input.files].reduce((s, f) => s + f.size, 0), 0);
                const max = +form.dataset.maxBytes;
                if (max > 0 && total > max - 1024 * 1024) { fail(tooLarge()); return; }
                submit.disabled = true;

                const xhr = new XMLHttpRequest();
                xhr.open("POST", form.action);
                xhr.upload.onprogress = (ev) => {
                    if (!ev.lengthComputable) return;
                    const pct = Math.round((ev.loaded / ev.total) * 100);
                    fillBar.style.width = pct + "%";
                    label.textContent = pct < 100 ? `Uploading… ${pct}%` : "Processing…";
                };
                xhr.onload = () => {
                    if (xhr.status >= 200 && xhr.status < 400) window.location.href = xhr.responseURL;
                    else if (xhr.status === 413 || (xhr.status === 400 && max > 0 && total > max * 0.95)) fail(tooLarge());
                    else if (xhr.status === 400) fail("The form expired. Reload the page, choose the files again and save.");
                    else fail(`Upload failed (${xhr.status}). Please try again.`);
                };
                xhr.onerror = () => fail("Network error — check your connection and try again.");
                xhr.send(new FormData(form));

                function fail(msg) {
                    box.hidden = false;
                    label.textContent = msg;
                    box.classList.add("is-error");
                    submit.disabled = false;
                }
            });
        });
    }

    // ---------------------------------------------------------------- Hidden wanderer easter egg
    // He's tucked into a few spots around the site. No instructions; clicking him just makes him
    // duck away and quietly counts how many hiding spots you've discovered.
    const TOTAL_SPOTS = 7;
    let toastTimer;
    document.addEventListener("click", (e) => {
        const peeker = e.target.closest("[data-peeker]");
        if (!peeker) return;
        e.preventDefault();
        e.stopPropagation();

        const savedPeekers = readStored("peekers", []);
        const found = new Set(Array.isArray(savedPeekers) ? savedPeekers : []);
        const isNew = !found.has(peeker.dataset.peeker);
        found.add(peeker.dataset.peeker);
        writeStored("peekers", [...found]);

        peeker.classList.add("is-found");
        setTimeout(() => peeker.classList.remove("is-found"), 2600);

        const toast = $("peek-toast");
        toast.textContent = found.size >= TOTAL_SPOTS
            ? "You found every hiding spot. Respect. 👀"
            : isNew ? `Found him! ${found.size} of ${TOTAL_SPOTS} 👀` : `Already found this one (${found.size} of ${TOTAL_SPOTS})`;
        toast.classList.add("is-visible");
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => toast.classList.remove("is-visible"), 2400);
    }, true);

    // ---------------------------------------------------------------- Page lifecycle
    function onPage() {
        const toggle = document.getElementById("nav-toggle");
        if (toggle) toggle.checked = false;
        syncButtons();
        // The persistent player can outlive a catalog refresh after a sale.
        // Keep its action consistent when the current beat is rendered again.
        if (current) {
            const button = [...document.querySelectorAll("[data-play]")].find(btn => btn.dataset.id === current.id);
            if (button) {
                current.sold = button.dataset.sold === "true";
                $("player-buy").textContent = current.sold ? "Sold" : "Buy";
                $("player-buy").href = current.sold ? current.href : current.href + "#buy";
            }
        }
        initCheckout();
        initUploadForms();
        initReceipts();
    }

    onPage();
    if (window.Blazor?.addEventListener) Blazor.addEventListener("enhancedload", onPage);
})();
