# Phone App Stage 1 (Search, Show Page, Play, Actions) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** From the phone app, search, open a title's page, and play it or run its actions on the TV — the TV changes only on Play/actions.

**Architecture:** Title rules move out of the TV screens into UI-free `ShowActions`/`CardActions` (TV keeps using them). A headless `PhoneApp` answers phone requests (search, show, play, action) over the existing remote WebSocket using `CatalogueSearch`, `ShowData`, `Deletion`, and opaque refs (`PhoneRefs`) so no internals reach the phone. Artwork is proxied. The page becomes a small tabbed app (Search · Remote).

**Tech Stack:** .NET 9, Avalonia, `HttpListener` WebSocket, `System.Text.Json`, xUnit; vanilla JS/CSS embedded resources, no build step.

**Spec:** `docs/superpowers/specs/2026-12-07-phone-app-design.md` (stage 1 + "Calls made" + "Delete / discard")

## Global Constraints

- Phone browsing never changes the TV: no `Nav` calls, no `ctx.Toast`, no `Activate`/`OpenShow`/`OpenGuide` from phone paths. Only play/watch and actions change it.
- Play from the phone wakes the TV first (`TvLifecycle.HandleInput(RemoteInput.Other)`, as `PlayFromPhoneAsync`), then `PlayItem`/`PlayLive` on the UI thread.
- Never send stream URLs, provider item ids, Jellyfin/TMDB URLs or `HomeCard`/`CatalogueTitle` internals to the phone — only opaque refs and display text.
- The phone refuses delete/discard of what the TV is playing; after a phone delete/discard Baird calls `ctx.RaiseLibraryChanged()` (lists refresh), with no TV navigation or toast.
- Phone searches don't call `CatalogueSearch.Remember`.
- Paired tokens only for every new route; Play on Baird (`POST /phone/<t>`) unchanged; no new NuGet/npm packages; no JS build step.
- The remote's address `/phone/<token>/remote` becomes the app; it opens on the Search tab.

## Review Focus

1. **Expired ref** (Baird restarted, or LRU evicted while the page was open) → `done ok:false` with "That's out of date — search again", never an exception. → Task 3 `Unknown_ref_is_out_of_date`.
2. **Out-of-order search answers** (typing fast: answer for "ga" arrives after "gav") → the page shows only the latest request id's results. → Task 3 `Superseded_search_is_cancelled` + Task 6 harness check.
3. **Deleting what's playing** → refused with a message, TV untouched. → Task 3 `Delete_of_the_playing_title_is_refused`.
4. **Provider that never answers** → results still finish (`done:true`) after the 15 s provider timeout; pending list shrinks. → Task 3 `Search_finishes_when_a_provider_times_out`.
5. **Art for an unknown/expired ref or a failed fetch** → 404 quickly, page shows a placeholder, no TV impact. → Task 4 `Art_for_unknown_ref_is_404`.

---

### Task 1: `ShowActions` — the show page's rules, shared

**Files:**
- Create: `Baird/NewUi/Adapters/ShowActions.cs`
- Modify: `Baird/NewUi/Screens/ShowPage.cs:378-450` (`EpisodeCard`, `FilmCard`, `Buttons()` use it)
- Test: `Baird.Tests/NewUi/ShowActionsTests.cs`

**Interfaces:**
- Produces (namespace `Baird.NewUi.Adapters`):
  - `public enum TitleActionKind { Checking, Play, Requested, RequestSeasons, InLibrary, OnTv, Watchlist, Delete, Discard, NotAvailable }`
  - `public sealed record TitleAction(TitleActionKind Kind, string Label, bool Primary, HomeCard? Card = null, Episode? Episode = null, (Channel Channel, Programme Programme)? Air = null)`
  - `public static IReadOnlyList<TitleAction> ShowActions.For(ShowDetails d, bool checking, bool canRequest, bool inWatchlist, Deletion? deleter, (Channel, Programme)? onTv, DateTimeOffset now)` — exactly today's `Buttons()` rules and labels (Next episode label / "Resume" / "Play", "Requested · n%", "Request…", "In your library", "On TV …", "In watchlist"/"Watchlist", "Delete…", "Discard download…", "Not available", the checking label).
  - `public static HomeCard ShowActions.EpisodeCard(CatalogueTitle title, Episode e)` and `ShowActions.FilmCard(CatalogueTitle title, TitleSource b)` — moved verbatim from `ShowPage`.
