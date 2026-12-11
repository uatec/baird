"use strict";
// The phone preview's Baird: stands in for WebSocket and answers the phone app's requests from canned messages written by
// Baird.Tests/NewUi/PhoneSpaceFixtures.cs (BAIRD_PHONE_FIXTURES=tools/phone-preview/fixtures dotnet test --filter PhoneSpaceFixtures).
// provider/<key>/<name> URLs are pointed at Baird/Assets (as Baird's own route serves them); art/<ref> is a stand-in per kind (below)
// (&art=0: the placeholders). window.fakeBaird: the log of requests, and drop() (the socket goes, the app reconnects).
(function () {
  const params = new URLSearchParams(location.search);
  const FIXTURES = params.get("fixtures") || "fixtures/";
  const STEP_MS = Number(params.get("step") || 120); // between a stream's messages
  const SHOW_STEP_MS = Number(params.get("showStep") || 0) || undefined; // a title page arriving slowly (its messages this far apart)
  const HOLD_STEP_MS = Number(params.get("holdStep") || 1200); // a hold's "looking" stays up this long before its options
  const PLAY = params.get("play") || ""; // a title's play: "open" (nothing plays it: its page), "start" (it starts), "fail"; else ok
  const PLAY_MS = Number(params.get("playStep") || 600); // how long a play or watchlist press takes to answer
  const EMPTY_SCOPE = params.get("emptyScope") || ""; // that scope's page has nothing in it
  const FAIL_SCOPE = params.get("failScope") || ""; // that scope's page fails (after failStep ms)
  const FAIL_MS = Number(params.get("failStep") || 1500);
  const ASSETS = "../../Baird/Assets/";
  const FONTS = {
    netflix: ["NetflixSans-Regular.ttf", "NetflixSans-Bold.ttf"], disney: ["Inspire-Regular.ttf", "Inspire-Bold.otf"],
    iplayer: ["BBCReithSans-Regular.ttf", "BBCReithSans-Bold.ttf"], prime: ["AmazonEmber-Regular.ttf", "AmazonEmber-Bold.ttf"],
  };
  const files = {};
  function load(name) {
    if (!(name in files)) files[name] = fetch(FIXTURES + name).then(r => (r.ok ? r.json() : null)).catch(() => null);
    return files[name];
  }
  /** As Baird's remote/provider/<key>/<name> route (PhoneProviderAssets.Read). */
  function asset(url) {
    const m = /^provider\/([a-z0-9]+)\/(.+)$/.exec(url);
    if (!m) return url;
    const [, key, name] = m, own = FONTS[key];
    if (name === "logo.png") return ASSETS + "Providers/" + key + ".png";
    if (name === "wordmark.png") return ASSETS + "Providers/" + key + "-wordmark.png";
    if (name === "body.ttf") return own ? ASSETS + "Fonts/Providers/" + own[0] : ASSETS + "Fonts/InstrumentSans-Regular.ttf";
    if (own && name.startsWith("title-bold")) return ASSETS + "Fonts/Providers/" + own[1];
    if (own && name.startsWith("title")) return ASSETS + "Fonts/Providers/" + own[0];
    return url;
  }
  function rewrite(v) {
    if (typeof v === "string") return asset(v);
    if (Array.isArray(v)) return v.map(rewrite);
    if (v && typeof v === "object") { const o = {}; for (const k in v) o[k] = rewrite(v[k]); return o; }
    return v;
  }
  /** Which space each tile's ref came from (a title page or hold answers from that service's file). */
  const refSpace = {}, refTitle = {};
  function noteRefs(m) {
    if (m.t !== "space") return;
    for (const r of m.rows || []) for (const i of r.items || []) { refSpace[i.ref] = m.key; refTitle[i.ref] = i.title; }
    for (const i of m.hero || []) { refSpace[i.ref] = m.key; refTitle[i.ref] = i.title; }
  }

  const log = [];
  let current = null;
  window.fakeBaird = {
    log: log,
    /** Baird drops the socket (as when it restarts or Wi-Fi blips); the app reconnects by itself. */
    drop() { if (current) current._drop(); },
  };

  class FakeSocket {
    constructor(url) {
      this.url = url;
      this.readyState = FakeSocket.CONNECTING;
      this._timers = [];
      current = this;
      setTimeout(() => {
        if (this.readyState !== FakeSocket.CONNECTING) return;
        this.readyState = FakeSocket.OPEN;
        log.push({ open: true });
        if (this.onopen) this.onopen({});
      }, 30);
    }
    send(text) {
      const m = JSON.parse(text);
      log.push(m);
      this._answer(m);
    }
    close() { this._drop(true); }
    _drop(quiet) {
      if (this.readyState === FakeSocket.CLOSED) return;
      this.readyState = FakeSocket.CLOSED;
      this._timers.forEach(clearTimeout);
      log.push({ closed: true });
      if (this.onclose) setTimeout(() => this.onclose({ reason: "", code: quiet ? 1000 : 1006 }), 0);
    }
    _deliver(messages, id, step, after) {
      messages.forEach((m, i) => this._timers.push(setTimeout(() => {
        if (this.readyState !== FakeSocket.OPEN) return;
        const out = rewrite(Object.assign({}, m, { id: id }));
        noteRefs(out);
        if (this.onmessage) this.onmessage({ data: JSON.stringify(out) });
      }, (after || 20) + i * (step || STEP_MS))));
    }
    async _answer(m) {
      const id = m.id;
      const one = (o) => this._deliver([Object.assign({ id: id }, o)], id);
      const from = async (names, fallback, step) => {
        for (const n of names) { const f = await load(n); if (f) { this._deliver(f, id, step); return; } }
        if (fallback) one(fallback);
      };
      switch (m.t) {
        case "home": return from(["home.json"], { t: "home", apps: [], rows: [] });
        case "space":
          if (m.scope && m.scope === EMPTY_SCOPE) return this._deliver([{ t: "space", done: false, key: m.key, rows: [] }, { t: "space", done: true, key: m.key, rows: [] }], id);
          if (m.scope && m.scope === FAIL_SCOPE) return this._deliver([{ t: "done", ok: false, message: "The " + m.scope + " page didn't load." }], id, 0, FAIL_MS);
          return from(m.scope ? ["space-" + m.key + "-" + m.scope + ".json", "space-" + m.key + ".json"] : ["space-" + m.key + ".json"],
          { t: "done", ok: false, message: "Baird doesn't know that service." });
        // A space's title page: its own file, else its request-only one (show-prime-request-only.json), else Netflix's.
        case "show": return from(["show-" + (refSpace[m.ref] || "netflix") + ".json", "show-" + (refSpace[m.ref] || "netflix") + "-request-only.json", "show-netflix.json"],
          { t: "done", ok: false, message: "No page here." }, SHOW_STEP_MS);
        case "hold": return from(["hold-" + (refSpace[m.ref] || "netflix") + ".json", "hold-netflix.json"], { t: "hold", title: "", actions: [] }, HOLD_STEP_MS);
        case "search": return from(["search-" + (m.provider || "all") + ".json"],
          { t: "results", done: true, pending: [], live: [], onDemand: [], onTv: [], youTube: [] });
        case "play":
          if (PLAY === "open") return this._deliver([{ t: "done", ok: true, message: "", open: { ref: m.ref, title: refTitle[m.ref] || "" } }], id, 0, PLAY_MS);
          if (PLAY === "start") return this._deliver([{ t: "done", ok: true, message: "Playing on the TV.", started: m.ref }], id, 0, PLAY_MS);
          if (PLAY === "fail") return this._deliver([{ t: "done", ok: false, message: "That can't be played." }], id, 0, PLAY_MS);
          return one({ t: "done", ok: true, message: "" });
        case "action":
          // A hero's watchlist button: what it didn't say (as Baird's TitleActAsync with "listed").
          if (m.action === "watchlist" && typeof m.listed === "boolean")
            return this._deliver([{ t: "done", ok: true, listed: !m.listed, message: m.listed ? "Removed from your watchlist" : "Added to your watchlist" }], id, 0, PLAY_MS);
          return one({ t: "done", ok: true, message: "" });
        case "recent": return one({ t: "recent", terms: [] });
        case "guide": return one({ t: "guide", channels: [] });
        case "settings": return one({ t: "settings", rows: [] });
        case "key": case "text": case "backspace": case "remember": return;
        default: return one({ t: "done", ok: true, message: "" });
      }
    }
  }
  FakeSocket.CONNECTING = 0; FakeSocket.OPEN = 1; FakeSocket.CLOSING = 2; FakeSocket.CLOSED = 3;
  window.WebSocket = FakeSocket;

  // As Baird's art/<ref> and art/wide/<ref> routes, with a stand-in per kind (&art=0: none, the placeholders): a blue 16:9
  // "BACKDROP" for wide art, an orange 2:3 "POSTER" for the rest, so a poster cropped into a landscape tile shows at once.
  if (params.get("art") !== "0") {
    const pic = (w, h, fill, word) => "data:image/svg+xml," + encodeURIComponent(
      `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}"><rect width="${w}" height="${h}" fill="${fill}"/>` +
      `<rect x="4" y="4" width="${w - 8}" height="${h - 8}" fill="none" stroke="#fff" stroke-width="4"/>` +
      `<text x="50%" y="50%" fill="#fff" font-family="sans-serif" font-size="${Math.round(w / 9)}" font-weight="700" text-anchor="middle" dominant-baseline="middle">${word}</text></svg>`);
    const WIDE = pic(320, 180, "#1f5fbf", "BACKDROP"), POSTER = pic(200, 300, "#c46a12", "POSTER");
    const swap = img => {
      const src = img.getAttribute("src") || "";
      if (src.startsWith("art/wide/")) img.src = WIDE;
      else if (src.startsWith("art/")) img.src = POSTER;
    };
    new MutationObserver(list => {
      for (const m of list) {
        if (m.type === "attributes") swap(m.target);
        else m.addedNodes.forEach(n => { if (n.nodeType !== 1) return; if (n.tagName === "IMG") swap(n); else n.querySelectorAll("img").forEach(swap); });
      }
    }).observe(document, { subtree: true, childList: true, attributes: true, attributeFilter: ["src"] });
  }
})();
