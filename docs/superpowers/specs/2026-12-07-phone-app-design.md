# Baird on the phone: browse on the phone, play on the TV — design

2026-12-07 · approved by the owner; stage 1 is specified in detail, stages 2–5 are outlined
and will each get their own short design when reached.

## Why

The owner wants to choose what to watch entirely from the phone: search on the phone, look at a show, hit Play. Arrow
keys suit a physical remote, not a phone. Builds on the phone remote (v0.0.330) and input echo (v0.0.331).

## Goals

- A phone app (in the phone's browser / home-screen icon) with tabs **Home · Search · Guide · Remote**.
- Browsing happens **on the phone only**. The TV does not follow along; it changes **only when the owner taps Play**
  (or an action that by nature changes playback).
- Everything the TV offers for a title, including what the TV hides in hold-OK context menus, is offered on the phone as
  visible controls where appropriate (owner: "add the controls currently hidden in the context menus too, if appropriate").
- The phone shows the same rows, results, show pages and actions as the TV, because it is fed by the same code.

## Non-goals

- Mirroring the TV's screen or navigation. The TV's own Search/Show/Home screens are untouched by phone browsing.
- Settings, sign-ins, downloads management screens on the phone (the Remote tab's touchpad covers them).
- A native app; offline use; use away from Baird's network beyond what Tailscale already gives.

## Anti-goals

- Phone browsing moving, flashing or toasting anything on the TV.
- Phone and TV disagreeing about a title's actions, progress or availability.
- Secrets reaching the phone: stream URLs (Jellyfin `api_key`), raw provider URLs.
- Making the TV UI slower (frame drops) while a phone browses.

## Approaches considered

1. **Phone web app served by Baird + data over the existing phone connection** — *chosen*. Plain JS files embedded in
   Baird (no build step), like the current remote page; Baird answers the app's questions from the same adapters the TV
   uses (CatalogueSearch, ShowData, HomeData, the actions logic).
2. Same, with a JS framework (Preact/Svelte) and a Node build step — rejected for now: adds a toolchain to a .NET repo
   and its release pipeline; only pays off if the app grows well beyond these screens.
3. Server-rendered pages per screen — rejected: full page loads, still needs JS for now-playing, feels like a website.

## Stages (agreed order; each ships on its own)

1. **Search, show page, Play, title actions** (+ the Remote tab's typing shows inside its field). ← this document
2. Now playing: a strip above the tabs that opens a sheet with every playback control visible.
3. Home rows on the phone.
4. Guide on the phone — **now & next list** (owner picked list over mini grid): one row per channel (number, name,
   current programme, progress, next); tap → watch on TV; tap "next"/row detail → that channel's schedule.
5. Choosing a specific audio language from a list (today the TV can only step to the next track, mpv only).

## Stage 1 design

### What the owner sees

- The remote's address (`/phone/<token>/remote`, which owners have saved to the home screen) becomes the app. Bottom tabs
  in stage 1: **Search · Remote** (Home and Guide tabs arrive in stages 3 and 4). It opens on Search.
- **Remote tab**: today's remote unchanged, except the keyboard field **shows the TV's text inside the field** (the
  separate echo strip goes; the owner found two boxes confusing). The field still only sends keys/text; what it shows is
  the TV's text from `state.input`.
- **Search tab**: one search field (phone keyboard). Results appear on the phone as you type, grouped like the TV's
  (channels first, then titles; "Get it" titles marked). The TV's Search screen is not opened or changed.
- **Tap a result**:
  - channel → plays it on the TV (Watch now);
  - film / episode with a source → opens its **phone show page** (not instant play — a tap on a list must not change the TV);
  - series / not-yet-available title → opens its phone show page.
- **Phone show page** (mockup approved): artwork + title/year/service, a primary **▶ Play … on TV** button (Resume /
  Next episode / Play, as the TV's show page decides), then the title's actions as visible buttons, then seasons and
  episodes (each episode tappable → plays that episode on TV; progress shown). A not-yet-available title shows a
  **Request** button (Seerr), as the TV's show page does.
- **Actions** shown on the show page (visible, not behind a long-press) — the same set and rules as the TV's actions
  panel (`ItemActions`): Resume / Play from the start / Play, Add to / Remove from watchlist, Request, Discard this
  download…, Delete from the server…, and for channels Watch now / This channel's schedule. Destructive ones
  (discard, delete) ask for confirmation **on the phone**. Results ("Added to watchlist", "Requested") show **on the
  phone**, never as a TV toast.
- **Play** from the phone: wakes the TV / switches to Baird's input (as Play on Baird does), then plays — the only moment
  the TV changes.

### How it's built

- **One connection**: the existing WebSocket gains request/response messages with a request id. Search and show details
  stream partial results (both adapters already report progress), so the phone sees results arrive provider by
  provider.
  - up: `{"t":"search","id":n,"q":"…"}`, `{"t":"show","id":n,"ref":"…"}`, `{"t":"play","ref":"…"}`,
    `{"t":"action","id":n,"ref":"…","action":"…"}`
  - down: `{"t":"results","id":n,"done":bool,…}`, `{"t":"show","id":n,"done":bool,…}`, `{"t":"done","id":n,"ok":bool,"message":"…"}`
- **Opaque refs**: the phone never sees `HomeCard`/`CatalogueTitle`/`Episode` internals. Baird hands out short opaque
  refs (random ids) for every result, episode and channel it sends, keeps the real object server-side (bounded, e.g. last
  ~2,000 refs, LRU), and looks it up on play/show/action. Unknown/expired ref → `done` with ok=false and a message.
- **Artwork** through Baird: `GET /phone/<token>/art/<ref>` serves the image from `DiskImageStore` or fetches and caches
  it (Jellyfin art needs Baird's server). Paired tokens only.
- **Shared logic, not copies**:
  - search: `CatalogueSearch.SearchAsync` (no `Search.Remember` — phone searches don't enter the TV's recent list;
    builder may revisit).
  - show page: `ShowData.DetailsAsync` (+ `Next` for the primary button); `RequestAsync` for Request.
  - actions: extract the rules in `ItemActions` (PlaybackOverlays.cs) into a UI-free `TitleActions.For(card, ctx-ish
    services) → list of (id, label, kind)` + `Run(id)`, used by **both** the TV panel and the phone, so they cannot
    drift. TV-only effects (opening TV pages, TV confirmations, toasts) stay in the TV panel.
  - play: copy the Play-on-Baird pattern — wake via TV lifecycle, then `PlayItem` / `PlayLive` on the UI thread. Never
    `Activate`/`OpenShow` (they navigate the TV). Episode play builds its `HomeCard` the way the TV's show page does.
- **Threading**: adapters run off the UI thread; anything touching `Nav`, `Playback`, `PlayItem`, `PlayLive`, Home's
  up-next is marshalled to the UI thread.
- **Phone app files**: the single `phone-remote.html` grows into a small set of embedded files (HTML shell + a few JS/CSS
  files) served under `/phone/<token>/remote/…`; no build step.

### Constraints carried over

- Paired phones only; same port/server; Play on Baird endpoint untouched; plain HTTP; Forget phones closes connections.
- The phone keeps no copy of TV state it didn't receive; TV is the source of truth for playback and typed input.

## Calls made while writing this up (the owner can override)

- **Which action rules**: the phone show page mirrors the **TV show page** (`ShowPage.Buttons()`: Play/Resume/Next,
  watchlist, Request… with season choice and "Requested · n%", Discard, Delete) — it is a show page. Those rules are
  extracted into shared UI-free code that the **TV show page also uses from stage 1**, so the two cannot drift.
  Card-level rules (`ItemActions`) are shared the same way for episode rows (below).
- **Channels**: tapping a channel in results watches it (no channel page in stage 1). "This channel's schedule" and
  "Open ‘programme’" arrive with the phone guide in stage 4 — on the TV they open TV screens, which phone browsing must
  not do.
- **Episodes in search results**: open the **series page on the phone, scrolled to that episode**; if the series can't
  be found (`SeriesOf` fails), a one-episode page with Play and its actions.
- **Search groups**: Channels, Top result, Shows & films, and On TV. On TV lists programmes; one on now → tap watches
  the channel; one later → shown with its time, no action in stage 1 (reminders come with the guide, stage 4).
- **Episode rows**: tap = play/resume on TV; a "⋯" on the row shows the episode's own actions (the TV's hold-OK set:
  Play from the start, Discard…, Delete…). A missing episode's row offers Request for its season, as the TV does.

## Delete / discard from the phone (owner decided)

- The phone refuses to delete or discard what the TV is currently playing (the TV's own rule).
- After a phone delete/discard, the TV's lists (Home, search results, show page) refresh in the background so the TV
  doesn't offer what's gone — no navigation, no toast on the TV.
- If the TV is showing that title's page it stays there and reflects the change; it doesn't jump back.

## Left to the builder

- Exact message field names beyond those above; ref format; LRU size.
- Search debounce on the phone (phone typing is fast — something like 300–400 ms).
- Visual details within the approved mockups (`.superpowers/brainstorm/655689-1796603396/content/rich-app.html`).
- Whether a title's actions list is computed on show open or on demand.