- `ShowPage.Buttons()` becomes a mapping from `TitleAction` to its existing `ButtonDef` behaviours (toasts, `OpenRequest`, `ConfirmDelete`, …); the TV's visible behaviour is unchanged.

- [ ] **Step 1: Write failing tests** in `ShowActionsTests`: `Series_with_next_episode_plays_it_first`, `Film_with_resume_says_Resume`, `Requested_series_shows_percent`, `Missing_seasons_offer_Request_when_seerr_can`, `Jellyfin_film_offers_Delete_when_deleter_can`, `Download_in_progress_offers_Discard`, `Checking_hides_everything_else`, `Nothing_known_says_Not_available` — assert kinds, labels and `Primary` exactly as today's `Buttons()` produces them (read it at ShowPage.cs:396-450).
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter FullyQualifiedName~ShowActions` — fails to compile.
- [ ] **Step 3: Implement** `ShowActions`; switch `ShowPage` to it.
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — all pass (existing ShowPage/FilmPage/SearchAndShow tests guard the TV).
- [ ] **Step 5: Commit** `Show page rules live in ShowActions, ready for the phone`

---

### Task 2: `CardActions` — a single card's rules, shared

**Files:**
- Create: `Baird/NewUi/Adapters/CardActions.cs`
- Modify: `Baird/NewUi/Screens/PlaybackOverlays.cs:594-654` (`ItemActions` builds its items from it)
- Test: `Baird.Tests/NewUi/CardActionsTests.cs`

**Interfaces:**
- Produces:
  - `public enum CardActionKind { WatchNow, OpenProgramme, ChannelSchedule, Resume, PlayFromStart, Play, OpenPage, OpenSeries, Watchlist, Forget, Discard, Delete }`
  - `public sealed record CardAction(CardActionKind Kind, string Label)`
  - `public static IReadOnlyList<CardAction> CardActions.For(HomeCard card, bool inWatchlist, Deletion? deleter, bool fromUpNext)` — exactly today's `ItemActions` rules and labels.
- `ItemActions` maps each `CardAction` to its existing lambda; TV behaviour unchanged.

- [ ] **Step 1: Failing tests**: `Channel_card_offers_watch_programme_schedule`, `Resumable_episode_offers_Resume_and_Play_from_the_start`, `Playing_card_offers_no_Delete_Discard_or_Forget`, `Forget_only_from_up_next`, `Seerr_get_card_opens_the_page_to_request_it` — labels as today.
- [ ] **Step 2: Run** `--filter FullyQualifiedName~CardActions` — fails.
- [ ] **Step 3: Implement**; switch `ItemActions`.
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — all pass.
- [ ] **Step 5: Commit** `Item actions' rules live in CardActions, ready for the phone`

---

### Task 3: `PhoneApp` — search, show, play and actions for phones

**Files:**
- Create: `Baird/NewUi/Remote/PhoneRefs.cs`, `Baird/NewUi/Remote/PhoneApp.cs`, `Baird/NewUi/Remote/PhoneAppJson.cs`
- Modify: `Baird/Services/Remote/RemoteProtocol.cs` (new request records + parse), `Baird/Services/Remote/RemoteHub.cs` (route requests with a reply link)
- Test: `Baird.Tests/NewUi/PhoneAppTests.cs`, `Baird.Tests/Services/RemoteProtocolTests.cs`, `Baird.Tests/Services/RemoteHubTests.cs`

