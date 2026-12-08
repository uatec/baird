"use strict";
// The phone app: Search (results, show pages, play on the TV) and Remote, over one WebSocket to Baird. Everything the TV sends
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
    }
  }

  // ---- Tabs ---------------------------------------------------------------------------------------------------------
  function openTab(name) {
    const remote = name === "remote";
    if (!remote && !$("remote-view").hidden) { letGo(true); $("kb").blur(); } // nothing stays held on a tab you can't see
    if (remote) $("search-field").blur();
    $("toast").hidden = true; // about the other tab
    $("search-view").hidden = remote;
    $("remote-view").hidden = !remote;
    $("tab-search").classList.toggle("on", !remote);
    $("tab-remote").classList.toggle("on", remote);
  }
  $("tab-search").addEventListener("click", () => openTab("search"));
  $("tab-remote").addEventListener("click", () => openTab("remote"));

  // ---- Requests (search, show, play, action) ------------------------------------------------------------------------
  // Each carries an id; Baird's answers carry it back. Only the latest search and the open page's latest show are shown.
  let nextId = 1;
  /** What each request was, for its "done": { kind: "search"|"show"|"play"|"action", msg, label, pageRef, playing }. */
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
      renderPage();
      return;
    }
    if (m.confirm) { confirmAction(m.confirm, info); return; }
    if (m.message) toast(m.message);
    // An action changes what the page offers (watchlist, requested, deleted): read the page again. Playing changes nothing here.
    if (m.ok && info.kind === "action" && !info.playing && page && page.show && info.pageRef === page.show.ref) loadPage(page.show.ref);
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
    clearTimeout(search.timer);
    search.timer = setTimeout(() => runSearch(false), DEBOUNCE_MS);
  });
  field.addEventListener("keydown", e => {
    if (e.key !== "Enter" || e.isComposing) return;
    e.preventDefault();
    clearTimeout(search.timer);
    runSearch(false);
    field.blur(); // put the keyboard away to see the results
  });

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

  /** The results so far, grouped as the TV groups them: Top · Channels · Shows & films · On TV. */
  function renderResults() {
    const list = $("results");
    list.replaceChildren();
    searchStatus();
    const r = search.results;
    if (!r || !search.query) return;
    const groups = [["Top", r.top ? [r.top] : []], ["Channels", r.channels || []], ["Shows & films", r.titles || []], ["On TV", r.onTv || []]];
    let any = false;
    for (const [name, items] of groups) {
      if (!items.length) continue;
      any = true;
      list.appendChild(el("div", "group", name));
      for (const item of items) list.appendChild(resultRow(item));
    }
    if (!any && r.done && r.id === search.id) list.appendChild(el("p", "empty", "Nothing found for “" + search.query + "”"));
  }

  function resultRow(item) {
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
      if (watchable) { if (item.now) playOnTv(item.ref); }
      else openPage(item);
    });
    return row;
  }

  function playOnTv(ref) {
    if (request({ t: "play", ref: ref }, { kind: "play" })) toast("Playing on the TV");
  }

  // ---- Show page ----------------------------------------------------------------------------------------------------
  /**
   * The open page: the ref tapped and its title (until the page arrives), the request answering it (id), the latest page
   * Baird sent (show), whether that's final, a failure, the season on screen and whether it has scrolled to its focus.
   */
  let page = null, resultsScroll = 0, backPending = false;

  function openPage(item) {
    resultsScroll = resultsPane.scrollTop;
    page = { tapped: item.ref, title: item.title, id: 0, show: null, done: false, error: "", season: null, focused: false };
    resultsPane.hidden = true;
    showPane.hidden = false;
    showPane.scrollTop = 0;
    // A history entry for the page, so the browser's own back (iOS edge swipe, Android back) returns to the results.
    // (When our own back is still on its way, the entry is pushed once it lands, or that back would pop this page's entry.)
    if (!backPending) history.pushState({ bairdShow: true }, "");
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

  /** Back to the results as they were (results and scroll kept). */
  function closePage() {
    page = null;
    closeSheet();
    showPane.hidden = true;
    showPane.style.transition = showPane.style.transform = "";
    $("show").replaceChildren();
    resultsPane.hidden = false;
    resultsPane.scrollTop = resultsScroll;
  }

  /**
   * The back button and the swipe. The page closes at once (so a second back or swipe finds no page and can't leave the app),
   * then its history entry is dropped so the browser's back stays in step.
   */
  function goBack() {
    if (!page) return;
    closePage();
    if (history.state && history.state.bairdShow) { backPending = true; history.back(); } // history.back() is asynchronous
  }
  // A page entry left from before a reload has no page behind it.
  if (history.state && history.state.bairdShow) history.replaceState(null, "");
  $("back").addEventListener("click", goBack);
  window.addEventListener("popstate", () => {
    if (backPending) {
      backPending = false;
      if (page) history.pushState({ bairdShow: true }, ""); // a page opened while our back was on its way
    } else if (page) closePage();
  });

  // Swipe right on the show page = back. Not from the screen's left edge (the browser's own back swipe, which arrives as
  // popstate: both would go back twice and leave the app), not in a row that scrolls sideways (the season chips), not with a
  // sheet open. The page follows the finger a little and springs back when the swipe is cancelled.
  const SwipeBack = { minDx: 80, maxMs: 600, edge: 24, follow: 0.35, maxFollow: 70 };
  let swipe = null;

  function scrollsSideways(node) {
    for (; node && node !== showPane; node = node.parentElement) {
      const ox = getComputedStyle(node).overflowX;
      if ((ox === "auto" || ox === "scroll") && node.scrollWidth > node.clientWidth) return true;
    }
    return false;
  }

  function springBack() {
    if (!showPane.style.transform) return;
    showPane.style.transition = "transform .18s ease-out";
    showPane.style.transform = "";
  }

  showPane.addEventListener("touchstart", e => {
    swipe = null;
    if (!page || e.touches.length !== 1 || !$("sheet").hidden) return;
    const t = e.touches[0];
    if (t.clientX < SwipeBack.edge || e.target.closest(".seasons") || scrollsSideways(e.target)) return;
    swipe = { x: t.clientX, y: t.clientY, at: performance.now(), following: false };
  }, { passive: true });

  showPane.addEventListener("touchmove", e => {
    if (!swipe) return;
    if (e.touches.length !== 1) { swipe = null; springBack(); return; }
    const dx = e.touches[0].clientX - swipe.x, dy = e.touches[0].clientY - swipe.y;
    if (!swipe.following) {
      if (Math.abs(dy) > 10 && Math.abs(dy) >= 0.5 * Math.abs(dx)) { swipe = null; return; } // a scroll: not ours
      if (dx > 10 && Math.abs(dy) < 0.5 * dx) swipe.following = true;
      else return;
    }
    showPane.style.transition = "none";
    showPane.style.transform = "translateX(" + Math.min(Math.max(0, dx) * SwipeBack.follow, SwipeBack.maxFollow) + "px)";
  }, { passive: true });

  showPane.addEventListener("touchend", e => {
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

  showPane.addEventListener("touchcancel", () => { swipe = null; springBack(); });

  function onShow(m) {
    if (m.done) requests.delete(m.id);
    if (!page || m.id !== page.id) return;
    page.show = m;
    page.done = !!m.done;
    page.error = "";
    renderPage();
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
      if (id && playing) toast("Playing on the TV");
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
          if (x.pending && page.done) loadSeason(s.ref, x.number);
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
    const pic = art("wide", e.ref, true, String(e.number));
    const bar = progressBar(e.watched ? 1 : e.progress);
    if (bar) pic.appendChild(bar);
    if (e.watched) pic.appendChild(el("span", "watched", "✓"));
    row.appendChild(pic);
    const meta = el("div", "meta");
    meta.appendChild(el("b", null, e.number + " · " + String(e.label || "").replace(/^\d+\.\s*/, "")));
    const sub = [e.sub, e.watched ? "Watched" : null, STATE_WORDS[e.state]].filter(Boolean).join(" · ");
    if (sub) meta.appendChild(el("span", null, sub));
    row.appendChild(meta);
    if (canPlay) row.addEventListener("click", () => playOnTv(e.ref));
    if (e.actions && e.actions.length) {
      const more = el("button", "more", "⋯");
      more.type = "button";
      more.setAttribute("aria-label", "More for episode " + e.number);
      more.addEventListener("click", ev => {
        ev.stopPropagation();
        openSheet(el("h2", null, e.number + " · " + (e.label || "")), ...e.actions.map(a => actionButton(a, e.ref, s, false)),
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
  const REPEATS = new Set(["voldown", "volup", "chdown", "chup"]), REPEAT_DELAY_MS = 400, REPEAT_MS = 150;
  function stopRepeat(b) { clearTimeout(b._repeatDelay); clearInterval(b._repeat); }
  document.querySelectorAll("button[data-key]").forEach(b => {
    const name = b.dataset.key;
    b.addEventListener("pointerdown", e => {
      e.preventDefault();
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

  $("mode").addEventListener("click", () => {
    const digits = $("digits").hidden;
    resetGesture();
    $("digits").hidden = !digits;
    $("touchpad").hidden = digits;
    $("mode").textContent = digits ? "Pad" : "123";
    $("mode").setAttribute("aria-label", digits ? "Touchpad" : "Number keys");
  });

  // ---- What the TV holds, inside the keyboard field -----------------------------------------------------------------
  // Shows exactly what Baird says it holds (state.input); the page keeps no copy and never edits it. Drawn over the field
  // (the field itself only sends), scrolled to the end so the caret side is always visible; else a prompt.
  const kbtext = $("kbtext");
  let input = null;
  function showInput(next) {
    input = next || null;
    kbtext.replaceChildren();
    kbtext.classList.toggle("tv", !!input);
    if (!input) {
      kbtext.textContent = document.activeElement === $("kb") ? "Typing on the TV…" : "Type to search…";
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

  // ---- Scrub bar ----------------------------------------------------------------------------------------------------
  const scrub = $("scrub"), track = $("track");
  let bar = null, drag = null; // drag: { id, fraction }

  function place(fraction) {
    const pct = (Math.min(Math.max(fraction, 0), 1) * 100) + "%";
    $("fill").style.width = pct;
    $("knob").style.left = pct;
    $("target").style.left = pct;
  }

  const pad2 = n => String(n).padStart(2, "0");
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
    $("target").textContent = targetLabel(drag.fraction);
  }

  scrub.addEventListener("pointerdown", e => {
    if (drag || !bar) return;
    e.preventDefault();
    try { scrub.setPointerCapture(e.pointerId); } catch (_) {}
    drag = { id: e.pointerId, fraction: bar.fraction };
    scrub.classList.add("dragging");
    $("target").hidden = false;
    dragTo(e);
  });
  scrub.addEventListener("pointermove", e => { if (drag && e.pointerId === drag.id) dragTo(e); });
  function endDrag(e, seek) {
    if (!drag || e.pointerId !== drag.id) return;
    const fraction = drag.fraction;
    drag = null;
    scrub.classList.remove("dragging");
    $("target").hidden = true;
    if (seek) send({ t: "seek", fraction: fraction });
    else if (bar) place(bar.fraction);
  }
  /** Drop a drag without seeking (the page was hidden mid-drag). */
  function cancelDrag() {
    if (drag) endDrag({ pointerId: drag.id }, false);
  }
  scrub.addEventListener("pointerup", e => endDrag(e, true));
  scrub.addEventListener("pointercancel", e => endDrag(e, false));

  // ---- State from Baird ---------------------------------------------------------------------------------------------
  function remoteState(m) {
    showInput(m.input);
    const title = $("title");
    title.textContent = m.title || "Nothing playing";
    title.classList.toggle("none", !m.title);
    $("subtitle").textContent = m.subtitle || "";
    bar = m.bar || null;
    $("playpause").textContent = !bar ? "⏯" : m.paused ? "▶" : "❚❚";
    scrub.hidden = !bar;
    if (!bar) { drag = null; scrub.classList.remove("dragging"); $("target").hidden = true; return; }
    $("left").textContent = bar.left || "";
    $("mid").textContent = bar.mid || "";
    $("right").textContent = bar.right || "";
    if (!drag) place(bar.fraction); // never yank the knob from under the finger
  }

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
  keepField();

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

  connect();
})();
