// Beat store client script: audio player, PayPal checkout, admin upload progress.
// Pages are server-rendered; Blazor "enhanced navigation" swaps page content without a full reload,
// so per-page setup runs on both initial load and every 'enhancedload' event.
(() => {
    "use strict";

    // ---------------------------------------------------------------- Player
    const $ = (id) => document.getElementById(id);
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
        meta: btn.dataset.meta, cover: btn.dataset.cover, href: btn.dataset.href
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
        $("player-buy").href = track.href + "#buy";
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
    audio.volume = parseFloat(localStorage.getItem("vol") ?? vol.value);
    vol.value = audio.volume;
    vol.addEventListener("input", () => { audio.volume = vol.value; localStorage.setItem("vol", vol.value); });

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
        if (!picker) return;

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
            try { const j = await res.json(); return j.detail || j.title || j; } catch { return await res.text(); }
        };

        try {
            const paypal = await loadPayPal(picker.dataset.clientId, picker.dataset.currency || "USD");
            container.innerHTML = "";
            await paypal.Buttons({
                style: { layout: "vertical", color: "gold", shape: "pill", label: "pay" },
                createOrder: async () => {
                    errorBox.hidden = true;
                    const res = await fetch("/api/checkout/create", {
                        method: "POST", headers: { "Content-Type": "application/json" },
                        body: JSON.stringify({ beatId: +picker.dataset.beatId, exclusive: selected()?.value === "exclusive" })
                    });
                    if (!res.ok) { const msg = await readError(res); showError(msg); throw new Error(msg); }
                    return (await res.json()).id;
                },
                onApprove: async (data) => {
                    const res = await fetch("/api/checkout/capture", {
                        method: "POST", headers: { "Content-Type": "application/json" },
                        body: JSON.stringify({ orderId: data.orderID })
                    });
                    if (!res.ok) { showError(await readError(res)); return; }
                    window.location.href = (await res.json()).redirect;
                },
                onError: () => { if (errorBox.hidden) showError("Something went wrong with PayPal. Please try again."); }
            }).render(container);
        } catch {
            showError("Couldn't load PayPal. Check your connection and refresh the page.");
        }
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
                box.hidden = false;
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
                    else if (xhr.status === 413) fail("File too large for the server's upload limit.");
                    else fail(`Upload failed (${xhr.status}). Please try again.`);
                };
                xhr.onerror = () => fail("Network error — check your connection and try again.");
                xhr.send(new FormData(form));

                function fail(msg) {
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

        const found = new Set(JSON.parse(localStorage.getItem("peekers") || "[]"));
        const isNew = !found.has(peeker.dataset.peeker);
        found.add(peeker.dataset.peeker);
        localStorage.setItem("peekers", JSON.stringify([...found]));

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
        initCheckout();
        initUploadForms();
    }

    onPage();
    if (window.Blazor?.addEventListener) Blazor.addEventListener("enhancedload", onPage);
})();