**Interfaces:**
- Consumes: Tasks 1–2; `CatalogueSearch.SearchAsync(query, channels, now, progress, ct)`; `ShowData.DetailsAsync(title, progress, ct)`, `ShowData.FromCard`, `RequestAsync(details, seasons)`, `ToggleWatchlistAsync`, `InWatchlist`, `CanRequest`; `Deletion.CanDelete/CanDiscard/DeleteAsync/DiscardAsync`.
- Produces:
  - Protocol (up), all `RemoteCommand` subtypes: `SearchRequest(int Id, string Query)` ← `{"t":"search","id":n,"q":"…"}` (q ≤ 200 chars); `ShowRequest(int Id, string Ref)` ← `{"t":"show","id":n,"ref":"…"}`; `PlayRequest(int Id, string Ref)` ← `{"t":"play","id":n,"ref":"…"}`; `ActionRequest(int Id, string Ref, string Action, bool Confirmed, IReadOnlyList<int>? Seasons)` ← `{"t":"action","id":n,"ref":"…","action":"…","confirmed":bool,"seasons":[…]|null}`.
  - `public interface IPhoneLink { void Send(string json); }` — `RemoteHub(Action<RemoteCommand> onCommand, Action<IPhoneLink, RemoteCommand>? onRequest = null)`: the four request types go to `onRequest` with the sending phone's link (pool thread); everything else as today. `Send` uses that phone's existing send lock.
  - `PhoneRefs`: `string Add(object target)` (16 random hex chars), `bool TryGet<T>(string id, out T target)`; bounded LRU of **2000**; thread-safe.
  - `public interface IPhonePlayer { Task PlayAsync(HomeCard card); Task WatchAsync(Channel channel); string? PlayingId { get; } void LibraryChanged(); Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode); }` (implemented in Task 5).
  - `public sealed class PhoneApp` — `PhoneApp(CatalogueSearch search, ShowData shows, Deletion? deleter, Func<IReadOnlyList<Channel>> channels, Func<DateTimeOffset> now, IPhonePlayer player, PhoneRefs refs)`; `Task HandleAsync(IPhoneLink link, RemoteCommand request)`.
  - Down messages (via `PhoneAppJson`):
    - `{"t":"results","id":n,"done":bool,"pending":[…],"top":Item|null,"titles":[Item],"channels":[Item],"onTv":[Item]}` streamed from `SearchAsync` progress, final with `done:true`. A newer `SearchRequest` from the same link cancels the older one.
    - `Item = {"ref","kind":"channel|film|series|episode|listing","title","sub","badge","progress":0..1|null,"art":bool,"now":bool}`.
    - `{"t":"show","id":n,"done":bool,"title","year","service","synopsis","art":bool,"actions":[Action],"seasons":[{"number","label","state","missing":bool,"episodes":[{"ref","number","label","sub","progress","watched","state","actions":[Action]}]}],"focus":episodeRef|null,"missingSeasons":[n]}`.
    - `Action = {"id","label","primary":bool,"enabled":bool,"confirm":bool}`; ids: `play`, `resume`, `playstart`, `watchlist`, `request`, `delete`, `discard`, `watch`; informational kinds (Checking, Requested, InLibrary, NotAvailable) have `enabled:false`; `OnTv`, `OpenProgramme`, `ChannelSchedule`, `OpenPage`, `OpenSeries`, `Forget` are **not sent** in stage 1.
    - `{"t":"done","id":n,"ok":bool,"message":"…","confirm":"…"|null}` — destructive action without `confirmed:true` → `ok:false`, `confirm:"Delete “X” from the server?"`.
  - Rules: tap targets — channel ref → `play` = `WatchAsync`; listing on now → `WatchAsync(channel)`, listing later → no actions; film/series/episode refs → `show`. Episode ref `show` → series page via `SeriesOfAsync` with `focus` = that episode; fallback one-episode page. `play` on a show ref = its primary Play/Resume/Next action. Delete/discard when `player.PlayingId` matches the card → `ok:false`, message "That's playing on the TV — stop it first." After a successful delete/discard → `player.LibraryChanged()`. Unknown ref → `ok:false`, "That's out of date — search again". Messages for watchlist/request come back in `done.message` (never `ctx.Toast`).

