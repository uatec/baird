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
    if (name !== tab && page) goBack(); // the page belonged to the tab being left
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
    if (name === "guide") loadGuide(false);
    if (name === "search" && !search.query) loadRecent();
    if (name === "settings") loadSettings(true);
    stopSettingsPoll();
    if (name === "settings") settingsPoll = setInterval(() => { if (!document.hidden) loadSettings(false); }, SETTINGS_POLL_MS);
  }
  document.querySelectorAll("#tabs button").forEach(b => b.addEventListener("click", () => {
    if (np) goBack(); // the tabs are under Now playing: only reachable once it's gone, but be sure
    if (b.dataset.tab === tab && page) { goBack(); return; } // the tab you're on: back to its top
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
    $("sheet-panel").replaceChildren(...children);
    $("sheet").hidden = false;
  }
  function closeSheet() { $("sheet").hidden = true; $("sheet-panel").replaceChildren(); }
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
    const acts = (m.actions || []).map(a => button(a.label, a.primary ? "primary" : a.confirm ? "danger" : null, () => holdAction(a, item)));
    if (!acts.length) acts.push(el("p", null, "Nothing to do with this one."));
    openSheet(holdHead(m.title, m.sub), ...acts, button("Cancel", null, closeSheet));
  }

  function holdAction(a, item) {
    closeSheet();
    if (a.id === "open" || a.id === "series") { openPage(item); return; } // pages open on the phone, never on the TV
    if (a.id === "schedule") { openSchedule(item.ref); return; }
    const playing = ["play", "resume", "playstart", "watch"].includes(a.id) || a.id.startsWith("from:");
    const id = request({ t: "action", ref: item.ref, action: a.id }, { kind: "action", label: a.label, playing: playing });
    if (playing) startPlay(id, item.title);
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
  /** A picture by ref (art/<ref>, beside this page), over a placeholder that shows when there is none or it fails to load. */
  function art(shape, ref, has, placeholder) {
    const box = el("div", "art " + shape, placeholder || "");
    if (has !== false && ref) {
      const img = document.createElement("img");
      img.loading = "lazy";
      img.alt = "";
      img.addEventListener("error", () => img.remove());
      img.src = "art/" + encodeURIComponent(ref);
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
  const search = { id: 0, query: "", results: null, done: true, error: "", timer: 0 };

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

  /** The results so far, grouped as the TV groups them: Live · On demand · On TV · YouTube. */
  function renderResults() {
    const list = $("results");
    list.replaceChildren();
    searchStatus();
    renderRecent();
    const r = search.results;
    if (!r || !search.query) return;
    const groups = [["Live", r.live || []], ["On demand", r.onDemand || []], ["On TV", r.onTv || []], ["YouTube", r.youTube || []]];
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
    page = { tapped: item.ref, title: item.title, id: 0, show: null, done: false, error: "", season: null, focused: false, queuedSeason: null };
    $("back").textContent = "‹ " + TAB_NAMES[tab];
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
    closePage.timer = setTimeout(() => { if (!page) { showPane.hidden = true; $("show").replaceChildren(); } }, 280);
  }

  // ---- History and back ---------------------------------------------------------------------------------------------
  // The show page and Now playing each get a history entry, so the browser's own back (iOS edge swipe, Android back) closes
  // them one at a time. Our own back (‹, swipe) closes at once (so a second back or swipe finds the next thing down and can't
  // leave the app), then drops its entry. history.back() is asynchronous: an entry for something opened while it is on its way
  // is pushed once it lands, or that back would pop it.
  let entries = 0, backsPending = 0, unpushed = 0;
  function pushEntry() {
    if (backsPending) { unpushed++; return; }
    history.pushState({ bairdPage: true }, "");
    entries++;
  }
  function dropEntry() {
    if (unpushed) { unpushed--; return; }
    if (!entries) return;
    entries--;
    backsPending++;
    history.back();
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

  /** Closes what's on top: Now playing, else the show page. */
  function closeTop() {
    if (np) closeNowPlaying();
    else if (page) closePage();
  }
  /** The back buttons and the swipes. */
  function goBack() {
    if (!np && !page) return;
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
    const hero = el("div", "hero");
    if (s && s.art) hero.appendChild(art("", s.ref, true).querySelector("img"));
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
  const home = { id: 0, rows: null, error: "" };
  function loadHome() {
    home.id = request({ t: "home" }, { kind: "home" }, true);
    if (!home.id && !home.rows) home.error = "Not connected to Baird — reconnecting…";
    renderHome();
  }
  function onHome(m) {
    requests.delete(m.id);
    if (m.id !== home.id) return;
    home.rows = m.rows || [];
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
    root.replaceChildren();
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

  // ==== Guide =======================================================================================================
  // Now & next: one row per channel. Tap watches it; ⋯ (or holding the row) offers its programme's page and its schedule.
  const GUIDE_FRESH_MS = 60000;
  const guide = { id: 0, channels: null, at: 0, error: "" };
  function loadGuide(force) {
    if (!force && guide.channels && Date.now() - guide.at < GUIDE_FRESH_MS) return;
    guide.id = request({ t: "guide" }, { kind: "guide" }, true);
    if (!guide.id && !guide.channels) guide.error = "Not connected to Baird — reconnecting…";
    renderGuide();
  }
  function onGuide(m) {
    requests.delete(m.id);
    if (m.id !== guide.id) return;
    guide.channels = m.channels || [];
    guide.at = Date.now();
    guide.error = "";
    renderGuide();
  }
  function renderGuide() {
    const root = $("guide");
    $("guide-status").textContent = guide.channels ? "" : guide.error || "Loading the guide…";
    root.replaceChildren();
    if (!guide.channels) return;
    for (const c of guide.channels) {
      const item = { ref: c.ref, kind: "channel", title: c.name, sub: c.number + " " + c.name, now: true };
      const row = el("div", "ch");
      row.appendChild(art("square", c.ref, c.art, initials(c.name)));
      const meta = el("div", "meta");
      meta.appendChild(el("span", "num", c.number + "  " + c.name));
      meta.appendChild(el("b", null, c.now ? c.now.title : "No programme information"));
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
    settingsRows = m.rows || [];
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
      const isButton = r.kind === "button";
      const row = el(isButton ? "button" : "div", "set");
      if (isButton) row.type = "button";
      if (r.dot) row.appendChild(el("span", "dot " + r.dot));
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
        let value = phoneWords(r.value);
        if (r.id === "phone") value = "Tap to show the codes on the TV";
        row.appendChild(el("span", "value", value));
      }
      if (isButton) row.addEventListener("click", () => {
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
        const img = art("", shown.ref, true).querySelector("img");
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
  openTab(startTab);
})();
