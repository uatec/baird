"use strict";
// The phone preview's Baird: stands in for WebSocket and answers the phone app's requests from canned messages written by
// Baird.Tests/NewUi/PhoneSpaceFixtures.cs (BAIRD_PHONE_FIXTURES=tools/phone-preview/fixtures dotnet test --filter PhoneSpaceFixtures).
// provider/<key>/<name> URLs are pointed at Baird/Assets (as Baird's own route serves them); art/<ref> isn't served, so tiles
// show their placeholders. window.fakeBaird: the log of requests, and drop() (the socket goes, the app reconnects).
(function () {
  const params = new URLSearchParams(location.search);
  const FIXTURES = params.get("fixtures") || "fixtures/";
  const STEP_MS = Number(params.get("step") || 120); // between a stream's messages
  const SHOW_STEP_MS = Number(params.get("showStep") || 0) || undefined; // a title page arriving slowly (its messages this far apart)
  const HOLD_STEP_MS = Number(params.get("holdStep") || 1200); // a hold's "looking" stays up this long before its options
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
  const refSpace = {};
  function noteRefs(m) {
    if (m.t !== "space") return;
    for (const r of m.rows || []) for (const i of r.items || []) refSpace[i.ref] = m.key;
    for (const i of m.hero || []) refSpace[i.ref] = m.key;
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
    _deliver(messages, id, step) {
      messages.forEach((m, i) => this._timers.push(setTimeout(() => {
        if (this.readyState !== FakeSocket.OPEN) return;
        const out = rewrite(Object.assign({}, m, { id: id }));
        noteRefs(out);
        if (this.onmessage) this.onmessage({ data: JSON.stringify(out) });
      }, 20 + i * (step || STEP_MS))));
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
        case "space": return from(m.scope ? ["space-" + m.key + "-" + m.scope + ".json", "space-" + m.key + ".json"] : ["space-" + m.key + ".json"],
          { t: "done", ok: false, message: "Baird doesn't know that service." });
        // A space's title page: its own file, else its request-only one (show-prime-request-only.json), else Netflix's.
        case "show": return from(["show-" + (refSpace[m.ref] || "netflix") + ".json", "show-" + (refSpace[m.ref] || "netflix") + "-request-only.json", "show-netflix.json"],
          { t: "done", ok: false, message: "No page here." }, SHOW_STEP_MS);
        case "hold": return from(["hold-" + (refSpace[m.ref] || "netflix") + ".json", "hold-netflix.json"], { t: "hold", title: "", actions: [] }, HOLD_STEP_MS);
        case "search": return from(["search-" + (m.provider || "all") + ".json"],
          { t: "results", done: true, pending: [], live: [], onDemand: [], onTv: [], youTube: [] });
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
})();