- [ ] **Step 1: Failing tests** (fakes for `IDataService`/`IJellyseerrService` exist in `Baird.Tests/Mocks` and the CatalogueSearch/ShowData tests — reuse them; a recording `IPhoneLink`; a fake `IPhonePlayer`):
  `Search_streams_results_then_done`, `Superseded_search_is_cancelled`, `Search_finishes_when_a_provider_times_out` (short timeout), `Results_carry_no_urls_or_item_ids` (serialized JSON contains no `http`, no provider item id), `Show_lists_actions_and_episodes`, `Episode_result_opens_its_series_focused`, `Play_film_plays_its_card`, `Play_channel_watches_it`, `Delete_asks_first`, `Delete_of_the_playing_title_is_refused`, `Delete_refreshes_the_tv_lists`, `Unknown_ref_is_out_of_date`; protocol parse tests for the four requests (and junk → null); hub test `Requests_reach_onRequest_with_a_reply_link`.
- [ ] **Step 2: Run** `--filter "FullyQualifiedName~PhoneApp|FullyQualifiedName~RemoteProtocol|FullyQualifiedName~RemoteHub"` — fails.
- [ ] **Step 3: Implement.** `PhoneApp` never touches Avalonia; all TV effects go through `IPhonePlayer`.
- [ ] **Step 4: Run** `dotnet test Baird.Tests`; `dotnet format --verify-no-changes` clean for touched files.
- [ ] **Step 5: Commit** `Phone app: search, show pages, play and actions over the remote connection`

---

### Task 4: Artwork through Baird

**Files:**
- Modify: `Baird/Services/Cast/CastApi.cs` (route), `Baird/NewUi/Controls/DiskImageStore.cs` only if a read helper is missing
- Create: `Baird/NewUi/Remote/PhoneArt.cs`
- Test: `Baird.Tests/Services/CastTests.cs`, `Baird.Tests/NewUi/PhoneArtTests.cs`

**Interfaces:**
- Consumes: `PhoneRefs` (Task 3): refs whose target has an image URL (HomeCard.ImageUrl, CatalogueTitle.ImageUrl, Episode.ImageUrl).
- Produces: `GET /phone/<t>/remote/art/<ref>` → image bytes. `PhoneArt(DiskImageStore store, Func<string, Task<byte[]?>> fetch, PhoneRefs refs)`; `Task<(byte[] Bytes, string ContentType)?> GetAsync(string ref)` — cache hit from `DiskImageStore.TryRead`, else fetch (10 s timeout), write to the store, return. Content type sniffed from magic bytes (JPEG/PNG/WebP), default `image/jpeg`. `CastApi` gets an optional `Func<string, Task<(byte[], string)?>> art` ctor parameter. Response `Cache-Control: max-age=86400`.
- Unpaired token → 403; unknown ref / fetch failure → 404.

- [ ] **Step 1: Failing tests**: `Art_from_cache`, `Art_fetched_and_cached_on_miss`, `Art_for_unknown_ref_is_404`, `Art_for_unpaired_token_is_403`, `Content_type_is_sniffed`.
- [ ] **Step 2: Run** — fails. **Step 3: Implement.** **Step 4: Run** `dotnet test Baird.Tests` — passes.
- [ ] **Step 5: Commit** `Phone app: artwork through Baird`

---

### Task 5: Wire the phone app into Baird

**Files:**
- Modify: `Baird/NewUi/NewShellView.cs` (~line 481 where `CastServer`/`RemoteHub` are built; `PlayFromPhoneAsync` ~line 501 for the wake pattern)
- Create: `Baird/NewUi/Remote/ShellPhonePlayer.cs` (`IPhonePlayer` over `NewUiContext` + `TvLifecycle`)
- Test: `Baird.Tests/NewUi/ShellPhonePlayerTests.cs`

