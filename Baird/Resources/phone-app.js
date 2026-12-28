"use strict";
// The phone app: Home, Search, Guide, Remote and Settings tabs, show pages and Now playing, over one WebSocket to Baird. Everything the TV sends
// is shown with textContent, never as HTML. Browsing changes nothing on the TV; only play and the title actions do.
(function () {
  const $ = id => document.getElementById(id);

  /** An element with a class and text (always as text). */
  function el(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  // ---- Connection ---------------------------------------------------------------------------------------------------
  /** The socket beside this page, on whatever host the phone reached Baird by. */
  const wsUrl = (location.protocol === "https:" ? "wss://" : "ws://") + location.host + location.pathname.replace(/\/$/, "") + "/ws";
  let ws = null, retryDelay = 1000, retryTimer = 0, failures = 0, forgotten = false;

  function connect() {
    clearTimeout(retryTimer);
    if (forgotten) return;
    if (ws && (ws.readyState === WebSocket.OPEN || ws.readyState === WebSocket.CONNECTING)) return;
    const s = ws = new WebSocket(wsUrl);
    s.onopen = () => {
      if (ws !== s) return;
      retryDelay = 1000; failures = 0;
      // A play's reply went with the old socket: Now playing shows whatever plays at the first state rather than waiting it out.
      if (np && np.starting) np.starting.reconnected = true;
      setOnline(true);
      resumeRequests();
    };
    s.onmessage = e => { if (ws === s) receive(e.data); };
    s.onclose = e => {
      if (ws !== s) return;
      letGo(false); // Baird let go of this phone's keys when the socket dropped; re-sending a held OK could land twice
      if ($("sign-in-progress")) signInSheet($("sign-in-progress").dataset.provider, "disconnected");
      showInput(null);
      $("offline").textContent = "Reconnecting…";
      setOnline(false);
      retryTimer = setTimeout(connect, retryDelay);
      retryDelay = Math.min(retryDelay * 2, 5000);
      // A forgotten phone's socket is refused without saying why: the page itself says whether it is still connected.
      if (e.reason === "Forgotten" || ++failures >= 3) checkConnected();
    };
  }

  /** Stops retrying for good, with the reason, once Baird refuses this phone's page (it was forgotten). */
  function checkConnected() {
    fetch(location.href, { cache: "no-store" }).then(r => {
      if (r.status !== 403 || forgotten) return;
      forgotten = true;
      clearTimeout(retryTimer);
      letGo(false);
      const gone = el("p", null, "This phone isn't connected to Baird any more. Scan the code in Baird's Settings › Connect a phone.");
      gone.id = "gone";
      $("app").replaceChildren(gone);
    }, () => {}); // unreachable: keep retrying
  }

  /** Sends a message; false when there is no connection to send it on. */
  function send(msg) {
    if (!ws || ws.readyState !== WebSocket.OPEN) return false;
    ws.send(JSON.stringify(msg));
    return true;
  }

  function setOnline(online) {
    $("offline").hidden = online;
    document.body.classList.toggle("offline", !online);
    if (!online) searchStatus();
  }

  function receive(data) {
    let m;
    try { m = JSON.parse(data); } catch (_) { return; }
    if (!m) return;
    switch (m.t) {
      case "state": remoteState(m); break;
      case "results": onResults(m); break;
      case "show": onShow(m); break;
      case "done": onDone(m); break;
      case "nowplaying": onLists(m); break;
      case "toast": toast(m.message); break;
      case "home": onHome(m); break;
      case "guide": onGuide(m); break;
      case "schedule": onSchedule(m); break;
      case "recent": onRecent(m); break;
      case "hold": onHold(m); break;
      case "settings": onSettings(m); break;
      case "signIn": onSignIn(m); break;
      case "space": onSpace(m); break;
    }
  }

  // ---- Tabs ---------------------------------------------------------------------------------------------------------
  // Home · Search · Guide · Remote · Settings. A show page opens over whichever tab it was opened from; another tab closes it.
  const TABS = ["home", "search", "guide", "remote", "settings"];
  const TAB_NAMES = { home: "Home", search: "Search", guide: "Guide", remote: "Remote", settings: "Settings" };
  let tab = null;

  function openTab(name) {
    if (!TABS.includes(name)) name = "home";
    if (tab === "remote" && name !== "remote") { letGo(true); $("kb").blur(); } // nothing stays held on a tab you can't see
    if (name !== tab) closeAll(); // the page (and Home's spaces) belonged to the tab being left
    if (document.activeElement && document.activeElement.blur) document.activeElement.blur();
    $("toast").hidden = true; // about the other tab
    tab = name;
    for (const t of TABS) {
      $(t + "-view").hidden = t !== name;
      $("tab-" + t).classList.toggle("on", t === name);
      document.body.classList.toggle("tab-" + t, t === name);
    }
    try { localStorage.setItem("bairdTab", name); } catch (_) {}
    renderStrip();
    if (name === "home") loadHome();
    if (name === "guide") { guide.offset = 0; guide.jump = true; loadGuide(false); } // opens on now, at the channel that's playing
    if (name === "search" && !search.query) loadRecent();
    if (name === "settings") loadSettings(true);
    stopSettingsPoll();
    if (name === "settings") settingsPoll = setInterval(() => { if (!document.hidden) loadSettings(false); }, SETTINGS_POLL_MS);
  }
  document.querySelectorAll("#tabs button").forEach(b => b.addEventListener("click", () => {
    if (np) goBack(); // the tabs are under Now playing: only reachable once it's gone, but be sure
    if (b.dataset.tab === tab && (page || spaces.length)) { closeAll(); return; } // the tab you're on: back to its top
    openTab(b.dataset.tab);
  }));

  // ---- Requests (search, show, play, action, nowplaying) ------------------------------------------------------------
  // Each carries an id; Baird's answers carry it back. Only the latest search and the open page's latest show are shown.
  let nextId = 1;
  /** What each request was, for its "done": { kind: "search"|"show"|"play"|"action"|"nowplaying", msg, label, pageRef, playing }. */
  const requests = new Map();
  const MAX_REQUESTS = 200;

  /** Sends a request; its id, or 0 when there is no connection (told on the phone unless quiet). */
  function request(msg, info, quiet) {
    msg.id = nextId++;
    if (!send(msg)) {
      if (!quiet) toast("Not connected to Baird — try again in a moment.");
      return 0;
    }
    info.msg = msg;
    requests.set(msg.id, info);
    if (requests.size > MAX_REQUESTS) requests.delete(requests.keys().next().value); // searches a newer one stopped never answer
    return msg.id;
  }

  /** After a reconnect: ask again for what hadn't finished arriving (the old socket's answers are gone). */
  function resumeRequests() {
    if (search.query && !search.done) runSearch(true);
    if (page && !page.done) loadPage(page.show ? page.show.ref : page.tapped);
    if (np && !np.starting && !np.lists) requestLists();
    // Request… from a hold was reading the series' page: read it again (the sheet is still waiting).
    if (holdShowId && requests.has(holdShowId)) {
      const h = requests.get(holdShowId);
      requests.delete(holdShowId);
      holdShowId = request({ t: "show", ref: h.item.ref }, { kind: "holdshow", a: h.a, item: h.item }); // its "…" sheet is still up
    }
    // A space stays where it was and asks again (its rows come from Baird's cache): never back to Home. The pages under it that
    // hadn't finished ask again when she's back on them (their requests went with the old socket).
    for (const e of spaces) {
      if (e === topSpace()) continue;
      if (!e.done) e.id = 0;
      if (e.search && e.search.q && !e.search.done) e.search.id = 0;
    }
    // A hero press the old socket took with it: its button works again.
    heroPlaying = "";
    for (const e of spaces) for (const h of e.hero || []) h.listBusy = false;
    if (tab === "home" && topSpace()) loadSpace(topSpace());
    if (tab === "home") loadHome();
    if (tab === "guide") loadGuide(true);
    if (tab === "search" && !search.query) loadRecent();
    if (tab === "settings") loadSettings(true);
  }

  function onDone(m) {
    const info = requests.get(m.id);
    requests.delete(m.id);
    if (!info) return;
    if (info.kind === "search") {
      if (m.id !== search.id) return;
      search.done = true;
      search.error = m.message || "";
      searchStatus();
      return;
    }
    if (info.kind === "show") {
      if (!page || m.id !== page.id) return;
      page.done = true;
      if (!page.show) page.error = m.message || "";
      else toast(m.message);
      if (askQueuedSeason()) return;
      renderPage();
      return;
    }
    if (info.kind === "nowplaying") { onListsFailed(m); return; }
    if (info.kind === "home") { home.error = m.message || ""; renderHome(); return; }
    if (info.kind === "guide") { guide.error = m.message || ""; renderGuide(); return; }
    if (info.kind === "settings" && !m.confirm) { settingsError = m.message || ""; renderSettings(); return; }
    if (info.kind === "hold") { if (m.message) toast(m.message); return; }
    if (info.kind === "holdshow") { if (m.id === holdShowId) { holdShowId = 0; holdShowDone(info, null); } return; }
    if (info.kind === "spsearch") { onSpaceSearchDone(m); return; }
    if (info.kind === "space") { onSpaceDone(m); return; }
    if (info.kind === "heroplay") { onHeroPlayDone(m, info); return; }
    if (info.kind === "herolist") { onHeroListDone(m, info); return; }
    if (info.kind === "schedule") { if (m.message) toast(m.message); return; }
    // A programme found from a channel: its page opens.
    if (m.ok && m.open) { openPage({ ref: m.open.ref, title: m.open.title }); return; }
    // A play from the phone: Now playing waits for what started (no toast: the page says it); a failure goes back and says why.
    if ((info.kind === "play" || info.playing) && np && np.starting && np.starting.id === m.id) {
      if (m.ok) {
        if (m.started) np.starting.ref = m.started; else np.starting = null;
        renderNowPlaying();
        return;
      }
      const opened = np.openedBy === m.id;
      np.starting = null;
      if (opened) goBack(); else { renderNowPlaying(); renderLists(); }
    }
    if (m.confirm) { confirmAction(m.confirm, info); return; }
    if (m.message) toast(m.message);
    // An action changes what the page offers (watchlist, requested, deleted): read the page again. Playing changes nothing here.
    if (m.ok && info.kind === "action" && !info.playing && page && page.show && info.pageRef === page.show.ref) loadPage(page.show.ref);
    // Forgotten, deleted, watchlisted: Home reads the TV's rows again.
    if (m.ok && info.kind === "action" && !info.playing && tab === "home") setTimeout(loadHome, 400);
  }

  // ---- Toast and sheets ---------------------------------------------------------------------------------------------
  let toastTimer = 0;
  function toast(text) {
    if (!text) return;
    const t = $("toast");
    t.textContent = text;
    t.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { t.hidden = true; }, 3500);
  }

  /** Opens the bottom sheet with these contents; a tap outside it closes it. */
  function openSheet(...children) {
    if (stopChannel4) stopChannel4();
    dropHoldShow(); // another sheet replaces a Request… still reading its series' page: that request is off
    dressSheet();
    $("sheet-panel").replaceChildren(...children);
    $("sheet").hidden = false;
  }
  function closeSheet() { if (stopChannel4) stopChannel4(); dropHoldShow(); $("sheet").hidden = true; $("sheet-panel").replaceChildren(); undress($("sheet-panel")); }

  /** Inside a space (its pages, or a title page opened there) the sheet wears the service's look too. */
  function dressSheet() {
    const panel = $("sheet-panel");
    const key = page ? showPane.dataset.skin : tab === "home" && !np && topSpace() ? topSpace().key : "";
    if (key && skins[key]) { applySkin(skins[key], panel); panel.classList.add("sp-sheet"); }
    else undress(panel);
  }
  $("sheet").addEventListener("click", e => { if (e.target === $("sheet")) closeSheet(); });

  function button(text, cls, onClick) {
    const b = el("button", "btn" + (cls ? " " + cls : ""), text);
    b.type = "button";
    b.addEventListener("click", onClick);
    return b;
  }

  /** Baird asked first (a delete or discard): ask on the phone, then send the same action again, confirmed. */
  function confirmAction(question, info) {
    const label = (info.label || "OK").replace(/…$/, "");
    openSheet(
      el("p", null, question),
      button(label, "danger", () => {
        closeSheet();
        request(Object.assign({}, info.msg, { confirmed: true }), { kind: info.kind, label: info.label, pageRef: info.pageRef, playing: info.playing });
      }),
      button("Cancel", null, closeSheet));
  }

  // ---- Holding something --------------------------------------------------------------------------------------------
  // Holding a result, tile or channel offers what holding OK on it offers on the TV (Play from…, Open the series, Forget this…).
  const HOLD_MS = 500, HOLD_SLOP_PX = 10;
  let holdId = 0, holdItem = null;

  /** Android ticks as a hold counts (iPhone Safari can't tick a web page mid-press: the pop is what says it there). */
  function holdTick() {
    if (navigator.vibrate) try { navigator.vibrate(10); } catch (_) {}
  }

  /** How long the pop shows before the menu comes up over it. */
  const POP_MS = 160;

  /**
   * Press and hold: the thing sinks a little while the finger stays down, then pops the instant the hold counts (iOS's own long
   * press feel), and its menu comes up.
   */
  function holdable(node, item) {
    let timer = 0, x = 0, y = 0;
    const cancel = () => { clearTimeout(timer); timer = 0; node.classList.remove("holding"); };
    node.addEventListener("pointerdown", e => {
      if (e.pointerType === "mouse" && e.button !== 0) return;
      x = e.clientX; y = e.clientY;
      cancel();
      node.classList.add("holding");
      timer = setTimeout(() => {
        timer = 0;
        node._heldAt = Date.now();
        node.classList.remove("holding");
        node.classList.remove("held-pop");
        void node.offsetWidth; // restart the pop if it's still on from last time
        node.classList.add("held-pop");
        setTimeout(() => node.classList.remove("held-pop"), 400);
        holdTick();
        setTimeout(() => openHold(item), POP_MS);
      }, HOLD_MS);
    });
    node.addEventListener("pointermove", e => { if (timer && Math.hypot(e.clientX - x, e.clientY - y) > HOLD_SLOP_PX) cancel(); });
    node.addEventListener("pointerup", cancel);
    node.addEventListener("pointercancel", cancel); // a scroll took the touch
    node.addEventListener("pointerleave", cancel);
    node.addEventListener("contextmenu", e => e.preventDefault());
  }

  /** The click that ends a hold isn't a tap. */
  function wasHeld(node) {
    const held = node._heldAt && Date.now() - node._heldAt < 2000;
    node._heldAt = 0;
    return held;
  }

  function openHold(item) {
    if (document.activeElement && document.activeElement.blur) document.activeElement.blur();
    holdItem = item;
    holdId = request({ t: "hold", ref: item.ref }, { kind: "hold" });
    if (!holdId) return;
    openSheet(holdHead(item.title, item.sub), el("p", "loading", "…"));
  }

  function holdHead(title, sub) {
    const head = el("div", "hold-head");
    head.appendChild(el("h2", null, title || ""));
    if (sub) head.appendChild(el("span", null, sub));
    return head;
  }

  function onHold(m) {
    requests.delete(m.id);
    if (m.id !== holdId || $("sheet").hidden) return; // closed while it was on its way
    const item = holdItem;
    const acts = (m.actions || []).map(a => {
      const b = button(a.label, a.primary ? "primary" : a.confirm ? "danger" : null, () => holdAction(a, item));
      b.disabled = a.enabled === false; // "Looking…" while where it plays is found (the real options replace it)
      return b;
    });
    if (!acts.length) acts.push(el("p", null, "Nothing to do with this one."));
    openSheet(holdHead(m.title, m.sub), ...acts, button("Cancel", null, closeSheet));
  }

  function holdAction(a, item) {
    closeSheet();
    // Pages open on the phone, never on the TV (More info inside a space is its title page).
    if (a.id === "open" || a.id === "series" || a.id === "info") { openPage(item); return; }
    if (a.id === "schedule") { openSchedule(item.ref); return; }
    if (a.id === "request" && item.kind === "series") { requestFromHold(a, item); return; }
    const playing = ["play", "resume", "playstart", "watch"].includes(a.id) || a.id.startsWith("from:");
    const id = request({ t: "action", ref: item.ref, action: a.id }, { kind: "action", label: a.label, playing: playing });
    if (playing) startPlay(id, item.title);
  }

  /**
   * Request… on a series from its hold: which seasons, as its page asks (the page is read first, quietly). One missing season,
   * none known, or the page couldn't be read: the request goes as the hold offered it (every missing season).
   */
  let holdShowId = 0;
  function requestFromHold(a, item) {
    openSheet(holdHead(item.title, item.sub), el("p", "loading", "…"));
    holdShowId = request({ t: "show", ref: item.ref }, { kind: "holdshow", a: a, item: item });
    if (!holdShowId) closeSheet();
  }
  /** Its sheet went (closed, or another took its place): the page's answer is ignored and nothing is requested, not even after a reconnect. */
  function dropHoldShow() {
    if (!holdShowId) return;
    requests.delete(holdShowId);
    holdShowId = 0;
  }
  function holdShowDone(info, s) {
    if (s && s.missingSeasons && s.missingSeasons.length > 1) { chooseSeasons(info.a, s); return; }
    closeSheet();
    request({ t: "action", ref: info.item.ref, action: "request" }, { kind: "action", label: info.a.label });
  }

  // ---- A channel's schedule ------------------------------------------------------------------------------------------
  let scheduleId = 0, scheduleChannel = null;
  function openSchedule(channelRef) {
    scheduleChannel = channelRef;
    scheduleId = request({ t: "schedule", ref: channelRef }, { kind: "schedule" });
    if (scheduleId) openSheet(el("p", "loading", "Loading the schedule…"));
  }
  function onSchedule(m) {
    requests.delete(m.id);
    if (m.id !== scheduleId || $("sheet").hidden) return;
    const rows = (m.items || []).map(p => {
      const row = el("div", "listing tap" + (p.progress != null ? " now" : ""));
      row.append(el("b", null, p.time), el("span", null, p.title));
      // On now: watch it; later: what holding it offers (its page).
      row.addEventListener("click", () => {
        if (p.progress != null) { closeSheet(); playOnTv(scheduleChannel, m.title); }
        else openHold({ ref: p.ref, title: p.title, sub: p.time });
      });
      return row;
    });
    if (!rows.length) rows.push(el("p", null, "The guide has nothing more for this channel."));
    openSheet(el("h2", null, m.title), ...rows, button("Close", null, closeSheet));
  }

  // ---- Artwork ------------------------------------------------------------------------------------------------------
  /**
   * Where a ref's picture is (beside this page): art/<ref>, or for a 16:9 frame art/wide/<ref> (the title's backdrop, as the TV's
   * wide tiles show; else its poster) so a landscape tile isn't a cropped poster.
   */
  function artSrc(ref, wide) {
    return "art/" + (wide ? "wide/" : "") + encodeURIComponent(ref);
  }

  /** A picture by ref, over a placeholder that shows when there is none or it fails to load; a "wide" or "hero" shape asks for wide art. */
  function art(shape, ref, has, placeholder) {
    const box = el("div", "art " + shape, placeholder || "");
    if (has !== false && ref) {
      const img = document.createElement("img");
      img.loading = "lazy";
      img.alt = "";
      img.addEventListener("error", () => img.remove());
      img.src = artSrc(ref, shape === "wide" || shape === "hero");
      box.appendChild(img);
    }
    return box;
  }

  function progressBar(progress) {
    if (typeof progress !== "number" || progress <= 0) return null;
    const bar = el("div", "bar"), fill = el("i");
    fill.style.width = Math.min(progress, 1) * 100 + "%";
    bar.appendChild(fill);
    return bar;
  }

  /** "BBC One" → "BO": a channel without a logo. */
  function initials(name) {
    return (name || "").split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join("").toUpperCase();
  }

  // ---- Search -------------------------------------------------------------------------------------------------------
  const DEBOUNCE_MS = 350;
  const field = $("search-field"), resultsPane = $("results-pane"), showPane = $("show-pane");
  /** The search on screen: its id (the latest sent), query, last results, whether they're final, and a failure to show. */
  const search = { id: 0, query: "", results: null, done: true, error: "", timer: 0, tab: "main" };

  field.addEventListener("input", () => {
    $("search-clear").hidden = !field.value;
    clearTimeout(search.timer);
    search.timer = setTimeout(() => runSearch(false), DEBOUNCE_MS);
  });
  field.addEventListener("keydown", e => {
    if (e.key !== "Enter" || e.isComposing) return;
    e.preventDefault();
    clearTimeout(search.timer);
    runSearch(false);
    remember();
    field.blur(); // put the keyboard away to see the results
  });
  // ✕ empties the field (keyboard stays up, ready for the next search) and shows the recent searches again.
  $("search-clear").addEventListener("pointerdown", e => e.preventDefault()); // the field keeps focus
  $("search-clear").addEventListener("click", () => {
    field.value = "";
    $("search-clear").hidden = true;
    clearTimeout(search.timer);
    runSearch(false);
    field.focus();
  });

  /** The search acted on goes into the household's recent searches (the TV's list), as the TV keeps one when a result is chosen. */
  function remember() {
    const q = field.value.trim();
    if (q) send({ t: "remember", q: q.slice(0, 200) });
  }

  // ---- Recent searches ------------------------------------------------------------------------------------------------
  /** Shown while the field is empty: tap one to search for it again. */
  let recent = [], recentId = 0;
  function loadRecent() {
    recentId = request({ t: "recent" }, { kind: "recent" }, true);
  }
  function onRecent(m) {
    requests.delete(m.id);
    if (m.id !== recentId) return;
    recent = m.terms || [];
    renderRecent();
  }
  function renderRecent() {
    const box = $("recent");
    box.replaceChildren();
    if (search.query || !recent.length) return;
    box.appendChild(el("div", "group", "Recent searches"));
    for (const term of recent) {
      const b = el("button", "recent", term);
      b.type = "button";
      b.addEventListener("click", () => {
        field.value = term;
        $("search-clear").hidden = false;
        runSearch(false);
        remember();
      });
      box.appendChild(b);
    }
  }

  /** What a card's internal badge code reads as; codes not listed here stay hidden. */
  function badgeText(code) {
    if (code === "playing") return "On the TV";
    if (code === "get") return "Get it";
    const m = /^dl:(\d+(?:\.\d+)?)$/.exec(code || "");
    return m ? "Downloading " + Math.round(Number(m[1])) + "%" : "";
  }

  /** Sends the field's search (unless it's the one on screen); results from any earlier one are ignored from now on. */
  function runSearch(again) {
    const q = field.value.trim().slice(0, 200);
    if (!again && q === search.query && search.id) return;
    if (q !== search.query) search.tab = "main"; // a new search starts on TV and films
    search.query = q;
    search.error = "";
    if (!q) {
      search.id = 0; search.results = null; search.done = true;
      renderResults();
      loadRecent();
      return;
    }
    search.done = false;
    search.id = request({ t: "search", q: q }, { kind: "search", q: q }, true);
    searchStatus();
  }

  function onResults(m) {
    if (m.done) requests.delete(m.id);
    if (onSpaceResults(m)) return;
    if (m.id !== search.id) return; // an older search's: the field has moved on
    search.results = m;
    search.done = !!m.done;
    renderResults();
  }

  function searchStatus() {
    const s = $("search-status"), r = search.results;
    if (!search.query) s.textContent = "";
    else if (document.body.classList.contains("offline")) s.textContent = "Not connected to Baird — reconnecting…";
    else if (search.error) s.textContent = search.error;
    else if (r && r.id === search.id && r.pending && r.pending.length) s.textContent = "Still searching " + r.pending.join(", ") + "…";
    else if (!search.done) s.textContent = "Still searching …";
    else s.textContent = "";
  }

  /**
   * The results so far, grouped as the TV groups them: Live · On demand · On TV. YouTube is never among them: it has a tab of
   * its own (TV and films · YouTube), shown when it found something, and the one shown when nothing else did.
   */
  function renderResults() {
    const list = $("results");
    list.replaceChildren();
    searchStatus();
    renderRecent();
    const r = search.results;
    if (!r || !search.query) return;
    const main = [["Live", r.live || []], ["On demand", r.onDemand || []], ["On TV", r.onTv || []]];
    const youTube = r.youTube || [];
    const hasMain = main.some(([, items]) => items.length > 0);
    const tab = !youTube.length ? "main" : !hasMain ? "youtube" : search.tab;
    if (youTube.length) {
      const tabs = el("div", "res-tabs");
      const add = (key, label) => {
        const b = el("button", "res-tab" + (key === tab ? " on" : ""), label);
        b.type = "button";
        b.addEventListener("click", () => { search.tab = key; renderResults(); });
        tabs.appendChild(b);
      };
      if (hasMain) add("main", "TV and films");
      add("youtube", "YouTube");
      list.appendChild(tabs);
    }
    const groups = tab === "youtube" ? [["Found on YouTube", youTube]] : main;
    let any = false;
    for (const [name, items] of groups) {
      if (!items.length) continue;
      any = true;
      list.appendChild(el("div", "group", name));
      for (const item of items) list.appendChild(resultRow(item));
    }
    if (!any && r.done && r.id === search.id) list.appendChild(el("p", "empty", "Nothing found for “" + search.query + "”"));
  }

  /** A result: a tap does what search does with it, unless told otherwise (Now playing's More from plays). */
  function resultRow(item, onTap) {
    const row = el("button", "res");
    row.type = "button";
    const shape = item.kind === "channel" ? "square" : item.kind === "listing" || item.kind === "episode" ? "wide" : "poster";
    const pic = art(shape, item.ref, item.art, item.kind === "channel" ? initials(item.title) : "");
    const bar = progressBar(item.progress);
    if (bar) pic.appendChild(bar);
    row.appendChild(pic);
    const meta = el("div", "meta");
    meta.appendChild(el("b", null, item.title));
    if (item.sub) meta.appendChild(el("span", null, item.sub));
    row.appendChild(meta);
    const badge = badgeText(item.badge);
    if (badge) row.appendChild(el("span", "badge", badge));
    if (item.kind === "listing" && item.now) row.appendChild(el("span", "live", "LIVE"));
    const watchable = item.kind === "channel" || item.kind === "listing";
    if (watchable && !item.now) row.classList.add("later"); // on later: nothing to do yet (reminders come with the guide)
    row.addEventListener("click", () => {
      if (wasHeld(row)) return;
      if (!onTap && search.query && $("results").contains(row)) remember(); // chosen from the results: a search worth keeping
      (onTap || openItem)(item);
    });
    holdable(row, item);
    return row;
  }

  /** A result (or a row on Now playing) tapped: a channel or listing on now watches it, anything else opens its page. */
  function openItem(item) {
    if (item.kind === "channel" || item.kind === "listing") { if (item.now) playOnTv(item.ref, item.title); }
    else openPage(item);
  }

  /** Plays on the TV and shows Now playing ("Starting <title>…" until the TV is on it). */
  function playOnTv(ref, title) {
    startPlay(request({ t: "play", ref: ref }, { kind: "play" }), title);
  }

  // ---- Show page ----------------------------------------------------------------------------------------------------
  /**
   * The open page: the ref tapped and its title (until the page arrives), the request answering it (id), the latest page
   * Baird sent (show), whether that's final, a failure, the season on screen and whether it has scrolled to its focus.
   */
  let page = null;

  /** Opens a page over the tab it was tapped on (from Now playing too, which it closes; an open page is replaced, keeping its entry). */
  function openPage(item) {
    if (np) { closeNowPlaying(); dropEntry(); }
    if (document.activeElement && document.activeElement.blur) document.activeElement.blur();
    const had = !!page;
    const from = tab === "home" && topSpace() ? topSpace().key : null; // opened inside a space: dressed as it at once
    page = { tapped: item.ref, title: item.title, id: 0, show: null, done: false, error: "", season: null, focused: false, queuedSeason: null, from: from };
    $("back").textContent = "‹ " + (tab === "home" && topSpace() ? spaceName(topSpace()) : TAB_NAMES[tab]);
    showPane.hidden = false;
    showPane.scrollTop = 0;
    if (!had) {
      showPane.style.transition = showPane.style.transform = "";
      void showPane.offsetWidth; // from off to the right, then slide in
      showPane.classList.add("in");
      pushEntry();
    }
    loadPage(item.ref);
    renderPage();
  }

  /** Asks for the page (again, after an action: same page, same season and scroll). */
  function loadPage(ref) {
    page.done = false;
    page.id = request({ t: "show", ref: ref }, { kind: "show" }, true);
    if (!page.id && !page.show) page.error = "Not connected to Baird — reconnecting…";
  }

  /** A season chip that reads "–": asks Baird to list it; the page comes back whole (same ref, same chip and scroll). */
  function loadSeason(ref, number) {
    page.done = false;
    page.id = request({ t: "season", ref: ref, number: number }, { kind: "show" }, true);
    if (!page.id) { page.done = true; toast("Not connected to Baird — try again in a moment."); }
  }

  /** Back to the tab as it was (it was never hidden): the page slides away to the right. */
  function closePage() {
    page = null;
    closeSheet();
    showPane.style.transition = showPane.style.transform = "";
    showPane.classList.remove("in");
    clearTimeout(closePage.timer);
    closePage.timer = setTimeout(() => { if (!page) { showPane.hidden = true; $("show").replaceChildren(); undress(showPane); } }, 280);
  }

  // ---- History and back ---------------------------------------------------------------------------------------------
  // The show page and Now playing each get a history entry, so the browser's own back (iOS edge swipe, Android back) closes
  // them one at a time. Our own back (‹, swipe) closes at once (so a second back or swipe finds the next thing down and can't
  // leave the app), then drops its entry. history.back() is asynchronous: an entry for something opened while it is on its way
  // is pushed once it lands, or that back would pop it.
  // Home's spaces get one entry each too (a space, its sub-pages, then a title page over them).
  let entries = 0, backsPending = 0, unpushed = 0;
  function pushEntry() {
    if (backsPending) { unpushed++; return; }
    history.pushState({ bairdPage: true }, "");
    entries++;
  }
  function dropEntry() { dropEntries(1); }
  /** Drops n entries at once (one history.go, one popstate: several history.back() calls in a row can merge). */
  function dropEntries(n) {
    for (; n > 0 && unpushed; n--) unpushed--;
    n = Math.min(n, entries);
    if (n <= 0) return;
    entries -= n;
    backsPending++;
    history.go(-n);
  }
  // An entry left from before a reload has nothing behind it.
  if (history.state && history.state.bairdPage) history.replaceState(null, "");
  window.addEventListener("popstate", () => {
    if (backsPending) {
      if (--backsPending === 0) for (; unpushed; unpushed--) { history.pushState({ bairdPage: true }, ""); entries++; }
      return;
    }
    entries = Math.max(0, entries - 1);
    closeTop();
  });

  /** Closes what's on top: Now playing, else the show page, else the top of Home's spaces. */
  function closeTop() {
    if (np) closeNowPlaying();
    else if (page) closePage();
    else if (spaces.length) popSpace();
  }
  /** Back to the tab's top: the show page and every space closed at once. */
  function closeAll() {
    const n = (page ? 1 : 0) + spaces.length;
    if (page) closePage();
    if (spaces.length) closeSpaces(0);
    dropEntries(n);
  }
  /** The back buttons and the swipes. */
  function goBack() {
    if (!np && !page && !spaces.length) return;
    closeTop();
    dropEntry();
  }
  $("back").addEventListener("click", goBack);

  // Swipe right on a page = back. Not from the screen's left edge (the browser's own back swipe, which arrives as popstate:
  // both would go back twice and leave the app), not in a row that scrolls sideways (season chips, tiles), not on the scrub bar
  // or a remote key, not with a sheet open. The page follows the finger a little and springs back when the swipe is cancelled.
  const SwipeBack = { minDx: 80, maxMs: 600, edge: 24, follow: 0.35, maxFollow: 70 };

  function swipesBack(pane, isOpen) {
    let swipe = null;

    function scrollsSideways(node) {
      for (; node && node !== pane; node = node.parentElement) {
        const ox = getComputedStyle(node).overflowX;
        if ((ox === "auto" || ox === "scroll") && node.scrollWidth > node.clientWidth) return true;
      }
      return false;
    }

    function springBack() {
      if (!pane.style.transform) return;
      pane.style.transition = "transform .18s ease-out";
      pane.style.transform = "";
    }

    pane.addEventListener("touchstart", e => {
      swipe = null;
      if (!isOpen() || e.touches.length !== 1 || !$("sheet").hidden) return;
      const t = e.touches[0];
      if (t.clientX < SwipeBack.edge || e.target.closest(".seasons, .scrub, [data-key]") || scrollsSideways(e.target)) return;
      swipe = { x: t.clientX, y: t.clientY, at: performance.now(), following: false };
    }, { passive: true });

    pane.addEventListener("touchmove", e => {
      if (!swipe) return;
      if (e.touches.length !== 1) { swipe = null; springBack(); return; }
      const dx = e.touches[0].clientX - swipe.x, dy = e.touches[0].clientY - swipe.y;
      if (!swipe.following) {
        if (Math.abs(dy) > 10 && Math.abs(dy) >= 0.5 * Math.abs(dx)) { swipe = null; return; } // a scroll: not ours
        if (dx > 10 && Math.abs(dy) < 0.5 * dx) swipe.following = true;
        else return;
      }
      pane.style.transition = "none";
      pane.style.transform = "translateX(" + Math.min(Math.max(0, dx) * SwipeBack.follow, SwipeBack.maxFollow) + "px)";
    }, { passive: true });

    pane.addEventListener("touchend", e => {
      const s = swipe;
      swipe = null;
      if (!s) return;
      const t = e.changedTouches[0];
      const dx = t.clientX - s.x, dy = t.clientY - s.y;
      if (dx >= SwipeBack.minDx && Math.abs(dy) < 0.5 * dx && performance.now() - s.at <= SwipeBack.maxMs) {
        if (e.cancelable) e.preventDefault(); // no click on whatever the finger started on
        goBack();
      } else springBack();
    });

    pane.addEventListener("touchcancel", () => { swipe = null; springBack(); });
  }
  swipesBack(showPane, () => !!page && !np);

  function onShow(m) {
    if (holdShowId && m.id === holdShowId) { // a series' page read for Request… from its hold
      const info = requests.get(m.id);
      if (m.done) { requests.delete(m.id); holdShowId = 0; if (info) holdShowDone(info, m); }
      return;
    }
    if (m.done) requests.delete(m.id);
    if (!page || m.id !== page.id) return;
    page.show = m;
    page.done = !!m.done;
    page.error = "";
    if (page.done && askQueuedSeason()) return;
    renderPage();
  }

  /** A pending season chip tapped while the page was still arriving: asked for now the page is done. */
  function askQueuedSeason() {
    const number = page.queuedSeason;
    page.queuedSeason = null;
    const s = page.show;
    if (number == null || !s || page.season !== number || !(s.seasons || []).some(x => x.number === number && x.pending)) return false;
    loadSeason(s.ref, number);
    renderPage();
    return true;
  }

  /** Hero, actions (primary first), synopsis, season chooser and the season's episodes. */
  function renderPage() {
    const root = $("show");
    root.replaceChildren();
    const s = page.show;
    dressPage(s ? s.provider : page.from);
    const hero = el("div", "hero");
    if (s && s.art) hero.appendChild(art("hero", s.ref, true).querySelector("img"));
    hero.appendChild(el("h1", null, s ? s.title : page.title));
    const sub = s ? [s.year, s.service].filter(x => x != null && x !== "").join(" · ") : "";
    if (sub) hero.appendChild(el("div", "sub", sub));
    root.appendChild(hero);

    const body = el("div", "page-body");
    root.appendChild(body);
    if (!s) {
      body.appendChild(el("p", "loading", page.error || "Loading…"));
      return;
    }
    const actions = (s.actions || []).slice().sort((a, b) => (b.primary ? 1 : 0) - (a.primary ? 1 : 0));
    for (const a of actions) body.appendChild(actionButton(a, s.ref, s, true));
    if (s.synopsis) {
      const syn = el("p", "synopsis", s.synopsis);
      syn.addEventListener("click", () => syn.classList.toggle("open"));
      body.appendChild(syn);
    }
    if (!page.done) body.appendChild(el("p", "loading", "Loading…"));
    if (s.seasons && s.seasons.length) renderSeasons(body, s);
    scrollToFocus();
  }

  /** A title's (or an episode's) button; information (nothing to press) shows greyed. */
  function actionButton(a, ref, s, onPage) {
    if (a.id === "info" || !a.enabled) {
      const b = el("div", "info", a.label);
      return b;
    }
    const playing = a.id === "play" || a.id === "resume" || a.id === "playstart" || a.id === "watch";
    const label = onPage && a.primary && (a.id === "play" || a.id === "resume") ? "▶ " + a.label + " on TV" : a.label;
    return button(label, a.primary ? "primary" : null, () => {
      closeSheet();
      if (onPage && a.id === "request" && s.missingSeasons && s.missingSeasons.length > 1) { chooseSeasons(a, s); return; }
      const id = request({ t: "action", ref: ref, action: a.id }, { kind: "action", label: a.label, pageRef: s.ref, playing: playing });
      if (playing) startPlay(id, s.title);
    });
  }

  /** Request… on a series with more than one missing season: which ones (all ticked to start with). */
  function chooseSeasons(a, s) {
    const boxes = s.missingSeasons.map(n => {
      const season = (s.seasons || []).find(x => x.number === n);
      const row = el("label", "choice"), box = document.createElement("input");
      box.type = "checkbox";
      box.checked = true;
      box.value = String(n);
      row.append(box, el("span", null, season ? season.label : "Season " + n));
      return row;
    });
    const go = button(a.label.replace(/…$/, ""), "primary", () => {
      const seasons = boxes.map(r => r.querySelector("input")).filter(b => b.checked).map(b => Number(b.value));
      closeSheet();
      request({ t: "action", ref: s.ref, action: "request", seasons: seasons }, { kind: "action", label: a.label, pageRef: s.ref });
    });
    boxes.forEach(r => r.querySelector("input").addEventListener("change", () => {
      go.disabled = !boxes.some(x => x.querySelector("input").checked);
    }));
    openSheet(el("h2", null, a.label.replace(/…$/, "")), ...boxes, go, button("Cancel", null, closeSheet));
  }

  function renderSeasons(body, s) {
    const seasons = s.seasons;
    if (!seasons.some(x => x.number === page.season)) {
      const focused = s.focus && seasons.find(x => x.episodes.some(e => e.ref === s.focus));
      const watchable = seasons.find(x => x.episodes.some(e => e.state === "available"));
      page.season = (focused || watchable || seasons[0]).number;
    }
    const season = seasons.find(x => x.number === page.season);
    if (seasons.length > 1) {
      const chips = el("div", "seasons");
      for (const x of seasons) {
        const chip = el("button", (x.number === page.season ? "on" : "") + (x.missing ? " missing" : ""), x.label);
        chip.type = "button";
        chip.addEventListener("click", () => {
          page.season = x.number;
          // While the page is still arriving the ask waits for it (a season ask would stop the page's stream).
          if (x.pending) { if (page.done) loadSeason(s.ref, x.number); else page.queuedSeason = x.number; }
          renderPage();
        });
        chips.appendChild(chip);
      }
      body.appendChild(chips);
      requestAnimationFrame(() => { const on = chips.querySelector(".on"); if (on) chips.scrollLeft = on.offsetLeft - 16; });
    }
    const state = season.pending && !page.done ? "Loading…" : season.state;
    body.appendChild(el("div", "season-state", seasons.length > 1 ? state : season.label + " · " + state));
    // A missing season can be requested from here too, when the page offers Request.
    const req = (s.actions || []).find(a => a.id === "request" && a.enabled);
    if (season.missing && req) {
      body.appendChild(button("Request " + season.label, null, () =>
        request({ t: "action", ref: s.ref, action: "request", seasons: [season.number] }, { kind: "action", label: req.label, pageRef: s.ref })));
    }
    for (const e of season.episodes) body.appendChild(episodeRow(e, s));
  }

  const STATE_WORDS = { missing: "Not available", requested: "Requested", checking: "Checking…" };

  /** An episode: tap plays it on the TV (when it can play); "⋯" offers its own actions. */
  function episodeRow(e, s) {
    const row = el("div", "ep");
    row.dataset.ref = e.ref;
    if (e.ref === s.focus) row.classList.add("focus");
    const canPlay = (e.actions || []).some(a => a.id === "play" || a.id === "resume");
    if (e.state !== "available") row.classList.add("unavailable");
    // Numbered only when the label is ("5. Title"): a YouTube video's label is just its title.
    const label = String(e.label || ""), prefix = e.number + ". ";
    const numbered = e.number != null && label.startsWith(prefix);
    const heading = numbered ? e.number + " · " + label.slice(prefix.length) : label;
    const pic = art("wide", e.ref, true, numbered ? String(e.number) : "");
    const bar = progressBar(e.watched ? 1 : e.progress);
    if (bar) pic.appendChild(bar);
    if (e.watched) pic.appendChild(el("span", "watched", "✓"));
    row.appendChild(pic);
    const meta = el("div", "meta");
    meta.appendChild(el("b", null, heading));
    const sub = [e.sub, e.watched ? "Watched" : null, STATE_WORDS[e.state]].filter(Boolean).join(" · ");
    if (sub) meta.appendChild(el("span", null, sub));
    row.appendChild(meta);
    if (canPlay) row.addEventListener("click", () => playOnTv(e.ref, s.title));
    if (e.actions && e.actions.length) {
      const more = el("button", "more", "⋯");
      more.type = "button";
      more.setAttribute("aria-label", "More for " + (numbered ? "episode " + e.number : label));
      more.addEventListener("click", ev => {
        ev.stopPropagation();
        openSheet(el("h2", null, heading), ...e.actions.map(a => actionButton(a, e.ref, s, false)),
          button("Cancel", null, closeSheet));
      });
      row.appendChild(more);
    }
    return row;
  }

  /** The episode the page was opened at (an episode result), once. */
  function scrollToFocus() {
    if (page.focused || !page.show || !page.show.focus) return;
    const row = Array.from($("show").querySelectorAll(".ep")).find(r => r.dataset.ref === page.show.focus);
    if (!row) return;
    page.focused = true;
    requestAnimationFrame(() => row.scrollIntoView({ block: "center" }));
  }

  // ==== Home ========================================================================================================
  // The TV's Home rows (Continue watching, On now, the watchlist, Downloads, Discover…), as the TV holds them; tap opens or watches.
  const home = { id: 0, rows: null, apps: null, error: "" };
  function loadHome() {
    home.id = request({ t: "home" }, { kind: "home" }, true);
    if (!home.id && !home.rows) home.error = "Not connected to Baird — reconnecting…";
    renderHome();
  }
  function onHome(m) {
    requests.delete(m.id);
    if (m.id !== home.id) return;
    home.rows = m.rows || [];
    home.apps = m.apps || [];
    home.error = "";
    renderHome();
  }
  function renderHome() {
    const root = $("home");
    $("home-status").textContent = home.rows ? "" : home.error || "Loading…";
    if (!home.rows) { root.replaceChildren(); return; }
    // Rows keep their sideways scroll across a refresh.
    const kept = {};
    root.querySelectorAll(".tiles").forEach(t => { kept[t.dataset.row] = t.scrollLeft; });
    const appsLeft = root.querySelector(".apps") ? root.querySelector(".apps").scrollLeft : 0;
    root.replaceChildren();
    if (home.apps && home.apps.length) {
      // The services, first: each opens its space (on the phone only).
      section(root, "Apps");
      const strip = el("div", "apps");
      for (const a of home.apps) {
        const b = el("button", "app");
        b.type = "button";
        b.dataset.key = a.key;
        const logo = document.createElement("img");
        logo.alt = "";
        logo.src = a.logo;
        b.append(logo, el("span", null, a.name));
        b.addEventListener("click", () => openSpace(a.key));
        strip.appendChild(b);
      }
      root.appendChild(strip);
      strip.scrollLeft = appsLeft;
    }
    for (const row of home.rows) {
      section(root, row.title);
      const posters = row.items.filter(i => i.kind === "film" || i.kind === "series").length > row.items.length / 2;
      tiles(root, row.items, openItem, posters ? "poster" : null);
      const strip = root.lastChild;
      strip.dataset.row = row.title;
      if (kept[row.title]) strip.scrollLeft = kept[row.title];
    }
    if (!home.rows.length) root.appendChild(el("p", "empty", "Home is still loading on the TV."));
  }

  // ==== Services' spaces ============================================================================================
  // Netflix, Disney+ and the rest as each one's own phone app looks, from the TV's rows (browsing touches nothing on the TV; only
  // Play does). A stack inside the Home tab: the service's page, its sub-pages (a menu word, a brand, a category), then a title
  // page over them; Back retraces it one at a time.
  const spacePane = $("space-pane"), spaceRoot = $("space");
  /** The stack, bottom first: { key, scope, title, pills, id, skin, rows, hero, done, error, scrollTop, heroIndex }. */
  const spaces = [];
  /** The last skin Baird sent for each service (a sub-page dresses at once), and the services whose typefaces are in. */
  const skins = {}, fontsIn = new Set();
  /**
   * Where a space's menu words sit, as in its own app: a bar of their own above Baird's tabs (Disney+), a row of words under its
   * header (Prime Video), else pills under its header (Netflix, ITVX, Channel 4; iPlayer's category pills are its menu).
   */
  const SPACE_MENU = { disney: "bar", prime: "text" };
  /** The shape of a space's title tiles (posters, else 16:9). */
  const SPACE_SHAPE = { netflix: "poster" };
  /** Spaces whose tiles have the title written under them (their apps do); Channel 4 writes it across the picture. */
  const SPACE_CAPTION = { iplayer: "under", itvx: "under", channel4: "over" };
  const FLOURISH_MS = 700, FLOURISH_FADE_MS = 150, FLOURISH_SKIP_MS = 60000, BANNER_MS = 6000;
  let bannerTimer = 0, spaceHideTimer = 0;

  function topSpace() { return spaces.length ? spaces[spaces.length - 1] : null; }
  function appOf(key) { return ((home.apps || []).find(a => a.key === key)) || null; }
  function spaceName(e) { return e.skin ? e.skin.name : (appOf(e.key) || {}).name || "Back"; }
  function spaceScroller() { return spaceRoot.querySelector(".sp-scroll"); }

  /** "#AARRGGBB" (Baird's form when not opaque) as CSS's "#RRGGBBAA". */
  function cssColor(hex) {
    const h = String(hex || "");
    return /^#[0-9a-fA-F]{8}$/.test(h) ? "#" + h.slice(3) + h.slice(1, 3) : h;
  }

  /** Dresses a space (or, given one, another root) in the service's look: its colours, tile style and typefaces. */
  function applySkin(skin, root) {
    root = root || spaceRoot;
    const s = root.style;
    s.setProperty("--sp-ground", cssColor(skin.ground));
    s.setProperty("--sp-ground-end", cssColor(skin.groundEnd));
    s.setProperty("--sp-accent", cssColor(skin.accent));
    s.setProperty("--sp-ring", cssColor(skin.tiles && skin.tiles.ring));
    s.setProperty("--sp-progress", cssColor(skin.tiles && skin.tiles.progress));
    s.setProperty("--sp-radius", ((skin.tiles && Number(skin.tiles.radius)) || 0) + "px");
    s.setProperty("--sp-font", '"sp-' + skin.key + '"');
    if (root.dataset.skin && root.dataset.skin !== skin.key) root.classList.remove("sp-" + root.dataset.skin);
    root.dataset.skin = skin.key;
    root.classList.add("sp-" + skin.key);
    root.classList.toggle("sp-radial", !!skin.radial);
    if (fontsIn.has(skin.key) || !skin.fonts || !skin.fonts.length) return;
    fontsIn.add(skin.key);
    // One family per service ("sp-netflix"), so two services' typefaces never mix.
    const css = skin.fonts.map(f => '@font-face { font-family: "sp-' + skin.key + '"; src: url("' + String(f.url).replace(/["\\\n]/g, "") +
      '"); font-weight: ' + (Number(f.weight) || 400) + "; font-display: swap; }").join("\n");
    const style = document.createElement("style");
    style.textContent = css;
    document.head.appendChild(style);
  }

  /** Takes a service's look off a root that wore one (a title page or the sheet, back to Baird's own). */
  function undress(root) {
    if (root.dataset.skin) root.classList.remove("sp-" + root.dataset.skin);
    root.dataset.skin = "";
    root.classList.remove("sp-radial", "sp-page", "sp-sheet");
  }

  /** A title page opened inside a space wears its look (fonts, colours, its Play), else Baird's own. */
  function dressPage(key) {
    if (key && skins[key]) { applySkin(skins[key], showPane); showPane.classList.add("sp-page"); }
    else undress(showPane);
  }

  /**
   * The opening: the service's logo grows in on its ground colour, then the space fades up (no sound). Not again when the same
   * service was opened on this phone within the last minute. skin may be partial ({ key, logo, ground }) before Baird's arrives.
   */
  function spaceFlourish(skin) {
    const mark = "sp-open-" + skin.key;
    let last = 0;
    try { last = Number(sessionStorage.getItem(mark)) || 0; sessionStorage.setItem(mark, String(Date.now())); } catch (_) {}
    if (Date.now() - last < FLOURISH_SKIP_MS) return;
    spacePane.querySelectorAll(".sp-flourish").forEach(f => f.remove());
    const f = el("div", "sp-flourish");
    f.style.background = cssColor(skin.ground) || "#000";
    if (skin.logo) {
      const logo = document.createElement("img");
      logo.alt = "";
      logo.src = skin.logo;
      f.appendChild(logo);
    }
    spacePane.appendChild(f);
    spacePane.classList.add("sp-opening");
    setTimeout(() => {
      spacePane.classList.remove("sp-opening");
      f.classList.add("out");
      setTimeout(() => f.remove(), FLOURISH_FADE_MS + 50);
    }, FLOURISH_MS);
  }

  /**
   * Opens a service's space, or one of its pages (scope: a menu word's, or a brand tile's or category pill's ref), as a new entry
   * on Home's stack. opts: title (the page's name), pills (a category page: the pill row it came from and the chosen one), replace
   * (swap the top page instead: another pill on a category page), search (the service's search page: nothing to load).
   */
  function openSpace(key, scope, opts) {
    opts = opts || {};
    if (np) { closeNowPlaying(); dropEntry(); }
    if (page) { closePage(); dropEntry(); }
    if (document.activeElement && document.activeElement.blur) document.activeElement.blur();
    const top = topSpace();
    if (top && spaceScroller() && spaceRoot._entry === top) { top.scrollTop = spaceScroller().scrollTop; top.rowScroll = rowScrolls(); }
    const entry = { key: key, scope: scope || null, title: opts.title || null, pills: opts.pills || null, id: 0, skin: skins[key] || null,
      rows: null, hero: null, done: false, error: "", scrollTop: 0, heroIndex: 0,
      search: opts.search ? { text: "", q: "", id: 0, results: null, done: true, error: "", timer: 0, focus: true } : null };
    if (opts.replace && top && spaces.length > 1) spaces[spaces.length - 1] = entry;
    else { spaces.push(entry); pushEntry(); }
    if (spaces.length === 1) {
      clearTimeout(spaceHideTimer);
      spacePane.hidden = false;
      spacePane.style.transition = spacePane.style.transform = "";
      void spacePane.offsetWidth; // from off to the right, then slide in
      spacePane.classList.add("in");
      const app = appOf(key) || {};
      spaceFlourish(entry.skin || { key: key, logo: app.logo, ground: "#000" });
    }
    loadSpace(entry);
    renderSpace();
  }

  /**
   * Asks for a space's page. Asked again (a reconnect, or back on a page that hadn't finished), a page that has rows keeps them, and
   * so her place on it, until the new ones are as many or all in (see onSpace).
   */
  function loadSpace(entry) {
    if (entry.search) { entry.rows = []; entry.done = true; if (entry.search.q && !entry.search.done) runSpaceSearch(entry, true); return; }
    entry.refreshing = !!(entry.rows && entry.rows.length);
    entry.done = false;
    const msg = { t: "space", key: entry.key };
    if (entry.scope) msg.scope = entry.scope;
    entry.id = request(msg, { kind: "space" }, true);
    if (!entry.id && !entry.rows) entry.error = "Not connected to Baird — reconnecting…";
  }

  /**
   * Each message carries every row so far (replace, don't add), the skin first and the hero once a row has titles. A page asked
   * again keeps the rows it had until the new ones are as many, or the last message: a short page would lose her place.
   */
  function onSpace(m) {
    if (m.done) requests.delete(m.id);
    const entry = spaces.find(e => e.id === m.id);
    if (!entry) return;
    if (m.skin) entry.skin = skins[m.skin.key] = m.skin;
    const rows = m.rows || [];
    if (entry.refreshing && !m.done && rows.length < entry.rows.length) { if (m.skin) redrawSpace(entry); return; }
    entry.refreshing = false;
    entry.rows = rows;
    if (m.hero) entry.hero = m.hero;
    entry.done = !!m.done;
    entry.error = "";
    redrawSpace(entry);
  }
  function redrawSpace(entry) { if (entry === topSpace()) renderSpace(); }

  /** A space Baird couldn't give (out of date, unknown): say why and stay where she was (a page she has left says nothing). */
  function onSpaceDone(m) {
    const entry = spaces.find(e => e.id === m.id);
    if (!entry) return;
    if (m.message) toast(m.message);
    entry.done = true;
    entry.refreshing = false;
    if (!m.ok && !entry.rows && entry === topSpace() && !page && !np) { goBack(); return; }
    if (!m.ok) entry.error = m.message || "";
    if (entry === topSpace()) renderSpace();
  }

  /** Back one: the page under it again, as it was (its rows asked again if they hadn't all come). */
  function popSpace() {
    spaces.pop();
    const top = topSpace();
    if (!top) { closeSpaces(0); return; }
    if (top.search ? top.search.q && !top.search.done && !requests.has(top.search.id) : !top.done && !requests.has(top.id)) loadSpace(top);
    renderSpace();
  }

  /** Closes the stack down to n entries (0: the whole space slides away to Home). History is the caller's. */
  function closeSpaces(n) {
    spaces.length = Math.min(spaces.length, n);
    if (spaces.length) { renderSpace(); return; }
    clearInterval(bannerTimer);
    spacePane.style.transition = spacePane.style.transform = "";
    spacePane.classList.remove("in", "sp-opening");
    clearTimeout(spaceHideTimer);
    spaceHideTimer = setTimeout(() => {
      if (spaces.length) return;
      spacePane.hidden = true;
      spaceRoot.replaceChildren();
      spaceRoot._entry = null;
      spacePane.querySelectorAll(".sp-flourish").forEach(f => f.remove());
    }, 280);
  }

  /** Back to the space's own page (its Home menu word). */
  function toSpaceHome() {
    const n = spaces.length - 1 + (page ? 1 : 0);
    if (page) closePage();
    closeSpaces(1);
    dropEntries(n);
  }

  // ---- Search inside a space ----------------------------------------------------------------------------------------
  /**
   * The service's search, as a page on the space's stack (its ⌕, or Disney+'s Search word, which swaps the page like its other
   * words): only that service's titles, in its look. Already there: back to the field.
   */
  function openSpaceSearch(key, replace) {
    const top = topSpace();
    if (top && top.search) { const f = spaceRoot.querySelector(".sp-find input"); if (f) f.focus(); return; }
    openSpace(key, "search", { title: "Search", search: true, replace: !!replace });
  }

  /** Sends the field's search (unless it's the one on screen); an earlier one's results are ignored from now on. */
  function runSpaceSearch(e, again) {
    const s = e.search, q = s.text.trim().slice(0, 200);
    if (!again && q === s.q && (s.id || !q)) return;
    s.q = q;
    s.error = "";
    if (!q) { s.id = 0; s.results = null; s.done = true; renderSpaceResults(e); return; }
    s.done = false;
    s.id = request({ t: "search", q: q, provider: e.key }, { kind: "spsearch" }, true);
    if (!s.id) { s.done = true; s.error = "Not connected to Baird — reconnecting…"; }
    renderSpaceResults(e);
  }

  /** A space's search answering (true: it was one; the Search tab's are its own). */
  function onSpaceResults(m) {
    const e = spaces.find(x => x.search && x.search.id === m.id);
    if (!e) return false;
    e.search.results = m;
    e.search.done = !!m.done;
    if (e === topSpace()) renderSpaceResults(e);
    return true;
  }
  function onSpaceSearchDone(m) {
    const e = spaces.find(x => x.search && x.search.id === m.id);
    if (!e) return;
    e.search.done = true;
    e.search.error = m.message || "";
    if (e === topSpace()) renderSpaceResults(e);
  }

  /** The field (kept across redraws, so the keyboard stays up) and ✕. */
  function spaceFindBox(e) {
    const box = el("div", "sp-find");
    const field = document.createElement("input");
    field.type = "search";
    field.enterKeyHint = "search";
    field.autocomplete = "off";
    field.placeholder = "Search " + spaceName(e);
    field.value = e.search.text;
    const clear = el("button", "sp-find-clear", "✕");
    clear.type = "button";
    clear.setAttribute("aria-label", "Clear");
    clear.hidden = !field.value;
    field.addEventListener("input", () => {
      e.search.text = field.value;
      clear.hidden = !field.value;
      clearTimeout(e.search.timer);
      e.search.timer = setTimeout(() => runSpaceSearch(e, false), DEBOUNCE_MS);
    });
    field.addEventListener("keydown", ev => {
      if (ev.key !== "Enter" || ev.isComposing) return;
      ev.preventDefault();
      clearTimeout(e.search.timer);
      runSpaceSearch(e, false);
      field.blur(); // the keyboard away, to see the results
    });
    clear.addEventListener("pointerdown", ev => ev.preventDefault()); // the field keeps focus
    clear.addEventListener("click", () => {
      field.value = e.search.text = "";
      clear.hidden = true;
      clearTimeout(e.search.timer);
      runSpaceSearch(e, false);
      field.focus();
    });
    box.append(el("span", "sp-find-icon", "⌕"), field, clear);
    return box;
  }

  /** The results in the space's tiles: Live (channels on now), then films and series, then what's on TV; no "get it" badges. */
  function renderSpaceResults(e) {
    const box = spaceRoot.querySelector(".sp-results");
    if (!box || spaceRoot._entry !== e) return;
    box.replaceChildren();
    const s = e.search, r = s.results && s.results.id === s.id ? s.results : null;
    if (!s.q) { box.appendChild(el("p", "sp-note", "Films and series on " + spaceName(e) + ".")); return; }
    const shape = SPACE_SHAPE[e.key] || "wide";
    const groups = [["Live", r ? r.live || [] : [], "wide"], [e.key === "netflix" ? "Films & TV" : "Films and series", r ? r.onDemand || [] : [], shape],
      ["On TV", r ? r.onTv || [] : [], "wide"]];
    let any = false;
    for (const [name, items, tileShape] of groups) {
      if (!items.length) continue;
      any = true;
      box.appendChild(el("h3", "sp-row", name));
      const grid = el("div", "sp-grid " + tileShape);
      for (const item of items) grid.appendChild(spaceTile(item, tileShape, { caption: tileShape === "wide" || SPACE_CAPTION[e.key] === "under" }));
      box.appendChild(grid);
    }
    if (s.error) box.appendChild(el("p", "sp-note", s.error));
    else if (!s.done) box.appendChild(el("p", "sp-note", "Searching…"));
    else if (!any) box.appendChild(el("p", "sp-note", "Nothing on " + spaceName(e) + " for “" + s.q + "”"));
  }

  /** The scope of the menu word a page sits under (a brand page sits under the space's Home: null). */
  function menuScope() {
    const words = new Set(((topSpace().skin || {}).menu || []).map(m => m.scope));
    for (let i = spaces.length - 1; i >= 0; i--) if (spaces[i].scope == null || words.has(spaces[i].scope)) return spaces[i].scope;
    return null;
  }

  /**
   * A menu word: its page replaces whichever sub-page is on top (the stack stays title → page → space → Home however many
   * words she hops between); the space's Home word goes back to the space itself. The word she's on: a bar's stays put, a
   * chosen pill is unchosen (back to the space).
   */
  function menuTap(e, m) {
    if (m.scope === "search") { openSpaceSearch(e.key, true); return; }
    if (m.scope == null) { if (spaces.length > 1) toSpaceHome(); else spaceScroller().scrollTo({ top: 0, behavior: "smooth" }); return; }
    if (e.scope === m.scope) { if (!SPACE_MENU[e.key]) toSpaceHome(); return; }
    openSpace(e.key, m.scope, { title: menuWord(m.label), replace: true });
  }

  /** "MOVIES" → "Movies" (Disney+'s TV menu shouts; its phone app doesn't). */
  function menuWord(label) {
    const s = String(label || "");
    return s === s.toUpperCase() ? s.charAt(0) + s.slice(1).toLowerCase() : s;
  }

  /** Draws the top entry: header, menu, hero, rows. Rows keep their sideways scroll, and the page its place, across a redraw. */
  function renderSpace() {
    const e = topSpace();
    if (!e) return;
    // The search page keeps its field (and the keyboard) while results come: only they are redrawn.
    if (e.search && spaceRoot._entry === e && spaceRoot.querySelector(".sp-results")) { renderSpaceResults(e); return; }
    clearInterval(bannerTimer);
    const same = spaceRoot._entry === e, old = spaceScroller();
    const kept = same && old ? rowScrolls() : e.rowScroll || {};
    const scrollTop = same && old ? old.scrollTop : e.scrollTop;
    spaceRoot._entry = e;
    const skin = e.skin;
    if (skin) applySkin(skin);
    else if (spaceRoot.dataset.skin) { spaceRoot.classList.remove("sp-" + spaceRoot.dataset.skin); spaceRoot.dataset.skin = ""; }
    const scroller = el("div", "sp-scroll");
    // The header (‹, the mark, ⌕) and the space's menu stay at the top while the page scrolls under them, as the apps' own do.
    const top = el("div", "sp-top");
    top.appendChild(spaceHead(e, skin));
    scroller.appendChild(top);
    const menu = skin ? (skin.menu || []) : [];
    const place = skin ? SPACE_MENU[skin.key] || "pills" : "";
    if (place === "pills" && !e.search) {
      const words = menu.filter(m => m.scope != null && m.scope !== "search");
      if (words.length) {
        const pills = el("div", "sp-pills");
        for (const m of words) {
          // Netflix's chosen pill reads "✕ Films" (tap: back to Netflix); the others' is lit in the accent.
          const p = el("button", m.scope === e.scope ? "on" : null, (m.scope === e.scope && skin.key === "netflix" ? "✕ " : "") + m.label);
          p.type = "button";
          p.addEventListener("click", () => menuTap(e, m));
          pills.appendChild(p);
        }
        top.appendChild(pills);
      }
    }
    if (place === "text" && menu.length) {
      // Prime Video: its words in a row under the logo, the one she's on bright.
      const words = el("div", "sp-words");
      const chosen = menuScope();
      for (const m of menu) {
        const b = el("button", m.scope === chosen ? "on" : null, m.label);
        b.type = "button";
        b.addEventListener("click", () => menuTap(e, m));
        words.appendChild(b);
      }
      top.appendChild(words);
    }
    const rows = (e.rows || []).filter(r => r.items && r.items.length);
    // Category pills (iPlayer's menu) sit above the hero; on a category's page, the row it came from with the chosen one lit.
    if (e.pills) scroller.appendChild(rowRenderers.categoryPills(e.pills.row, skin, e));
    else rows.filter(r => r.kind === "categoryPills").forEach(r => scroller.appendChild(rowRenderers.categoryPills(r, skin, e)));
    const isMenuPage = e.scope != null && menu.some(m => m.scope === e.scope);
    if (e.title && !e.search && (!isMenuPage || place === "bar")) scroller.appendChild(el("h2", "sp-title", e.title));
    if (e.search) {
      scroller.append(spaceFindBox(e), el("div", "sp-results"));
    } else {
      if (e.hero && e.hero.length && skin) {
        const hero = (heroRenderers[skin.hero] || heroRenderers.fullBleed)(e, skin);
        if (hero) scroller.appendChild(hero);
      }
      for (const row of rows) {
        if (row.kind === "categoryPills") continue;
        const node = (rowRenderers[row.kind] || rowRenderers.trending)(row, skin, e);
        if (node) scroller.appendChild(node);
      }
      if (!e.rows) scroller.appendChild(el("p", "sp-note", e.error || "Loading…"));
      else if (!rows.length) scroller.appendChild(el("p", "sp-note", e.done ? e.error || "Nothing to show from " + spaceName(e) + " right now" : "Loading…"));
    }
    const parts = [scroller];
    if (place === "bar" && menu.length) {
      const nav = el("nav", "sp-menu");
      const chosen = menuScope();
      for (const m of menu) {
        const b = el("button", m.scope === chosen ? "on" : null, menuWord(m.label));
        b.type = "button";
        b.addEventListener("click", () => menuTap(e, m));
        nav.appendChild(b);
      }
      parts.push(nav);
    }
    spaceRoot.classList.toggle("sp-has-bar", parts.length > 1);
    spaceRoot.replaceChildren(...parts);
    scroller.querySelectorAll("[data-row]").forEach(r => { if (kept[r.dataset.row]) r.scrollLeft = kept[r.dataset.row]; });
    scroller.scrollTop = scrollTop;
    if (e.search) {
      renderSpaceResults(e);
      if (e.search.focus) { e.search.focus = false; const f = scroller.querySelector(".sp-find input"); if (f) f.focus(); }
    }
  }

  /** How far each row on screen has been scrolled sideways, by its key. */
  function rowScrolls() {
    const kept = {};
    spaceRoot.querySelectorAll("[data-row]").forEach(r => { kept[r.dataset.row] = r.scrollLeft; });
    return kept;
  }

  /** ‹, the service's mark (its wordmark, BBC iPlayer's blocks, else its logo or name) and ⌕. */
  function spaceHead(e, skin) {
    const head = el("div", "sp-head");
    const back = el("button", "sp-back", "‹");
    back.type = "button";
    back.setAttribute("aria-label", "Back");
    back.addEventListener("click", goBack);
    head.appendChild(back);
    const markUrl = skin ? skin.wordmark || null : null;
    if (markUrl) {
      const mark = document.createElement("img");
      mark.className = "sp-mark";
      mark.alt = spaceName(e);
      mark.src = markUrl;
      head.appendChild(mark);
    } else if (skin && skin.key === "iplayer") {
      // BBC's three blocks and "iPlayer" in its pink, as its app's header (there is no wordmark file).
      const mark = el("span", "sp-bbc");
      mark.setAttribute("aria-label", spaceName(e));
      for (const c of "BBC") mark.appendChild(el("i", null, c));
      mark.appendChild(el("b", null, "iPlayer"));
      head.appendChild(mark);
    } else if (skin && skin.logo) {
      const logo = document.createElement("img");
      logo.className = "sp-logo";
      logo.alt = spaceName(e);
      logo.src = skin.logo;
      head.appendChild(logo);
    } else head.appendChild(el("b", "sp-name", spaceName(e)));
    if (e.search) { head.appendChild(el("span", "sp-head-gap")); return head; } // already searching: no second ⌕
    const find = el("button", "sp-search", "⌕");
    find.type = "button";
    find.setAttribute("aria-label", "Search " + spaceName(e));
    find.addEventListener("click", () => openSpaceSearch(e.key, false));
    head.appendChild(find);
    return head;
  }

  // ---- A space's tiles ----------------------------------------------------------------------------------------------
  /** A space's picture: the art by ref (wide art for a 16:9 frame), over the title (what shows while it loads, or when there is none). */
  function spaceArt(item, cls, wide) {
    const box = el("div", "sp-art" + (cls ? " " + cls : ""));
    box.appendChild(el("span", "sp-ph", item.title || ""));
    if (item.art !== false && item.ref) {
      const img = document.createElement("img");
      img.loading = "lazy";
      img.alt = "";
      img.addEventListener("error", () => img.remove());
      img.src = artSrc(item.ref, wide && item.kind !== "channel");
      box.appendChild(img);
    }
    return box;
  }

  function spaceProgress(box, progress) {
    if (typeof progress !== "number" || progress <= 0) return;
    const bar = el("i", "sp-prog");
    bar.style.setProperty("--p", String(Math.min(progress, 1)));
    box.appendChild(bar);
  }

  /** A tile: a tap opens its title page inside the space (a channel on now: watches it on the TV); holding it offers its options. */
  function spaceTile(item, shape, opts) {
    opts = opts || {};
    const t = el("button", "sp-tile " + shape);
    t.type = "button";
    const pic = spaceArt(item, item.kind === "channel" ? "logo" : null, /\bwide\b/.test(shape));
    spaceProgress(pic, item.progress);
    if (opts.band) pic.appendChild(el("em", null, item.title));
    if (opts.tag) pic.appendChild(el("span", "sp-tag", opts.tag));
    t.appendChild(pic);
    if (opts.caption) t.appendChild(el("b", null, item.title));
    t.addEventListener("click", () => { if (!wasHeld(t)) openItem(item); });
    holdable(t, item);
    return t;
  }

  function rowBlock(row, cls) {
    const block = el("section", "sp-rowblock k-" + row.kind + (cls ? " " + cls : ""));
    if (row.title) block.appendChild(el("h3", "sp-row", row.title));
    return block;
  }
  function strip(row, cls) {
    const s = el("div", "sp-strip" + (cls ? " " + cls : ""));
    s.dataset.row = row.kind + ":" + row.title;
    return s;
  }

  /**
   * A row of title tiles in the space's shape: Netflix's Continue Watching has the title in a band under the picture, iPlayer and
   * ITVX write it under the tile, Channel 4 across it; iPlayer marks what's new with its pink NEW.
   */
  function titleRow(row, skin, opts) {
    const key = skin ? skin.key : "";
    const block = rowBlock(row), s = strip(row);
    const shape = SPACE_SHAPE[key] || "wide";
    const cw = !!(opts && opts.cw) && shape === "poster";
    const tag = key === "iplayer" && row.kind === "new" ? "NEW" : null;
    for (const item of row.items) {
      s.appendChild(spaceTile(item, cw ? "poster cw" : shape, { band: cw || SPACE_CAPTION[key] === "over", caption: SPACE_CAPTION[key] === "under", tag: tag }));
    }
    block.appendChild(s);
    return block;
  }

  /** Renderers by row kind; each returns the row's element (or null). Unknown kinds draw as a row of titles. */
  const rowRenderers = {
    continueWatching: (row, skin) => titleRow(row, skin, { cw: true }),
    trending: (row, skin) => titleRow(row, skin),
    "new": (row, skin) => titleRow(row, skin),
    genre: (row, skin) => titleRow(row, skin),
    /** Top 10: big outlined numbers beside the posters. */
    top10: (row) => {
      const block = rowBlock(row), s = strip(row, "sp-t10s");
      row.items.forEach((item, i) => {
        const t = spaceTile(item, "poster");
        t.classList.add("sp-t10");
        t.insertBefore(el("b", "sp-num", String(i + 1)), t.firstChild);
        s.appendChild(t);
      });
      block.appendChild(s);
      return block;
    },
    /** Disney+'s brands: a grid of tiles, each opening its brand's page. */
    brandTiles: (row, skin, e) => {
      const grid = el("div", "sp-brands");
      for (const item of row.items) {
        const b = el("button", "sp-brand", item.title);
        b.type = "button";
        b.addEventListener("click", () => openSpace(e.key, item.ref, { title: item.title }));
        grid.appendChild(b);
      }
      return grid;
    },
    /** Pills that swap the rows below for a category's (the pills stay; the chosen one is marked). */
    categoryPills: (row, skin, e) => {
      const s = strip(row, "sp-cats");
      const chosen = e.pills ? e.pills.chosen : null;
      row.items.forEach((item, i) => {
        const on = chosen ? item.ref === chosen : i === 0; // the first (Featured) is the space's own page
        const p = el("button", on ? "on" : null, item.title);
        p.type = "button";
        p.addEventListener("click", () => {
          if (on) { if (!chosen) spaceScroller().scrollTo({ top: 0, behavior: "smooth" }); return; } // Featured on its own page: to the top
          const opts = { title: item.title, pills: { row: row, chosen: item.ref } };
          if (!chosen) openSpace(e.key, item.ref, opts); // from the space's own page: a page of its own
          else if (i === 0) goBack(); // Featured: back to the space's own page
          else { opts.replace = true; openSpace(e.key, item.ref, opts); } // another category: swaps this one
        });
        s.appendChild(p);
      });
      return s;
    },
    /** Channels on now: logo (else its name, in the space's way), what's on, how far in; a tap watches it on the TV. */
    liveChannels: (row, skin) => {
      const block = rowBlock(row), s = strip(row);
      for (const item of row.items) s.appendChild(channelCard(item, skin));
      block.appendChild(s);
      return block;
    },
  };

  /** A channel on now as a card: ITVX's has its LIVE tag. Holding it offers what holding a channel does (its schedule…). */
  function channelCard(item, skin) {
    const c = el("button", "sp-ch");
    c.type = "button";
    c.appendChild(el("b", "sp-ch-name", item.title));
    if (item.art !== false && item.ref) {
      const img = document.createElement("img");
      img.alt = "";
      img.addEventListener("load", () => c.classList.add("has-logo"));
      img.addEventListener("error", () => img.remove());
      img.src = "art/" + encodeURIComponent(item.ref);
      c.appendChild(img);
    }
    if (item.sub) c.appendChild(el("span", "sp-ch-on", item.sub));
    spaceProgress(c, item.progress);
    if (skin && skin.key === "itvx" && item.now !== false) c.appendChild(el("em", "sp-live", "LIVE"));
    c.addEventListener("click", () => { if (!wasHeld(c)) openItem(item); });
    holdable(c, item);
    return c;
  }

  // ---- A space's hero -----------------------------------------------------------------------------------------------
  /**
   * The hero's Play, as the TV's: a channel watches at once; a title plays if something can play it, else Baird answers with its
   * page, which opens in the space (no Now playing first: that waits for what started).
   */
  let heroPlaying = "";
  function heroPlay(item) {
    if (item.kind === "channel") { playOnTv(item.ref, item.title); return; }
    if (heroPlaying === item.ref) return;
    if (!request({ t: "play", ref: item.ref }, { kind: "heroplay", item: item })) return;
    heroPlaying = item.ref;
    renderSpace();
  }
  function onHeroPlayDone(m, info) {
    if (heroPlaying === info.item.ref) heroPlaying = "";
    const stillHere = tab === "home" && topSpace() && !np && !page;
    if (m.ok && m.open) { if (stillHere) openPage({ ref: m.open.ref, title: m.open.title }); else renderSpace(); return; }
    if (m.ok) {
      startPlay(m.id, info.item.title);
      if (np && np.starting) { if (m.started) np.starting.ref = m.started; else np.starting = null; }
      renderNowPlaying();
      return;
    }
    toast(m.message);
    renderSpace();
  }

  /** The hero's watchlist button's words, as the TV's (ProviderHero.WatchlistLabel); Netflix's phone app says My List. */
  function listLabel(key, on) {
    if (key === "iplayer") return on ? "✓ Added" : "+ Add";
    if (key === "prime") return on ? "✓ In watchlist" : "＋ Watchlist";
    return on ? "✓ My List" : "＋ My List";
  }
  /** Adds the title, or takes it off: what the button didn't say (Baird only relabels it if it already is). "…" meanwhile. */
  function heroList(item) {
    if (item.listBusy) return;
    if (!request({ t: "action", ref: item.ref, action: "watchlist", listed: !!item.listed }, { kind: "herolist", item: item })) return;
    item.listBusy = true;
    renderSpace();
  }
  function onHeroListDone(m, info) {
    info.item.listBusy = false;
    if (m.ok && typeof m.listed === "boolean") info.item.listed = m.listed;
    if (m.message) toast(m.message);
    if (m.ok && tab === "home") setTimeout(loadHome, 400); // Home's watchlist row reads the TV's again
    renderSpace();
  }
  function heroButton(text, cls, onClick) {
    const b = el("button", cls, text);
    b.type = "button";
    b.addEventListener("click", ev => { ev.stopPropagation(); onClick(); });
    return b;
  }

  /** The services' hero buttons, in their words (the TV's): Play first; a channel has only Play. */
  const HERO_BUTTONS = {
    iplayer: [["▶ Play", "play"], [null, "watchlist"]],
    itvx: [["▶ Watch now", "play"]],
    channel4: [["▶ Play", "play"]],
    prime: [["▶ Play", "play"], [null, "watchlist"]],
  };
  function heroButtons(skin, item) {
    const btns = el("div", "sp-hero-btns");
    for (const [label, what] of HERO_BUTTONS[skin.key] || [["▶ Play", "play"]]) {
      if (what === "play") btns.appendChild(heroPlayButton(label, item));
      else if (item.kind !== "channel") btns.appendChild(heroListButton(skin, item));
    }
    return btns;
  }
  function heroPlayButton(label, item) {
    const b = heroButton(label, "sp-play" + (heroPlaying === item.ref ? " sp-wait" : ""), () => heroPlay(item));
    if (heroPlaying === item.ref) b.setAttribute("aria-busy", "true");
    return b;
  }
  function heroListButton(skin, item) {
    const b = heroButton(item.listBusy ? "…" : listLabel(skin.key, !!item.listed), "sp-list", () => heroList(item));
    b.setAttribute("aria-pressed", item.listed ? "true" : "false");
    return b;
  }

  /** The line over the hero's title, as the TV's: ITVX's BOX SET, iPlayer's NEW SERIES / FILM, Channel 4's STREAM THE WHOLE SERIES, Prime's. */
  function heroEyebrow(skin, item) {
    const series = item.kind === "series" || item.kind === "episode";
    if (item.kind === "channel") return null;
    if (skin.key === "itvx") return series ? el("span", "sp-label", "BOX SET") : null;
    if (skin.key === "iplayer") return el("span", "sp-label", series ? "NEW SERIES" : "FILM");
    if (skin.key === "channel4") return series ? el("div", "sp-eyebrow", "STREAM THE WHOLE SERIES") : null;
    if (skin.key === "prime") {
      const line = el("div", "sp-eyebrow");
      line.append(el("b", null, "prime"), document.createTextNode(" ✓ Included with Prime"));
      return line;
    }
    return null;
  }

  /** Under the title: what it is when that says something (a film's year, a channel's programme), not "Series" again. */
  function heroMeta(item) {
    return item.sub && item.sub !== "Series" ? el("div", "sp-hero-sub", item.sub) : null;
  }

  /** The picture edge to edge with the words over its foot (ITVX, Prime Video; Channel 4's full-width hero). A tap: its title page. */
  function heroEdge(e, skin) {
    const item = e.hero[0];
    const box = el("div", "sp-edge");
    box.appendChild(spaceArt(item));
    box.appendChild(el("div", "sp-edge-grad"));
    const text = el("div", "sp-edge-text");
    const brow = heroEyebrow(skin, item), meta = heroMeta(item);
    if (brow) text.appendChild(brow);
    text.appendChild(el("h2", "sp-hero-title", item.title));
    if (meta) text.appendChild(meta);
    text.appendChild(heroButtons(skin, item));
    box.appendChild(text);
    box.addEventListener("click", () => openItem(item));
    return box;
  }

  /** Hero renderers by skin.hero; each returns the hero's element. */
  const heroRenderers = {
    /** One tall card (Netflix): the first title, what it is, Play and + My List (a channel: Play only). ITVX and Prime: edge to edge. */
    fullBleed: (e, skin) => {
      if (skin.key !== "netflix") return heroEdge(e, skin);
      const item = e.hero[0];
      const card = el("div", "sp-hero");
      card.appendChild(spaceArt(item));
      card.appendChild(el("div", "sp-hero-grad"));
      if (item.sub) card.appendChild(el("div", "sp-hero-meta", item.sub));
      const btns = el("div", "sp-hero-btns");
      btns.appendChild(heroPlayButton("▶ Play", item));
      if (item.kind !== "channel") btns.appendChild(heroListButton(skin, item));
      card.appendChild(btns);
      card.addEventListener("click", () => openItem(item));
      return card;
    },
    /** A wide banner (Disney+) whose dots page through the titles: swipe, tap a dot, or wait (every 6 s). */
    banner: (e) => {
      const items = e.hero;
      const wrap = el("div", "sp-banner");
      const track = el("div", "sp-banner-track");
      for (const item of items) {
        const slide = el("button", "sp-slide");
        slide.type = "button";
        slide.appendChild(spaceArt(item, null, true));
        slide.appendChild(el("div", "sp-banner-grad"));
        slide.addEventListener("click", () => { if (!wasHeld(slide)) openItem(item); });
        holdable(slide, item);
        track.appendChild(slide);
      }
      const dots = el("div", "sp-dots");
      const mark = () => dots.querySelectorAll("i").forEach((d, i) => d.classList.toggle("on", i === e.heroIndex));
      const go = (i, smooth) => {
        e.heroIndex = (i + items.length) % items.length;
        track.scrollTo({ left: e.heroIndex * track.clientWidth, behavior: smooth ? "smooth" : "auto" });
        mark();
      };
      items.forEach((_, i) => {
        const d = el("i");
        d.addEventListener("click", () => { go(i, true); restart(); });
        dots.appendChild(d);
      });
      let settle = 0;
      track.addEventListener("scroll", () => {
        clearTimeout(settle);
        settle = setTimeout(() => {
          const i = Math.round(track.scrollLeft / Math.max(1, track.clientWidth));
          if (i !== e.heroIndex) { e.heroIndex = i; mark(); }
        }, 80);
      }, { passive: true });
      const restart = () => {
        clearInterval(bannerTimer);
        if (items.length < 2) return;
        bannerTimer = setInterval(() => {
          if (document.hidden || topSpace() !== e || page || np || !track.isConnected) return;
          go(e.heroIndex + 1, true);
        }, BANNER_MS);
      };
      track.addEventListener("touchstart", restart, { passive: true });
      wrap.append(track, dots);
      if (e.heroIndex >= items.length) e.heroIndex = 0;
      mark();
      requestAnimationFrame(() => { track.scrollLeft = e.heroIndex * track.clientWidth; });
      restart();
      return wrap;
    },
    /** iPlayer's split hero on a phone: the picture (pink underline), then its NEW SERIES label, the title and pink Play, + Add. */
    split: (e, skin) => {
      const item = e.hero[0];
      const box = el("div", "sp-split");
      const pic = spaceArt(item, "sp-split-pic", true);
      box.appendChild(pic);
      const text = el("div", "sp-split-text");
      const brow = heroEyebrow(skin, item), meta = heroMeta(item);
      if (brow) text.appendChild(brow);
      text.appendChild(el("h2", "sp-hero-title", item.title));
      if (meta) text.appendChild(meta);
      text.appendChild(heroButtons(skin, item));
      box.appendChild(text);
      box.addEventListener("click", () => openItem(item));
      return box;
    },
    /** Channel 4: the picture across the whole width, its green line and title over the foot, a square green Play. */
    fullWidth: (e, skin) => {
      const hero = heroEdge(e, skin);
      hero.classList.add("wide");
      return hero;
    },
  };
  swipesBack(spacePane, () => spaces.length > 0 && !page && !np);

  // ==== Guide =======================================================================================================
  // What's on and next: one row per channel, at now or an hour swiped to (sideways, or ‹ ›), a whole hour at a time as on the
  // TV. It opens on now, scrolled to the channel that's playing. Tap watches a channel; ⋯ (or holding the row) offers its
  // programme's page and its schedule.
  const GUIDE_FRESH_MS = 60000;
  const GUIDE_BACK_H = 24, GUIDE_AHEAD_H = 47;
  const guide = { id: 0, channels: null, at: 0, error: "", offset: 0, asked: 0, shown: 0, jump: false };
  /** The time an hour offset stands for (Unix seconds): null for now; else whole hours, +1 the next, −1 the start of this one. */
  function guideTime(offset) {
    if (!offset) return null;
    const h = new Date(); h.setMinutes(0, 0, 0);
    return Math.floor(h.getTime() / 1000) + (offset > 0 ? offset : offset + 1) * 3600;
  }
  function guideLabel(offset) {
    const at = guideTime(offset);
    if (at == null) return "Now";
    const d = new Date(at * 1000), today = new Date(); today.setHours(0, 0, 0, 0);
    const days = Math.round((new Date(d).setHours(0, 0, 0, 0) - today.getTime()) / 86400000);
    const day = days === 0 ? "Today" : days === 1 ? "Tomorrow" : days === -1 ? "Yesterday" : d.toLocaleDateString(undefined, { weekday: "short" });
    return day + " " + String(d.getHours()).padStart(2, "0") + ":00";
  }
  function loadGuide(force) {
    if (!force && guide.channels && guide.shown === guide.offset && Date.now() - guide.at < GUIDE_FRESH_MS) { renderGuide(); return; }
    const msg = { t: "guide" }, at = guideTime(guide.offset);
    if (at != null) msg.at = at;
    guide.asked = guide.offset;
    guide.id = request(msg, { kind: "guide" }, true);
    if (!guide.id && !guide.channels) guide.error = "Not connected to Baird — reconnecting…";
    renderGuide();
  }
  /** Move the guide's time by whole hours (a swipe or ‹ ›); the list keeps its place, only the time changes. */
  function stepGuide(hours) {
    const next = Math.max(-GUIDE_BACK_H, Math.min(GUIDE_AHEAD_H, guide.offset + hours));
    if (next === guide.offset) return;
    guide.offset = next;
    const list = $("guide");
    list.classList.remove("slide-later", "slide-earlier");
    void list.offsetWidth; // restart the slide
    list.classList.add(hours > 0 ? "slide-later" : "slide-earlier");
    loadGuide(true);
  }
  $("guide-earlier").addEventListener("click", () => stepGuide(-1));
  $("guide-later").addEventListener("click", () => stepGuide(1));
  (function swipeThroughTime() {
    const pane = $("guide-pane");
    let start = null;
    pane.addEventListener("touchstart", e => {
      guide.jump = false; // moving the list themselves: leave it where they put it
      start = e.touches.length === 1 ? { x: e.touches[0].clientX, y: e.touches[0].clientY } : null;
    }, { passive: true });
    pane.addEventListener("touchend", e => {
      if (!start || e.changedTouches.length !== 1) return;
      const dx = e.changedTouches[0].clientX - start.x, dy = e.changedTouches[0].clientY - start.y;
      start = null;
      // Sideways, plainly: left is later (the time moves on, as the TV's guide scrolls), right is earlier.
      if (Math.abs(dx) > 50 && Math.abs(dx) > 1.5 * Math.abs(dy)) stepGuide(dx < 0 ? 1 : -1);
    }, { passive: true });
  })();
  function onGuide(m) {
    requests.delete(m.id);
    if (m.id !== guide.id) return;
    guide.channels = m.channels || [];
    guide.shown = guide.asked;
    guide.at = Date.now();
    guide.error = "";
    renderGuide();
  }
  function renderGuide() {
    const root = $("guide");
    $("guide-at").textContent = guideLabel(guide.offset) + (guide.shown !== guide.offset ? " …" : "");
    $("guide-earlier").disabled = guide.offset <= -GUIDE_BACK_H;
    $("guide-later").disabled = guide.offset >= GUIDE_AHEAD_H;
    $("guide-status").textContent = guide.channels ? "" : guide.error || "Loading the guide…";
    root.replaceChildren();
    if (!guide.channels) return;
    const later = guide.shown !== 0;
    const playing = tv.nowPlaying && tv.nowPlaying.kind === "live" ? tv.nowPlaying.ref : null;
    let playingRow = null;
    for (const c of guide.channels) {
      const item = { ref: c.ref, kind: "channel", title: c.name, sub: c.number + " " + c.name, now: true };
      const row = el("div", "ch");
      if (c.ref === playing) { row.classList.add("playing"); playingRow = row; }
      row.appendChild(art("square", c.ref, c.art, initials(c.name)));
      const meta = el("div", "meta");
      meta.appendChild(el("span", "num", c.number + "  " + c.name + (c.ref === playing ? "  · Playing" : "")));
      meta.appendChild(el("b", null, c.now ? c.now.title : "No programme information"));
      if (later && c.now) meta.appendChild(el("span", null, c.now.time)); // a time swiped to: when it's on
      if (c.now && c.now.progress != null) {
        const prog = el("div", "prog"), fill = el("i");
        fill.style.width = Math.min(Math.max(c.now.progress, 0), 1) * 100 + "%";
        prog.appendChild(fill);
        meta.appendChild(prog);
      }
      if (c.next) meta.appendChild(el("span", null, "Next " + c.next.time.split("–")[0] + "  " + c.next.title));
      row.appendChild(meta);
      const more = el("button", "more", "⋯");
      more.type = "button";
      more.setAttribute("aria-label", "More for " + c.name);
      more.addEventListener("click", e => { e.stopPropagation(); openHold(item); });
      row.appendChild(more);
      row.addEventListener("click", () => { if (!wasHeld(row)) playOnTv(c.ref, c.name); });
      holdable(row, item);
      root.appendChild(row);
    }
    if (!guide.channels.length) root.appendChild(el("p", "empty", "No channels in the guide."));
    // Opening the tab: straight to the channel that's playing.
    // (Kept until it's known what's playing, unless the viewer has started moving the list themselves.)
    if (guide.jump && guide.shown === 0 && playingRow) {
      guide.jump = false;
      playingRow.scrollIntoView({ block: "center" });
    }
  }

  // ==== Settings ====================================================================================================
  // The TV's Settings rows, used from here: a choice steps ‹ ›, a button does what OK does. Read again every few seconds while
  // open (checks finish, sources answer).
  const SETTINGS_POLL_MS = 3000;
  let settingsId = 0, settingsRows = null, settingsError = "", settingsPoll = 0;
  function stopSettingsPoll() { clearInterval(settingsPoll); settingsPoll = 0; }
  function loadSettings(refresh) {
    settingsId = request({ t: "settings", refresh: !!refresh }, { kind: "settings" }, true);
    if (!settingsId && !settingsRows) { settingsError = "Not connected to Baird — reconnecting…"; renderSettings(); }
  }
  function onSettings(m) {
    requests.delete(m.id);
    if (m.id < settingsId) return; // an older read
    accounts = m.accounts || {};
    secureOrigin = /^https:\/\/[a-z0-9.-]+\.ts\.net$/.test(m.secureOrigin) ? m.secureOrigin : "";
    if (location.hash === "#channel4" && accounts["Channel 4"]) {
      history.replaceState(null, "", location.pathname);
      channel4Sheet(accounts["Channel 4"]);
    }
    settingsRows = m.rows || [];
    // Some providers have no TV status row. Add them to the phone's Sources group.
    for (const label of Object.keys(accounts)) {
      const id = "source:" + label;
      if (!settingsRows.some(row => row.id === id)) settingsRows.push({ id, label });
    }
    settingsError = "";
    renderSettings();
  }
  function useSetting(row, op, confirmed) {
    settingsId = request({ t: "setting", row: row.id, op: op, confirmed: !!confirmed }, { kind: "settings", label: row.label });
  }
  /** The TV's words for the remote's OK, as a phone says them. */
  function phoneWords(text) {
    return String(text || "").replace(/\bPress OK again\b/g, "Tap again").replace(/(^|· )OK to /g, (_, a) => a + (a ? "tap to " : "Tap to "));
  }
  /** Rows whose OK can't be taken back ask on the phone first. */
  const ASK_FIRST = {
    restart: "Restart Baird? The TV shows nothing for a few seconds.",
    phones: "Forget every connected phone? This one too — you'll need to connect it again from the TV.",
  };
  let accounts = {};
  const accountLabels = {
    // signedIn, setUp and signedOut in the TV Settings' words (one rule: Accounts.cs), as a tap's way in to sign-in.
    signedIn: "Signed in", setUp: "Set up", signedOut: "Needs signing in", unknown: "Check sign-in",
    manual: "Sign in", locked: "Check password", code: "Enter code", pending: "Signing in…", unconfigured: "Set up on Pi",
  };

  let secureOrigin = "", stopChannel4 = null;

  function channel4Sheet(status) {
    const title = el("h2", null, "Channel 4");
    const close = button("Close", null, closeSheet);
    const messages = {
      signedIn: "Channel 4 is signed in on the Pi.",
      busy: "Stop playback before signing in.",
      pending: "A sign-in is already in progress. Check Settings for updates.",
      timeout: "Sign-in timed out. Open a new session to try again.",
      cancelled: "Sign-in cancelled.",
      failed: "Channel 4 couldn’t complete sign-in. Try opening a new session.",
      disconnected: secureOrigin ? "The private connection closed. Check Tailscale and try again." : "Connection closed. Connect to the Pi on your home network and try again.",
    };
    const hint = el("p", null, messages[status] || "Control Channel 4’s sign-in page on the Pi from this phone. Baird won’t save your password.");
    if (status === "busy" || status === "pending") return openSheet(title, hint, close);
    if (!secureOrigin) {
      if (status === "manual") return startChannel4();
      const label = status === "signedIn" ? "Check sign-in again" : "Try again";
      return openSheet(title, hint, button(label, null, startChannel4), close);
    }
    if (location.origin !== secureOrigin || !window.isSecureContext) {
      return openSheet(title, hint, el("p", null, "Connect to Tailscale, then open the private remote at " + new URL(secureOrigin).host + "."),
        button("Open secure remote", "primary", () => location.assign(secureOrigin + location.pathname + "#channel4")), close);
    }
    openSheet(title, hint, button(status === "signedIn" ? "Check sign-in again" : "Sign in on this phone", "primary", startChannel4), close);
  }

  function startChannel4() {
    if (secureOrigin ? location.origin !== secureOrigin || !window.isSecureContext : location.protocol !== "http:") {
      return channel4Sheet("disconnected");
    }
    const view = el("div", "c4-view");
    const bar = el("div", "c4-bar");
    bar.append(el("strong", null, "Channel 4"), button("Close", null, closeSheet));
    const hint = el("p", null, "Opening Channel 4 on the Pi…");
    hint.setAttribute("role", "status");
    const screen = el("img", "c4-screen");
    screen.alt = "Channel 4 sign-in page. Tap the page to interact.";
    screen.draggable = false;
    const controls = el("div", "c4-bar");
    const entry = el("div", "c4-bar");
    const input = el("input");
    input.autocapitalize = "none";
    input.spellcheck = false;
    const fill = button("Fill", "primary", () => {
      if (!input.value || !act({ op: "fill", field, value: input.value })) return;
      input.value = "";
      input.blur();
      hint.textContent = "Tap the button on the Channel 4 page to continue.";
    });
    input.onkeydown = e => { if (e.key === "Enter") fill.click(); };
    entry.append(input, fill);
    entry.hidden = controls.hidden = screen.hidden = true;
    controls.append(button("Scroll up", null, () => act({ op: "up" })), button("Scroll down", null, () => act({ op: "down" })));
    view.append(bar, hint, screen);
    if (!secureOrigin) view.append(el("small", null, "HTTP sends your password and page images unencrypted. Use a trusted home network."));
    view.append(entry, controls);
    openSheet(view);

    // Separate, non-reconnecting socket. One request per picture, no replay or persistent storage.
    let socket;
    try { socket = new WebSocket(wsUrl + "?channel4"); }
    catch (_) { return channel4Sheet("disconnected"); }
    let timer, watchdog, field = "", ready = false;
    function finish(status) {
      if (stopChannel4 !== stop) return;
      if (status === "signedIn" || status === "cancelled") {
        closeSheet();
        if (status === "signedIn") toast("Signed in to Channel 4");
      } else {
        stop();
        channel4Sheet(status);
      }
      loadSettings(false);
    }
    function stop() {
      stopChannel4 = null;
      clearTimeout(timer);
      clearTimeout(watchdog);
      input.value = "";
      screen.removeAttribute("src");
      socket.close();
    }
    stopChannel4 = stop;
    function watch() {
      clearTimeout(watchdog);
      watchdog = setTimeout(() => finish("timeout"), 45000);
    }
    function act(message) {
      if (!ready || socket.readyState !== WebSocket.OPEN) {
        if (message.op !== "refresh") hint.textContent = "Page updating. Try again in a moment.";
        return false;
      }
      clearTimeout(timer);
      ready = false;
      socket.send(JSON.stringify(message));
      watch();
      return true;
    }
    screen.onclick = e => {
      const rect = screen.getBoundingClientRect();
      act({ op: "tap", x: Math.floor((e.clientX - rect.left) * 400 / rect.width), y: Math.floor((e.clientY - rect.top) * 560 / rect.height) });
    };
    socket.onerror = socket.onclose = () => finish("disconnected");
    socket.onmessage = e => {
      if (stopChannel4 !== stop) return;
      let m;
      try { m = JSON.parse(e.data); } catch (_) { return finish("failed"); }
      if (!m) return finish("failed");
      if (m.status) return finish(m.status);
      clearTimeout(watchdog);
      if (!m.image || !["", "email", "password", "code"].includes(m.field)) return finish("failed");
      screen.src = "data:image/jpeg;base64," + m.image;
      screen.hidden = controls.hidden = false;
      if (field !== m.field || !field) {
        field = m.field;
        entry.hidden = !field;
        input.value = "";
        input.type = field === "code" ? "text" : field || "text";
        input.autocomplete = field === "password" ? "current-password" : field === "code" ? "one-time-code" : "username";
        input.placeholder = field === "email" ? "Email address" : field === "password" ? "Password" : "Verification code";
        input.setAttribute("aria-label", input.placeholder);
        hint.textContent = field ? "Enter your " + input.placeholder.toLowerCase() + " below, tap Fill, then tap the button on the page." : "Tap the Channel 4 page to continue.";
      }
      ready = true;
      timer = setTimeout(() => act({ op: "refresh" }), 2500);
    };
    watch();
  }
  window.addEventListener("pagehide", () => { if (stopChannel4) closeSheet(); });

  function signInSheet(provider, status) {
    if (provider === "Channel 4") return channel4Sheet(status);
    const title = el("h2", null, provider);
    const close = button("Close", null, closeSheet);
    const prefix = provider === "Disney+" ? "DISNEY" : provider.toUpperCase();
    const messages = {
      signedIn: provider + " is signed in on the Pi.",
      unconfigured: "Set " + prefix + "_USER and " + prefix + "_PASS in ~/.baird/config.ini on the Pi and restart Baird.",
      cancelled: "Sign-in cancelled on the TV.",
      busy: "Stop playback on the TV before signing in.",
      pending: "A sign-in is already in progress. Check Settings for updates.",
      expired: "The verification page is no longer open. Start a new sign-in.",
      failed: "Sign-in failed. Check the saved details on the Pi.",
      locked: "ITVX didn’t accept the last sign-in. Check ITVX_USER and ITVX_PASS on the Pi and restart Baird before trying again.",
      timeout: provider + " took too long to respond. Try again.",
      disconnected: "Connection lost. Check Settings after reconnecting before trying again.",
    };
    function submit(op, code) {
      // Keep the code out of the request history. Never replay it on reconnect.
      const id = nextId++;
      if (!send({ t: "signIn", id, provider, op, code })) return signInSheet(provider, "disconnected");
      const progress = el("p", null, code ? "Checking code…" : "Signing in on the Pi…");
      progress.id = "sign-in-progress";
      progress.dataset.provider = provider;
      progress.dataset.request = String(id);
      progress.setAttribute("role", "status");
      openSheet(title, progress, close);
    }
    if (status === "code" || status === "refused") {
      const input = el("input", "netflix-code");
      input.inputMode = "numeric";
      input.autocomplete = "one-time-code";
      input.setAttribute("aria-label", "Six-digit Netflix code");
      input.enterKeyHint = "done";
      const verify = button("Verify", "primary", () => submit("verify", input.value));
      verify.disabled = true;
      input.oninput = () => {
        input.value = input.value.replace(/[^0-9]/g, "");
        verify.disabled = input.value.length !== 6;
      };
      input.onkeydown = e => { if (e.key === "Enter") verify.click(); };
      const hint = status === "refused" ? "Netflix didn’t accept that code. Try again." : "Enter the six-digit code Netflix sent you.";
      openSheet(title, el("p", null, hint), input, verify, button("Start a new sign-in", null, () => submit("restart")), close);
      input.focus();
      return;
    }
    const instructions = "Use the " + provider + " account saved on the Pi." +
      (provider === "Netflix" ? " Netflix may send you a verification code." : "");
    const message = el("p", null, messages[status] || instructions);
    if (["unconfigured", "busy", "pending", "disconnected", "locked"].includes(status)) return openSheet(title, message, close);
    const label = status === "signedIn" ? "Check sign-in again" : "Sign in to " + provider;
    openSheet(title, message, button(label, status === "signedIn" ? null : "primary", () => submit("start")), close);
  }

  function onSignIn(m) {
    if ($("sign-in-progress")?.dataset.request === String(m.id)) signInSheet(m.provider, m.status);
    if (tab === "settings") loadSettings(true);
  }

  function renderSettings() {
    const root = $("settings");
    $("settings-status").textContent = settingsRows ? "" : settingsError || "Loading…";
    root.replaceChildren();
    if (!settingsRows) return;
    let card = null;
    for (const r of settingsRows) {
      if (r.group || !card) {
        if (r.group) root.appendChild(el("div", "set-group", r.group));
        card = el("div", "set-card");
        root.appendChild(card);
      }
      const account = r.id === "source:" + r.label && accounts[r.label];
      const isButton = account || r.kind === "button";
      const row = el(isButton ? "button" : "div", "set");
      if (isButton) row.type = "button";
      const dot = account ? (["signedIn", "setUp"].includes(account) ? "ok" : ["code", "signedOut", "locked"].includes(account) ? "warning" : "off") : r.dot;
      if (dot) row.appendChild(el("span", "dot " + dot));
      row.appendChild(el("span", "label", r.label));
      if (r.kind === "choice") {
        const step = el("div", "stepper");
        const prev = el("button", null, "‹"), next = el("button", null, "›");
        prev.type = next.type = "button";
        prev.setAttribute("aria-label", "Back to the previous choice");
        next.setAttribute("aria-label", "On to the next choice");
        prev.addEventListener("click", () => useSetting(r, "prev"));
        next.addEventListener("click", () => useSetting(r, "next"));
        step.append(prev, el("span", null, r.value), next);
        row.appendChild(step);
      } else {
        let value = account ? accountLabels[account] + " ›" : phoneWords(r.value);
        if (r.id === "phone") value = "Tap to show the codes on the TV";
        row.appendChild(el("span", "value", value));
      }
      if (isButton) row.addEventListener("click", () => {
        if (account) return signInSheet(r.label, account);
        const ask = ASK_FIRST[r.id];
        if (ask && !(r.id === "phones" && /^None/.test(r.value))) {
          openSheet(el("p", null, ask), button(r.label, "danger", () => { closeSheet(); useSetting(r, "ok"); }), button("Cancel", null, closeSheet));
          return;
        }
        useSetting(r, "ok");
      });
      card.appendChild(row);
    }
  }

  // ==== Remote ======================================================================================================
  // ---- Keys ---------------------------------------------------------------------------------------------------------
  /** Keys this phone holds down, so they can be let go if the page is hidden mid-press. */
  const held = new Set();

  function key(name, down) {
    if (down) held.add(name); else held.delete(name);
    send({ t: "key", key: name, down: down });
  }
  function release(name) { if (held.has(name)) key(name, false); }
  function press(name) { key(name, true); key(name, false); }

  /** A highlight for at least 100 ms from a press: iOS Safari has no vibration to give. */
  function flash(el) {
    el.classList.add("pressed");
    el._pressedAt = Date.now();
    clearTimeout(el._unflash);
    el._unflash = setTimeout(() => el.classList.remove("pressed"), 100);
  }
  function unflash(el) {
    clearTimeout(el._unflash);
    el._unflash = setTimeout(() => el.classList.remove("pressed"), Math.max(0, 100 - (Date.now() - el._pressedAt)));
  }

  // ---- Buttons (and the digit pad) ----------------------------------------------------------------------------------
  // Volume and channel repeat while held, like the physical remote's: the press is re-sent every 150 ms after 400 ms.
  // The arrow pad's arrows repeat too (faster), as the physical remote's do when held.
  const REPEATS = new Set(["voldown", "volup", "chdown", "chup", "up", "down", "left", "right"]), REPEAT_DELAY_MS = 400, REPEAT_MS = 150;
  function stopRepeat(b) { clearTimeout(b._repeatDelay); clearInterval(b._repeat); }
  document.querySelectorAll("button[data-key]").forEach(b => {
    const name = b.dataset.key;
    b.addEventListener("pointerdown", e => {
      e.preventDefault();
      if (b.disabled) return; // e.g. play/pause while the Sonos connects (some browsers still send pointer events)
      b._down = true;
      b.classList.add("pressed");
      b._pressedAt = Date.now();
      clearTimeout(b._unflash);
      key(name, true);
      stopRepeat(b);
      if (REPEATS.has(name))
        b._repeatDelay = setTimeout(() => { b._repeat = setInterval(() => key(name, true), REPEAT_MS); }, REPEAT_DELAY_MS);
    });
    const up = () => {
      if (!b._down) return;
      b._down = false;
      stopRepeat(b);
      unflash(b);
      release(name);
    };
    b.addEventListener("pointerup", up);
    b.addEventListener("pointercancel", up);
    b.addEventListener("pointerleave", up);
  });

  // Swipe pad, arrow keys with OK, or number keys: one tap apart, and the phone remembers which you used last.
  const SURFACES = { pad: "touchpad", arrows: "arrows", digits: "digits" };
  function setMode(mode, first) {
    if (!SURFACES[mode]) mode = "pad";
    if (!first) letGo(true); // nothing stays held on a surface that's gone
    for (const [m, id] of Object.entries(SURFACES)) $(id).hidden = m !== mode;
    document.querySelectorAll("#modes button").forEach(b => b.classList.toggle("on", b.dataset.mode === mode));
    try { localStorage.setItem("bairdRemoteMode", mode); } catch (_) {}
  }
  document.querySelectorAll("#modes button").forEach(b => b.addEventListener("click", () => setMode(b.dataset.mode)));
  let savedMode = "pad";
  try { savedMode = localStorage.getItem("bairdRemoteMode") || "pad"; } catch (_) {}
  setMode(savedMode, true);

  // What's playing, at the top: a tap opens Now playing (as the strip does on the other tabs).
  $("remote-head").addEventListener("click", e => { if (!e.target.closest(".scrub") && tv.nowPlaying) showNowPlaying(); });

  // ---- What the TV holds, inside the keyboard field -----------------------------------------------------------------
  // Shows exactly what Baird says it holds (state.input); the page keeps no copy and never edits it. Drawn over the field
  // (the field itself only sends), scrolled to the end so the caret side is always visible; else a prompt.
  const kbtext = $("kbtext");
  let input = null;
  function showInput(next) {
    input = next || null;
    // Only there while the TV is asking for text (its Search, a channel number, a sign-in code): there's nowhere else to type.
    const typing = document.activeElement === $("kb");
    $("keyboard").hidden = !input && !typing;
    kbtext.replaceChildren();
    kbtext.classList.toggle("tv", !!input);
    if (!input) {
      kbtext.textContent = typing ? "Typing on the TV…" : "Tap to type…";
      return;
    }
    const text = input.text || "", hint = input.hint || "";
    if (input.kind === "code") {
      const boxes = parseInt(hint, 10) || 0, digits = Array.from(text);
      while (digits.length < boxes) digits.push("_");
      kbtext.textContent = "Code " + digits.join(" ");
    } else {
      kbtext.textContent = (input.kind === "search" ? "🔍 " : "") + text + "▏";
      if (input.kind === "channel" && hint) {
        const h = el("span", input.error ? "hint error" : "hint", input.error ? "  " + hint : "  → " + hint);
        kbtext.appendChild(h);
      }
    }
    kbtext.scrollLeft = kbtext.scrollWidth;
  }

  // ---- Touchpad -----------------------------------------------------------------------------------------------------
  // Nothing is sent at touchstart: the touch may become a swipe. Still after 200 ms = OK held down (re-sent every 250 ms so
  // Baird never thinks it stale; Baird's own timing turns a long hold into hold-OK). A swipe of 30 px = one arrow step; the
  // finger staying down 400 ms after a swipe repeats that arrow every 120 ms until it lifts.
  const SWIPE_PX = 30, STILL_PX = 10, TAP_MS = 200, OK_REPEAT_MS = 250, ARROW_DELAY_MS = 400, ARROW_REPEAT_MS = 120;
  const pad = $("touchpad");
  let g = null; // the gesture in progress: { id, x0, y0, travel, mode: "pending"|"ok"|"swiped", arrow, timer, repeat }

  function resetGesture() {
    if (!g) return;
    clearTimeout(g.timer); clearInterval(g.repeat);
    if (g.mode === "ok") release("ok");
    if (g.arrow) release(g.arrow);
    pad.classList.remove("pressed");
    g = null;
  }

  pad.addEventListener("pointerdown", e => {
    if (g) return; // one finger at a time
    e.preventDefault();
    try { pad.setPointerCapture(e.pointerId); } catch (_) {}
    const gesture = g = { id: e.pointerId, x0: e.clientX, y0: e.clientY, travel: 0, mode: "pending", arrow: null, timer: 0, repeat: 0 };
    gesture.timer = setTimeout(() => {
      if (g !== gesture || gesture.mode !== "pending" || gesture.travel >= STILL_PX) return;
      gesture.mode = "ok";
      pad.classList.add("pressed");
      key("ok", true);
      gesture.repeat = setInterval(() => key("ok", true), OK_REPEAT_MS);
    }, TAP_MS);
  });

  pad.addEventListener("pointermove", e => {
    if (!g || e.pointerId !== g.id || g.mode === "ok" || g.mode === "swiped") return;
    const dx = e.clientX - g.x0, dy = e.clientY - g.y0;
    g.travel = Math.max(g.travel, Math.hypot(dx, dy));
    if (Math.max(Math.abs(dx), Math.abs(dy)) < SWIPE_PX) return;
    // One step per swipe, in the dominant direction; more only by keeping the finger down.
    const arrow = Math.abs(dx) > Math.abs(dy) ? (dx > 0 ? "right" : "left") : (dy > 0 ? "down" : "up");
    clearTimeout(g.timer);
    g.mode = "swiped"; g.arrow = arrow;
    press(arrow);
    flash(pad);
    const gesture = g;
    g.timer = setTimeout(() => {
      if (g !== gesture) return;
      key(arrow, true);
      gesture.repeat = setInterval(() => key(arrow, true), ARROW_REPEAT_MS);
    }, ARROW_DELAY_MS);
  });

  function lift(e, tapAllowed) {
    if (!g || e.pointerId !== g.id) return;
    const tap = tapAllowed && g.mode === "pending" && g.travel < STILL_PX;
    resetGesture();
    if (tap) { press("ok"); flash(pad); }
  }
  pad.addEventListener("pointerup", e => lift(e, true));
  pad.addEventListener("pointercancel", e => lift(e, false));
  pad.addEventListener("contextmenu", e => e.preventDefault());

  // ---- Scrub bars ---------------------------------------------------------------------------------------------------
  // The Remote tab's and Now playing's: drag to seek, showing what the drop will mean; the knob follows Baird otherwise.
  const pad2 = n => String(n).padStart(2, "0");

  function makeScrub(root) {
    const part = name => root.querySelector("." + name), track = part("track"), target = part("target");
    let bar = null, drag = null; // drag: { id, fraction }

    function place(fraction) {
      const pct = (Math.min(Math.max(fraction, 0), 1) * 100) + "%";
      part("fill").style.width = pct;
      part("knob").style.left = pct;
      target.style.left = pct;
    }

    /** What a drag to this point means: a position (on demand) or a clock time (live), as the TV's own bar would say it. */
    function targetLabel(fraction) {
      if (!bar) return "";
      if (bar.live) {
        const d = new Date(bar.leftEdgeMs + fraction * bar.lengthS * 1000);
        return pad2(d.getHours()) + ":" + pad2(d.getMinutes());
      }
      const s = Math.floor(fraction * bar.lengthS), h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, sec = s % 60;
      return h >= 1 ? h + ":" + pad2(m) + ":" + pad2(sec) : Math.floor(s / 60) + ":" + pad2(sec);
    }

    function dragTo(e) {
      const r = track.getBoundingClientRect();
      drag.fraction = r.width > 0 ? Math.min(Math.max((e.clientX - r.left) / r.width, 0), 1) : 0;
      place(drag.fraction);
      target.textContent = targetLabel(drag.fraction);
    }

    root.addEventListener("pointerdown", e => {
      if (drag || !bar) return;
      e.preventDefault();
      try { root.setPointerCapture(e.pointerId); } catch (_) {}
      drag = { id: e.pointerId, fraction: bar.fraction };
      root.classList.add("dragging");
      target.hidden = false;
      dragTo(e);
    });
    root.addEventListener("pointermove", e => { if (drag && e.pointerId === drag.id) dragTo(e); });
    function endDrag(e, seek) {
      if (!drag || e.pointerId !== drag.id) return;
      const fraction = drag.fraction;
      drag = null;
      root.classList.remove("dragging");
      target.hidden = true;
      if (seek) send({ t: "seek", fraction: fraction });
      else if (bar) place(bar.fraction);
    }
    root.addEventListener("pointerup", e => endDrag(e, true));
    root.addEventListener("pointercancel", e => endDrag(e, false));

    return {
      /** Baird's bar (null: nothing to scrub, hidden). */
      show(next) {
        bar = next || null;
        root.hidden = !bar;
        if (!bar) { drag = null; root.classList.remove("dragging"); target.hidden = true; return; }
        part("left").textContent = bar.left || "";
        part("mid").textContent = bar.mid || "";
        part("right").textContent = bar.right || "";
        if (!drag) place(bar.fraction); // never yank the knob from under the finger
      },
      /** Drop a drag without seeking (the page was hidden mid-drag). */
      cancel() { if (drag) endDrag({ pointerId: drag.id }, false); },
    };
  }
  const remoteScrub = makeScrub($("scrub")), npScrub = makeScrub($("np-scrub"));
  function cancelDrag() { remoteScrub.cancel(); npScrub.cancel(); }

  // ---- State from Baird ---------------------------------------------------------------------------------------------
  /** What the TV is playing, from the latest state: Now playing and its strip draw from this. */
  let tv = { title: null, paused: false, bar: null, nowPlaying: null };

  /** The Sonos is starting: nothing to pause yet, so play/pause shows loading. */
  function connecting() { return !!(tv.nowPlaying && tv.nowPlaying.connecting); }
  /** Play/pause's face: loading while the Sonos connects, else what pressing it does. */
  function ppText() { return connecting() ? "…" : tv.paused ? "▶" : "❚❚"; }

  function remoteState(m) {
    showInput(m.input);
    const title = $("title");
    title.textContent = m.title || "Nothing playing";
    title.classList.toggle("none", !m.title);
    $("subtitle").textContent = m.subtitle || "";
    tv = { title: m.title || null, paused: !!m.paused, bar: m.bar || null, nowPlaying: m.nowPlaying || null };
    if (guide.jump && !$("guide-view").hidden) renderGuide(); // now it's known what's playing: the guide can go to it
    if (np && np.starting && np.starting.reconnected) { clearTimeout(np.startTimer); np.starting = null; }
    $("playpause").textContent = !tv.bar ? "⏯" : ppText();
    $("playpause").disabled = connecting();
    remoteScrub.show(tv.bar);
    renderNowPlaying();
    renderStrip();
  }

  // ==== Now playing =================================================================================================
  // A page about whatever the TV is playing (whoever started it), over everything; a strip above the tabs everywhere else.
  // It shows only the controls the TV offers for this playback (null in nowPlaying = not offered). Its lists are asked for
  // when it opens and whenever what plays changes; opening or scrolling it changes nothing on the TV.
  const npPane = $("np-pane");
  /** A play that never shows up on the TV stops saying "Starting…" after this long. */
  const STARTING_MAX_MS = 20000;
  /**
   * The open page, else null: the play that opened it (openedBy), a play it is waiting for (starting: { id, title, ref }, the
   * ref once Baird says what started), its lists, which ref they were asked for, the request answering them and its failure.
   */
  let np = null;

  /** What the page goes back to: the Remote tab, the show page, or Search. */
  function underneath() {
    if (page) return (page.show && page.show.title) || page.title || TAB_NAMES[tab];
    if (tab === "home" && topSpace()) return spaceName(topSpace());
    return TAB_NAMES[tab] || "Back";
  }

  function openNowPlaying() {
    if (np) return;
    letGo(true); // nothing stays held on a tab you can't see
    $("kb").blur();
    field.blur();
    closeSheet();
    np = { openedBy: 0, starting: null, startTimer: 0, lists: null, listsFor: undefined, listsId: 0, listsError: "", artKey: null };
    $("np-back").textContent = "‹ " + underneath();
    document.body.classList.add("np-open");
    const sheet = $("now-playing");
    clearTimeout(npHideTimer);
    sheet.hidden = false;
    npPane.style.transition = npPane.style.transform = "";
    void sheet.offsetHeight; // from below the screen, then slide up
    sheet.classList.add("in");
    npPane.scrollTop = 0;
    pushEntry();
  }

  let npHideTimer = 0;
  function closeNowPlaying() {
    clearTimeout(np.startTimer);
    np = null;
    npScrub.cancel();
    npPane.style.transition = npPane.style.transform = "";
    $("now-playing").classList.remove("in"); // slides back down
    clearTimeout(npHideTimer);
    npHideTimer = setTimeout(() => { if (!np) { $("now-playing").hidden = true; $("np-lists").replaceChildren(); } }, 320);
    document.body.classList.remove("np-open");
    renderStrip();
  }

  /** The strip, or a row on its own page: Now playing, now. */
  function showNowPlaying() {
    openNowPlaying();
    renderNowPlaying();
    renderStrip();
  }

  /** A play just sent (its request id; 0 = not sent): Now playing at once, saying "Starting <title>…" until the TV is on it. */
  function startPlay(id, title) {
    if (!id) return;
    if (!np) { openNowPlaying(); np.openedBy = id; }
    clearTimeout(np.startTimer);
    np.starting = { id: id, title: title || "", ref: null };
    np.startTimer = setTimeout(() => {
      if (!np || !np.starting || np.starting.id !== id) return;
      np.starting = null;
      renderNowPlaying();
    }, STARTING_MAX_MS);
    np.lists = null;
    np.listsFor = undefined; // asked again for what starts, even if it was already playing
    npPane.scrollTop = 0;
    renderNowPlaying();
    renderLists();
    renderStrip();
  }

  /** Draws the page from the latest state (every push: only text and the bar change unless what plays does). */
  function renderNowPlaying() {
    if (!np) return;
    const n = tv.nowPlaying;
    if (np.starting && np.starting.ref && n && n.ref === np.starting.ref) { clearTimeout(np.startTimer); np.starting = null; }
    const starting = np.starting, shown = starting ? null : n;

    const artKey = starting ? "starting" : shown ? shown.kind + ":" + shown.ref : "none";
    if (np.artKey !== artKey) {
      np.artKey = artKey;
      const box = $("np-art");
      box.className = "np-art" + (shown ? " " + shown.kind : "");
      box.replaceChildren();
      if (shown && shown.ref) {
        const img = art(shown.kind === "live" ? "" : "hero", shown.ref, true).querySelector("img");
        if (img) box.appendChild(img);
      }
      if (shown && shown.kind === "live") box.appendChild(el("span", "badge-live", "LIVE"));
    }

    const title = $("np-title");
    title.textContent = starting ? "Starting " + (starting.title || "on the TV") + "…" : shown ? tv.title || "" : "Nothing playing";
    title.classList.toggle("none", !starting && !shown);
    // "ends HH:mm" once: an on-demand bar says it itself ("Ends at"); a live bar ends at now, so the programme's end goes here.
    const barSaysEnd = !!tv.bar && !tv.bar.live;
    $("np-sub").textContent = shown ? [shown.subtitle, shown.endsAt && !barSaysEnd ? "ends " + shown.endsAt : null].filter(Boolean).join(" · ") : "";

    npScrub.show(shown ? tv.bar : null);
    const live = !!shown && shown.kind === "live", canSkip = !!shown && !!tv.bar && tv.bar.lengthS > 0;
    $("np-transport").hidden = !shown;
    $("np-pp").textContent = ppText();
    $("np-pp").disabled = connecting();
    $("np-back10").hidden = !canSkip;
    $("np-fwd30").hidden = !canSkip || live;
    $("np-live").hidden = !live || !shown.canJumpToLive;

    $("np-chdown").hidden = $("np-chup").hidden = !live;
    const subs = $("np-subs");
    subs.hidden = !shown || shown.subtitlesOn == null;
    subs.classList.toggle("on", !!shown && shown.subtitlesOn === true);
    subs.querySelector("span").textContent = shown && shown.subtitlesOn != null ? (shown.subtitlesOn ? "On" : "Off") : "";
    const audio = $("np-audio");
    audio.hidden = !shown || shown.audio == null;
    audio.querySelector("span").textContent = shown && shown.audio != null ? shown.audio : "";
    $("np-startover").hidden = !shown || !shown.canStartOver;
    // "Play on Sonos" / "Play on TV", as the TV's hold-OK menu offers it.
    const output = $("np-output");
    output.hidden = !shown || shown.listenOn == null;
    output.textContent = shown && shown.listenOn != null ? shown.listenOn : "";
    $("np-stop").hidden = !shown;
    $("np-buttons").hidden = !Array.from($("np-buttons").children).some(b => !b.hidden);

    // Up next says "plays automatically" as Settings' autoplay is: redrawn when it's switched on the TV.
    const autoplay = !!shown && !!shown.autoplay;
    if (np.autoplay !== autoplay) { np.autoplay = autoplay; if (np.lists) renderLists(); }

    if (!starting && np.listsFor !== (shown ? shown.ref : null)) requestLists();
  }

  /** Asks for the lists of what plays now (again, after a failure: the Try again button). */
  function requestLists() {
    if (!np) return;
    np.listsFor = tv.nowPlaying ? tv.nowPlaying.ref : null;
    np.lists = null;
    np.listsError = "";
    np.listsId = request({ t: "nowplaying" }, { kind: "nowplaying" }, true);
    if (!np.listsId) np.listsError = "Not connected to Baird — reconnecting…";
    renderLists();
  }

  function onLists(m) {
    requests.delete(m.id);
    if (!np || m.id !== np.listsId) return; // asked for something that has stopped playing since
    np.lists = m;
    renderLists();
  }

  function onListsFailed(m) {
    if (!np || m.id !== np.listsId) return;
    np.listsError = m.message || "Couldn't load what's next.";
    renderLists();
  }

  /** A section heading, with words or a link on the right. */
  function section(root, text, aside) {
    const h = el("div", "np-sec");
    h.appendChild(el("b", null, text));
    if (typeof aside === "string") h.appendChild(el("span", null, aside));
    else if (aside) h.appendChild(aside);
    root.appendChild(h);
  }

  function link(text, onClick) {
    const b = el("button", null, text);
    b.type = "button";
    b.addEventListener("click", onClick);
    return b;
  }

  /** A picture with its title under it, in a row that scrolls sideways; the one playing now does nothing (but can still be held). */
  function tile(item, onTap, shape) {
    shape = shape || (item.kind === "channel" ? "square" : "wide");
    const t = el("button", "tile " + shape);
    t.type = "button";
    const pic = art(shape, item.ref, item.art, item.kind === "channel" ? initials(item.title) : "");
    const bar = progressBar(item.progress);
    if (bar) pic.appendChild(bar);
    t.appendChild(pic);
    t.appendChild(el("b", null, item.title));
    const playing = item.badge === "playing";
    const badge = badgeText(item.badge);
    const sub = playing ? "Playing" : [badge, item.sub].filter(Boolean).join(" · ");
    if (sub) t.appendChild(el("span", null, sub));
    if (playing) t.classList.add("playing");
    t.addEventListener("click", () => { if (!wasHeld(t) && !playing) onTap(item); });
    holdable(t, item);
    return t;
  }

  function tiles(root, items, onTap, shape) {
    const row = el("div", "tiles");
    for (const item of items) row.appendChild(tile(item, onTap, shape));
    root.appendChild(row);
  }

  const playItem = item => playOnTv(item.ref, item.title);

  /** Up next, More from, what's next and on elsewhere (live), Continue watching and the watchlist; rows not held are left out. */
  function renderLists() {
    const root = $("np-lists");
    root.replaceChildren();
    if (!np || np.starting) return;
    const L = np.lists, n = tv.nowPlaying;
    if (!L) {
      if (np.listsError) root.append(el("p", "loading", np.listsError), button("Try again", null, requestLists));
      else root.appendChild(el("p", "loading", "Loading…"));
      return;
    }
    if (L.upNext) {
      section(root, "Up next", np.autoplay ? "plays automatically" : null);
      const card = el("div", "np-next");
      card.appendChild(art("wide", L.upNext.ref, L.upNext.art, ""));
      const meta = el("div", "meta");
      meta.appendChild(el("b", null, L.upNext.title));
      if (L.upNext.sub) meta.appendChild(el("span", null, L.upNext.sub));
      card.append(meta, button("Play next", "primary go", () => playItem(L.upNext)));
      root.appendChild(card);
    }
    const more = L.moreFrom;
    if (more && more.items && more.items.length) {
      const youtube = !!n && n.kind === "youtube";
      const toPage = n && n.ref ? link(youtube ? "Channel ›" : "Show page ›", () => openPage({ ref: n.ref, title: more.title })) : null;
      section(root, youtube ? "More from " + more.title : more.title, toPage);
      // A channel's videos as results (newest first), a season as tiles; either way a tap plays it.
      if (youtube) for (const item of more.items) root.appendChild(resultRow(item, playItem));
      else tiles(root, more.items, playItem);
    }
    if (L.nextOnChannel && L.nextOnChannel.length) {
      section(root, "Next on " + ((n && n.channel) || "this channel"));
      for (const p of L.nextOnChannel) {
        const row = el("div", "listing");
        row.append(el("b", null, p.time), el("span", null, p.title));
        root.appendChild(row);
      }
    }
    if (L.onNowElsewhere && L.onNowElsewhere.length) {
      section(root, "On now elsewhere");
      for (const item of L.onNowElsewhere) root.appendChild(resultRow(item));
    }
    if (L.continueWatching && L.continueWatching.length) {
      section(root, "Continue watching");
      tiles(root, L.continueWatching, openItem);
    }
    if (L.watchlist && L.watchlist.length) {
      section(root, "From your watchlist");
      tiles(root, L.watchlist, openItem);
    }
  }


  /** A Now playing button: sends its command, lit for a moment. */
  function npButton(id, onPress) {
    const b = $(id);
    b.addEventListener("click", () => { flash(b); onPress(); });
  }
  // Relative to wherever the TV is, so quick taps add up (the bar the phone last heard can be a second old).
  npButton("np-back10", () => send({ t: "skip", seconds: -10 }));
  npButton("np-fwd30", () => send({ t: "skip", seconds: 30 }));
  npButton("np-live", () => send({ t: "live" }));
  npButton("np-subs", () => send({ t: "subtitles" }));
  npButton("np-audio", () => send({ t: "audio" }));
  npButton("np-startover", () => send({ t: "startover" }));
  npButton("np-output", () => send({ t: "output" }));
  npButton("np-stop", () => send({ t: "stop" }));
  $("np-back").addEventListener("click", goBack);
  swipesBack(npPane, () => !!np);

  // ---- The strip ----------------------------------------------------------------------------------------------------
  /** Above the tabs on every page and tab but Now playing itself, while something plays: tap → Now playing, ❚❚ → pause. */
  function renderStrip() {
    const n = tv.nowPlaying, strip = $("np-strip"), visible = !!n && !np;
    strip.hidden = !visible;
    document.body.classList.toggle("has-strip", visible);
    if (!visible) return;
    const key = n.kind + ":" + n.ref;
    if (strip.dataset.key !== key) {
      strip.dataset.key = key;
      const pic = art("wide", n.ref, !!n.ref, "");
      if (n.kind === "live") pic.classList.add("logo");
      $("np-strip-art").replaceChildren(pic);
    }
    $("np-strip-title").textContent = tv.title || "Playing";
    const from = (n.subtitle || "").split(" · ")[0];
    $("np-strip-sub").textContent = (from ? from + " · " : "") + "on the TV";
    $("np-strip-fill").style.width = (tv.bar ? Math.min(Math.max(tv.bar.fraction, 0), 1) * 100 : 0) + "%";
    $("np-strip-pp").textContent = ppText();
    $("np-strip-pp").disabled = connecting();
  }
  $("np-strip").addEventListener("click", showNowPlaying);
  $("np-strip").addEventListener("keydown", e => {
    if (e.target !== e.currentTarget) return; // its ❚❚ button's own Enter / space pauses
    if (e.key === "Enter" || e.key === " ") { e.preventDefault(); showNowPlaying(); }
  });
  $("np-strip-pp").addEventListener("click", e => {
    e.stopPropagation();
    flash($("np-strip-pp"));
    press("playpause");
  });

  // ---- Keyboard field -----------------------------------------------------------------------------------------------
  // The field only sends: the TV's text shows over it. It always holds one zero-width space so iOS still fires a delete when
  // there is "nothing" left to delete.
  // While a keyboard is composing (IME, live dictation) the field is left alone; what was composed is sent at compositionend.
  const kb = $("kb"), ZWSP = "​", MAX_TEXT = 200;
  let composing = false;
  function keepField() {
    if (composing) return;
    if (kb.value !== ZWSP) kb.value = ZWSP;
    if (document.activeElement === kb && (kb.selectionStart !== 1 || kb.selectionEnd !== 1))
      try { kb.setSelectionRange(1, 1); } catch (_) {}
  }
  function sendText(text) {
    if (!text) return;
    for (let i = 0; i < text.length; i += MAX_TEXT) send({ t: "text", text: text.slice(i, i + MAX_TEXT) });
  }
  function enter() { press("ok"); }

  kb.addEventListener("beforeinput", e => {
    if (composing || e.isComposing) return;
    e.preventDefault();
    switch (e.inputType) {
      case "insertText": case "insertReplacementText": case "insertFromPaste": case "insertFromDictation":
        sendText(e.data != null ? e.data : (e.dataTransfer ? e.dataTransfer.getData("text/plain") : ""));
        break;
      case "deleteContentBackward": case "deleteWordBackward": case "deleteSoftLineBackward": case "deleteHardLineBackward":
        // A held backspace speeds up into word and line deletes: each is still one backspace on the TV.
        send({ t: "backspace" });
        break;
      case "insertLineBreak": case "insertParagraph":
        enter();
        break;
    }
    keepField();
  });
  kb.addEventListener("keydown", e => {
    if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); enter(); }
  });
  // Input that beforeinput can't cancel (a composing keyboard): send what was composed, then put the field back.
  kb.addEventListener("compositionstart", () => { composing = true; });
  kb.addEventListener("compositionend", e => { composing = false; sendText(e.data); keepField(); });
  kb.addEventListener("input", keepField);
  // The caret can be moved before the zero-width space without any input event; put it back after it.
  document.addEventListener("selectionchange", () => { if (document.activeElement === kb) keepField(); });
  kb.addEventListener("focus", () => { showInput(input); keepField(); });
  // A keyboard that never sent compositionend (dismissed mid-word) must not leave typing switched off.
  kb.addEventListener("blur", () => { composing = false; keepField(); showInput(input); });
  // The field sits near the top so the keyboard never covers it: the page itself mustn't be pushed up out of view.
  kb.addEventListener("focus", () => setTimeout(() => window.scrollTo(0, 0), 60));
  keepField();

  // ---- The keyboard goes away with a tap anywhere else ----------------------------------------------------------------
  // (Not on the field itself or its ✕, which keeps it up for the next search.)
  document.addEventListener("pointerdown", e => {
    const a = document.activeElement;
    if (!a || (a.tagName !== "INPUT" && a.tagName !== "TEXTAREA")) return;
    if (e.target === a || e.target.closest("#search-clear, #keyboard")) return;
    a.blur();
  }, true);

  // ---- Page lifecycle -----------------------------------------------------------------------------------------------
  /** Let go of everything mid-press: telling Baird (a hidden page never sees the finger lift) or not (the socket is gone). */
  function letGo(tellBaird) {
    if (!tellBaird) held.clear();
    resetGesture();
    if (tellBaird) cancelDrag(); // a drag outlives a short drop: its seek goes once reconnected
    document.querySelectorAll("button[data-key]").forEach(b => { b._down = false; stopRepeat(b); b.classList.remove("pressed"); });
    Array.from(held).forEach(k => key(k, false));
  }
  /** iOS can leave a suspended page's socket claiming OPEN though it is dead; after this long hidden, start a fresh one. */
  const STALE_AFTER_HIDDEN_MS = 3000;
  let hiddenAt = 0;
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "hidden") { hiddenAt = Date.now(); letGo(true); return; }
    if (hiddenAt && Date.now() - hiddenAt > STALE_AFTER_HIDDEN_MS && ws) {
      const old = ws;
      ws = null; // its close is not a drop to react to
      old.close();
    }
    hiddenAt = 0;
    retryDelay = 1000;
    connect();
  });
  window.addEventListener("pagehide", () => letGo(true));

  let startTab = "home";
  try { startTab = localStorage.getItem("bairdTab") || "home"; } catch (_) {}
  connect();
  openTab(location.hash === "#channel4" ? "settings" : startTab);
})();