**Interfaces:**
- Consumes: Tasks 3–4.
- `ShellPhonePlayer(NewUiContext ctx, Func<bool> wake, Action<Func<Task>> onUi)`: `PlayAsync` → on UI thread: `wake()`, then `ctx.PlayItem(card)` (episodes: set `ctx.Following` to the season's playable episode cards as `ShowPage` does); `WatchAsync` → `wake()` then `ctx.PlayLive(channel)`; `PlayingId` → `ctx.Playback.Current?.ItemId`; `LibraryChanged` → on UI thread `ctx.RaiseLibraryChanged()`; `SeriesOfAsync` → `ctx.SeriesOf`.
- `NewShellView`: build `PhoneRefs`, `PhoneApp`, `PhoneArt`; pass `onRequest: (link, r) => _ = phoneApp.HandleAsync(link, r)` to `RemoteHub`, `art` to `CastApi`. Wake = `_life.HandleInput(RemoteInput.Other)` (note: a wake that returns true still plays — Play is an explicit intent; differs from typing).

- [ ] **Step 1: Failing tests**: `Play_wakes_then_plays_on_the_ui_thread` (ordering via recorded calls), `Playing_an_episode_sets_following`, `Watch_plays_live`, `Library_changed_is_raised_on_the_ui_thread`, `Nothing_navigates_except_play` (a phone search + show never calls `Nav`).
- [ ] **Step 2: Run** — fails. **Step 3: Implement.** **Step 4: Run** `dotnet test Baird.Tests`; `dotnet build Baird` no new warnings.
- [ ] **Step 5: Commit** `Phone app wired into Baird`

---

### Task 6: The phone app page

**Files:**
- Modify: `Baird/Resources/phone-remote.html` (becomes the app shell)
- Create: `Baird/Resources/phone-app.js`, `Baird/Resources/phone-app.css` (embedded; served at `/phone/<t>/remote/app.js` and `/remote/app.css`, paired tokens only)
- Modify: `Baird/Baird.csproj`, `Baird/Services/Cast/CastApi.cs` (two static routes)
- Test: `Baird.Tests/Services/CastTests.cs`

**Interfaces:**
- Consumes: Task 3 messages; Task 4 art URLs (`art/<ref>`); existing remote protocol and `state.input`.
- Look: the approved mockups `.superpowers/brainstorm/655689-1796603396/content/rich-app.html` (Search screen, Show page) — dark theme `#0a0a0c`/`#f4f4f6`.
- Tabs at the bottom: **Search · Remote**; opens on Search. Remote tab = today's remote unchanged except: the separate echo strip is removed and the keyboard field **displays `state.input` text inside it** (still input-only: the shown text comes from the TV; typing still sends keys/text).
- Search tab: field (autocorrect/autocapitalize off), 350 ms debounce, sends `search` with an increasing id; renders only the latest id; groups Top · Channels · Shows & films · On TV; shows "Still searching …" while `pending` non-empty; empty state "Nothing found for “q”".
- Tap: channel / on-now listing → `play` (shows "Playing on the TV" briefly); film/series/episode → `show` → show page (back button returns to results with scroll kept).
- Show page: hero art + title/year/service, actions as buttons (primary first; disabled ones greyed), Request opens a season chooser when `missingSeasons` has >1 (all selected by default), confirm dialogs for `confirm` actions, `done.message` shown as a phone toast; seasons selector and episode rows (tap → `play` episode ref; "⋯" → that episode's actions); scroll to `focus`.
- Art: `<img src="art/<ref>" loading="lazy">` with a placeholder on error.

- [ ] **Step 1: Failing test** `App_page_has_tabs_and_search` (page contains `id="tab-search"`, `id="tab-remote"`, `id="search-field"`, `src="app.js"`), `App_js_and_css_served_to_paired_phones_only`.
- [ ] **Step 2: Run** — fails.
- [ ] **Step 3: Build the app.** Verify with a throwaway Playwright harness in /tmp (iPhone profile, mocked WebSocket): typing → debounced requests, out-of-order results ignored, tap paths send the right messages, show page renders actions/episodes/focus, confirm flow, Remote tab field shows `state.input`. Screenshots to the plan workspace.
- [ ] **Step 4: Run** `dotnet test Baird.Tests`; format clean.
- [ ] **Step 5: Commit** `Phone app page: Search and show pages, play on the TV`

---

### Task 7: On the Pi with the owner's phone

**Files:** none (fixes go to the owning task).

- [ ] Merge to main and release (owner asked for main-and-release); owner updates via Settings › Software update.
- [ ] Owner: search "gavin", open the show, play S2 E5; play a film; tap a channel; add/remove watchlist; request something; confirm delete prompt appears and is refused for the playing title.
- [ ] Check the TV never moves while browsing; `BAIRD_AV_LOG` shows no extra drops while the phone searches during live TV.
