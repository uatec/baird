# Provider spaces on the phone remote — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The phone web remote gets an Apps row and six provider spaces (Netflix, Disney+, BBC iPlayer, ITVX, Channel 4, Prime Video) that look like each service's phone app, use the TV spaces' rows and rules, and play on the TV.

**Architecture:** Baird sends a space as data (skin + rows, streamed) over the phone's existing WebSocket; the phone app (plain JS) draws it with per-service CSS. Refs created inside a space carry the provider (`CatalogueTitle.PreferService`), so the existing show/hold/play/action paths apply the TV's inside-provider rules, which first move out of Avalonia screens into a shared adapter. Logos and fonts are served from a new token-gated route.

**Tech Stack:** C#/.NET 9, Avalonia 11.3 (headless xUnit `[AvaloniaFact]`), plain JS/CSS phone app embedded as resources, System.Text.Json writers (`PhoneAppJson`).

**Spec:** `docs/superpowers/specs/2026-12-10-phone-provider-spaces-design.md` (mockup: `docs/superpowers/specs/2026-12-10-phone-provider-spaces/mockup.html`)

## Global Constraints

- The phone never drives the TV's screen: opening/browsing a space must not call anything on `IPhonePlayer` or the TV's navigator. Only play, watch, and actions reach the TV.
- No sounds on the phone.
- The phone only ever sees display text, opaque refs (`PhoneRefs`), hex colours and Baird-relative asset URLs — never third-party/image URLs, stream URLs or provider ids.
- Every new HTTP route sits under `/phone/<token>/remote/…` and is gated by `_pairings.Accept(token)` like the others in `CastApi.HandleAsync`.
- Rows come only from `ProviderData` (its caches: 30 min fresh, 2 min retry); opening a space on the phone causes no Seerr calls the TV opening wouldn't.
- Inside a space: no Request/"get" badges or download status on tiles or episodes; Request appears only as a title-page/long-press option per the 2026-12-10 rule.
- Apps row: all six services, `Providers.All` order, first row on phone Home.
- Opening flourish ≈0.6–0.8 s, silent; skipped when the same service was opened on this phone within the last 60 s (sessionStorage).
- Plain JS/CSS in `Baird/Resources/phone-app.js` / `phone-app.css` / `phone-remote.html`; no framework, no build step. Phone widths 360–430 px portrait; safe-area insets as existing CSS.
- Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. `dotnet format --verify-no-changes` clean on touched C# files.
- Tests: `dotnet test Baird.Tests/Baird.Tests.csproj` (full suite green at each task's end; known timing flakes in `ProviderDataTests` must pass when re-run alone).

## Review Focus

1. A tile opened from a space whose title Baird can't play anywhere → the phone title page shows only "Request…" (or "Requested · x%"), never a dead Play. (Task 4 test `Phone_show_inside_a_space_with_nothing_to_play_offers_only_request`.)
2. A ref from a space used after the TV's ref cache evicted it (old phone tab) → `done` ok=false with `PhoneApp.OutOfDate`, the phone toasts and stays put. (Task 3 test `Space_scope_ref_that_expired_says_out_of_date`.)
3. Unknown provider key or asset name on the asset route, or a bad token → 404/403, never an exception or a file outside the whitelist. (Task 2 tests.)
4. Phone WebSocket drops while a space is loading → on reconnect the phone re-requests the space it's on, not Home. (Task 5 preview check, step "reconnect".)
5. Seerr down / a source timing out → the space still sends the rows it has and `done` ok=true; an empty space says "Nothing to show from <Name> right now" rather than spinning. (Task 3 test `Space_with_no_rows_finishes_with_an_empty_list`.)

---

## File Structure

- Create `Baird/NewUi/Adapters/ProviderActions.cs` — the inside-provider rules shared by TV and phone (title-page buttons, play labels, tile options).
- Modify `Baird/NewUi/Screens/ShowPage.cs`, `Baird/NewUi/Screens/PlaybackOverlays.cs` — call `ProviderActions` instead of their private copies.
- Create `Baird/NewUi/Remote/PhoneApp.Spaces.cs` — space request handling, skin JSON model, Apps row.
- Modify `Baird/NewUi/Remote/PhoneApp.cs`, `PhoneApp.Browse.cs`, `PhoneAppJson.cs` — provider-aware show/hold/search, new JSON writers.
- Modify `Baird/Services/Remote/RemoteProtocol.cs` — `SpaceRequest`, optional `Provider` on `SearchRequest`.
- Create `Baird/NewUi/Remote/PhoneProviderAssets.cs` — whitelist + bytes for logos/wordmarks/fonts.
- Modify `Baird/Services/Cast/CastApi.cs`, `Baird/NewUi/NewShellView.cs` — route and wiring.
- Modify `Baird/Resources/phone-app.js`, `phone-app.css`, `phone-remote.html` — Apps row, space view, six skins, title page skin, long-press, search inside.
- Create `tools/phone-preview/` — static preview harness (fake WebSocket + fixtures) for screenshots; `Baird.Tests/NewUi/PhoneSpaceFixtures.cs` writes fixtures (opt-in).
- Tests: `Baird.Tests/NewUi/ProviderActionsTests.cs`, `PhoneSpacesTests.cs`, `PhoneProviderAssetsTests.cs`; extend `PhoneAppTests.cs`.

---

### Task 1: Shared inside-provider rules (`ProviderActions`)

**Files:**
- Create: `Baird/NewUi/Adapters/ProviderActions.cs`
- Modify: `Baird/NewUi/Screens/ShowPage.cs` (`Inside(...)` ~714, `PlayLabel` ~688), `Baird/NewUi/Screens/PlaybackOverlays.cs` (`ItemActions.InsideOptions` ~686, `PlayOn`)
- Test: `Baird.Tests/NewUi/ProviderActionsTests.cs`

**Interfaces:**
- Produces:
  - `public static List<TitleAction> ProviderActions.Inside(IReadOnlyList<TitleAction> actions, CatalogueTitle t, Provider p, bool canRequest)` — moved verbatim from `ShowPage.Inside` (same behaviour, same "Not on {p.Name} right now" copy).
  - `public static string ProviderActions.PlayLabel(string label, string? service, Provider p)` — moved from ShowPage/ItemActions (`"… from your library"`, `"… on {service}"`).
  - `public enum TileOptionKind { Looking, PlayNext, PlaySource, MoreInfo, Watchlist, Request, Forget }`
  - `public sealed record TileOption(TileOptionKind Kind, string Label, Source? Source = null, NextEpisode? Next = null)` (use the existing types `InsideOptions` reads: the film `Source` and series `d.Next`; adjust type names to what the code uses).
  - `public static IReadOnlyList<TileOption> ProviderActions.TileOptions(HomeCard card, Provider p, ShowDetails? d, bool? inWatchlist, bool canRequest, bool fromUpNext)` — the decisions in today's `InsideOptions`, in the same order and labels: Looking ("Looking for where it plays…") when `d == null`; series → PlayNext; film → one PlaySource per source; "More info"; "Add to watchlist"/"Remove from watchlist" when `inWatchlist != null`; "Request…" when `canRequest && d != null && !ShowActions.Checking(d) && ShowActions.Requestable(d)`; "Forget this" when `fromUpNext && card.Badge != "playing"`.
- `ItemActions.InsideOptions` becomes a mapping of `TileOptions` to its existing `Action`s; `ShowPage` calls `ProviderActions.Inside`/`PlayLabel`.

- [ ] **Step 1: Write failing tests** in `ProviderActionsTests.cs`:
  - `Inside_with_nothing_to_play_and_requestable_is_request_only` → `Assert.Equal(new[]{"Request…"}, labels)` and it's Primary.
  - `Inside_with_play_puts_request_right_after_play` → labels `[ "Play", "Request…", … ]`.
  - `Inside_with_nothing_to_play_or_request_says_not_on_provider` → first label `"Not on Netflix right now"`.
  - `TileOptions_for_a_playable_film_lists_play_info_watchlist_request` → kinds `[PlaySource, MoreInfo, Watchlist, Request]`.
  - `TileOptions_before_details_is_looking` → `[Looking, MoreInfo, …]` with label "Looking for where it plays…" (match the existing constant).
  - `TileOptions_from_up_next_ends_with_forget` → last kind `Forget`.
  Build fixtures the way `ProviderShowTests.cs` does.
- [ ] **Step 2:** `dotnet test Baird.Tests/Baird.Tests.csproj --filter FullyQualifiedName~ProviderActionsTests` → FAIL (type missing).
- [ ] **Step 3:** Create `ProviderActions`, move the code, point `ShowPage` and `ItemActions` at it (delete their private copies).
- [ ] **Step 4:** Run `--filter "FullyQualifiedName~ProviderActionsTests|FullyQualifiedName~ProviderShowTests|FullyQualifiedName~ProviderPagesTests|FullyQualifiedName~ProviderHeroTests|FullyQualifiedName~FilmPageTests"` → all PASS; then full suite.
- [ ] **Step 5:** Commit `Provider rules: one place for a space's title buttons and tile options (TV now, phone next)`.

### Task 2: Provider assets for the phone (route + whitelist)

**Files:**
- Create: `Baird/NewUi/Remote/PhoneProviderAssets.cs`
- Modify: `Baird/Services/Cast/CastApi.cs` (new case beside `remote/art/`), `Baird/NewUi/NewShellView.cs` (wire), `Baird/Baird.csproj` only if assets must be embedded (prefer `AssetLoader.Open(avares://…)`).
- Test: `Baird.Tests/NewUi/PhoneProviderAssetsTests.cs`, extend the CastApi tests that cover `remote/art`.

**Interfaces:**
- Produces:
  - `public static (string Mime, byte[] Bytes)? PhoneProviderAssets.Read(string key, string name)` — `key` ∈ `Providers.All` keys; `name` ∈ `logo.png`, `wordmark.png` (only when `ProviderAssets.Wordmark(key)` exists), and the font files used by `ProviderAssets.TitleFont/BodyFont(key)` exposed as `title.ttf|title.otf`, `title-bold.ttf|…`, `body.ttf` (pick stable names; list them in the skin JSON of Task 3). Anything else → null.
  - `public static IReadOnlyList<(string Name, string Family, int Weight)> PhoneProviderAssets.Fonts(string key)` — what Task 3 puts in the skin (`[]` for ITVX/C4, which fall back to Instrument Sans: serve Instrument Sans for them as `body.ttf`).
  - CastApi: `GET remote/provider/<key>/<name>` → 200 with mime and `Cache-Control: max-age=604800`, else 404. Constructor gains `Func<string, string, (string Mime, byte[] Bytes)?>? providerAsset`.
- [ ] **Step 1: Failing tests:** `Logo_for_each_provider_is_a_png` (all six, bytes start with PNG magic `89 50 4E 47`); `Unknown_key_or_name_is_null` (`("hbo","logo.png")`, `("netflix","../Baird.dll")`, `("netflix","")`); `Netflix_fonts_are_listed_and_readable`; route tests: `Provider_asset_route_serves_with_token` (200, `image/png`), `Provider_asset_route_without_pairing_is_refused` (same status the art route gives), `Provider_asset_route_unknown_is_404`.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement; wire in `NewShellView` next to `PhoneArt`.
- [ ] **Step 4:** Run → PASS; full suite.
- [ ] **Step 5:** Commit `Phone: the services' logos and fonts, for paired phones only`.

### Task 3: Spaces on the wire (Apps row, space request, skin JSON)

**Files:**
- Create: `Baird/NewUi/Remote/PhoneApp.Spaces.cs`
- Modify: `Baird/Services/Remote/RemoteProtocol.cs` (`SpaceRequest`, parse `"space"`), `Baird/NewUi/Remote/PhoneApp.cs` (dispatch + `IdOf`), `PhoneApp.Browse.cs` (Apps row), `PhoneAppJson.cs` (writers), `PhoneBrowse` record (add `Func<Provider, ProviderScope?, CancellationToken, Action<IReadOnlyList<ProviderRow>>?, Task<IReadOnlyList<ProviderRow>>>? SpaceRows`), `NewShellView.cs` (wire `_ctx.Providers.RowsAsync`).
- Test: `Baird.Tests/NewUi/PhoneSpacesTests.cs`

**Interfaces:**
- Consumes: Task 2 `PhoneProviderAssets.Fonts`.
- Produces (wire format — Tasks 5–6 depend on it):
  - Request `{t:"space", id, key, scope?}` → `SpaceRequest(int Id, string Key, string? Scope)`. `scope` is one of `"series"|"films"|"watchlist"|"originals"|"live"|"categories"` (lower-case `MenuTarget` names, via `ProviderScope.For(target, p)`), or a ref of a brand tile / category pill (resolved through `PhoneRefs` to its `HomeCard` → `ProviderScope.Of(card)`), or absent for the space's home.
  - Home JSON gains `apps: [{key, name, logo}]` (`logo` = `"provider/<key>/logo.png"`, relative to `remote/`), all six in `Providers.All` order. The phone-side "Apps" exclusion stays for the TV's row; the phone gets `apps` instead.
  - Response messages, all `t:"space"`, same `id`, sent as rows arrive (from `progress`) then once with `done:true`:
    `{t:"space", id, done, key, skin?, hero?, rows:[{title, kind, items:[PhoneItem…]}] }`
    - `skin` (first message only): `{key, name, ground, groundEnd, radial, accent, hero:"fullBleed|banner|split|fullWidth", tiles:{radius, ring, progress, lift, glow}, menu:[{label, scope}], eyebrow, wordmark?: "provider/<key>/wordmark.png", logo, fonts:[{url, family, weight}]}` — colours as `#RRGGBB`/`#AARRGGBB`; `menu[].scope` as above (`null` for Home, `"search"` for Search).
    - `kind`: lower-case `ProviderRowKind` (`continueWatching|top10|trending|new|genre|brandTiles|liveChannels|categoryPills`); row `title` = the skin's `RowNames` name, rows in `RowOrder`.
    - `hero`: up to 5 `PhoneItem`s chosen by the TV's `Featured()` rule (first titles of the trending row, else of the first row with titles); 1 used by all but Disney+'s banner.
    - Items: `HomeItem(...)` but each title's ref is a `TitleRef` whose `Title` has `PreferService = p.Service` (`.Preferring()`), `Badge "get"` removed; brand tiles and category pills get refs to their `HomeCard`s with kind `"brand"`/`"category"`.
  - `PhoneApp.OutOfDate` `done` when a scope ref is unknown.
- [ ] **Step 1: Failing tests** (fake `SpaceRows` returning canned `ProviderRow`s, a fake link capturing JSON):
  - `Home_lists_the_six_apps_in_order` → keys `["netflix","disney","iplayer","itvx","channel4","prime"]`.
  - `Space_sends_skin_first_then_rows_then_done` → first message has `skin.key=="netflix"`, `skin.accent=="#E50914"`, menu labels equal `ProviderSkins.For(netflix).Menu` labels; last has `done:true`.
  - `Space_rows_use_the_skins_names_and_order`.
  - `Space_items_carry_the_provider_and_no_get_badge` → resolving an item's ref gives `TitleRef` with `Title.PreferService == "Netflix"` (the provider's `Service`); no item has `badge:"get"`.
  - `Space_scope_menu_word_asks_for_that_scope` → fake records `ProviderScope.For(MenuTarget.Films, p)`.
  - `Space_scope_brand_ref_asks_for_the_brand` (Disney).
  - `Space_scope_ref_that_expired_says_out_of_date` → `done ok=false` message `PhoneApp.OutOfDate`.
  - `Space_with_no_rows_finishes_with_an_empty_list` → `done:true`, `rows:[]`.
  - `Unknown_space_key_fails_politely` → `done ok=false`.
  - `Opening_a_space_never_touches_the_tv` → fake `IPhonePlayer` records no calls.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement. **Step 4:** Run → PASS; full suite.
- [ ] **Step 5:** Commit `Phone: Apps on Home and a service's space as data (skin, rows as they come)`.

### Task 4: Title page, long-press, play and search inside a space (server)

**Files:**
- Modify: `Baird/NewUi/Remote/PhoneApp.cs` (`ShowAsync` ~200, actions ~292, `PlayAsync`, `ActAsync`), `PhoneApp.Browse.cs` (`HoldAsync` ~125), `PhoneAppJson.cs` (`PhoneShow` gains `string? Provider` = provider key), `RemoteProtocol.cs` (`SearchRequest(int Id, string Query, string? Provider = null)`).
- Test: extend `Baird.Tests/NewUi/PhoneAppTests.cs`

**Interfaces:**
- Consumes: Task 1 `ProviderActions.Inside`, `ProviderActions.TileOptions`; Task 3 refs with `PreferService`.
- Produces:
  - Show JSON gains `provider: "<key>"|null`; when the title's `PreferService` maps to a provider (`Providers.ForService`), actions = `ProviderActions.Inside(ShowActions.For(...), t, p, canRequest && !Checking && Requestable)`; episode/season items drop Requested/download badges; "More like this" items carry the same `PreferService`.
  - Hold on a ref with a provider → `PhoneHold` from `TileOptions` with wire ids: `play` (PlayNext), `from:<i>` (PlaySource i), `info`, `watchlist`, `request`, `forget`; Looking is sent first then a second `hold` message once details load (same id) — the phone replaces the sheet.
  - Play/`from:<i>`/`request`/`watchlist`/`forget` go through the existing `ActAsync` paths; play prefers the provider's copy because the title is `.Preferring()`.
  - Search with `provider` → results through `SearchScreen.Inside(r, service)` logic (move it to `CatalogueSearch` or call it; don't duplicate).
- [ ] **Step 1: Failing tests:**
  - `Phone_show_inside_a_space_with_nothing_to_play_offers_only_request` → action ids `["request"]`.
  - `Phone_show_inside_a_space_plays_first_and_offers_request` → ids start `["play","request"]` (or `resume`), Play label without "on Netflix" when Netflix plays it, `"Play from your library"` when only Jellyfin does.
  - `Phone_show_inside_a_space_hides_download_badges`.
  - `Phone_hold_inside_a_space_lists_tile_options` → ids `["from:0","info","watchlist","request"]` for a playable requestable film.
  - `Phone_play_inside_a_space_prefers_the_providers_copy` → fake player receives the Netflix source card.
  - `Phone_search_inside_a_space_keeps_only_its_titles` → no live/TV/Seerr-only results.
  - Existing phone tests unchanged (outside a space nothing changes).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS; full suite.
- [ ] **Step 5:** Commit `Phone: a title opened in a space follows the space's rules (Play there first, Request as the alternative)`.

### Task 5: Phone app — Apps row, space view, Netflix and Disney+

**Files:**
- Modify: `Baird/Resources/phone-app.js`, `phone-app.css`, `phone-remote.html`
- Create: `tools/phone-preview/index.html`, `tools/phone-preview/fake-ws.js`, `Baird.Tests/NewUi/PhoneSpaceFixtures.cs` (opt-in: when env `BAIRD_PHONE_FIXTURES=<dir>` is set, writes `home.json`, `space-<key>.json` ×6, `show-netflix.json`, `hold-netflix.json` from canned data through the real `PhoneApp`/`PhoneAppJson`; otherwise returns at once).

**Interfaces:**
- Consumes: Task 3 wire format; Task 2 asset URLs.
- Produces (JS, used by Task 6):
  - `openSpace(key, scope?)` pushes a space entry onto the Home tab's page stack; `goBack()` pops (title page → space sub-page → space → Home). Tapping Home tab while in a space → Home top.
  - `applySkin(skin)` sets CSS vars `--sp-ground`, `--sp-ground-end`, `--sp-accent`, `--sp-ring`, `--sp-progress`, `--sp-radius` and class `sp-<key>` on the space root; injects `@font-face` from `skin.fonts` once per key.
  - Renderers keyed by row kind: `rowRenderers[kind](row, skin)`; hero renderers keyed by `skin.hero`.
  - `spaceFlourish(skin)` — logo scale 0.85→1 + fade on `skin.ground`, 700 ms, then content fades up; skipped when `sessionStorage["sp-open-"+key]` is < 60 s old.
  - On reconnect (`connect()` re-open), if the visible entry is a space, re-send its `space` request.
- Looks (match the mockup): Netflix — black, wordmark + back + search bar, pill menu, tall hero card (Play / + My List), poster rows with red progress, Top 10 with outlined numbers. Disney+ — navy radial ground, centred wordmark, banner with dots that swipe and auto-advance every 6 s through `hero` items, brand tile grid (3 columns), 16:9 rounded rows, Disney+ bottom menu bar above Baird's tabs.
- Menu words: tap → `openSpace(key, item.scope)` (a stack entry); `"search"` → space search page (Task 6).
- [ ] **Step 1:** Write `PhoneSpaceFixtures` and run `BAIRD_PHONE_FIXTURES=/tmp/phone-fixtures dotnet test --filter FullyQualifiedName~PhoneSpaceFixtures` → JSON files exist.
- [ ] **Step 2:** Build the preview harness: `index.html` loads `../../Baird/Resources/phone-remote.html`'s body/CSS/JS with `fake-ws.js` replacing `WebSocket` (answers requests from the fixture dir, serves `art/*` as grey placeholders and `provider/*` from `Baird/Assets`), at 390×844.
- [ ] **Step 3:** Implement the JS/CSS above.
- [ ] **Step 4:** Verify: headless Chromium screenshots of Home, Netflix space, Disney+ space (`chromium --headless=new --window-size=390,844 --screenshot=… http://localhost:<port>/tools/phone-preview/?screen=…`), compare against the mockup by eye; also: reconnect check (fake-ws drops and reconnects while on Netflix → space re-requested, still on Netflix); Back stack check (title → space → Home). Existing phone tests (`PhoneAppTests`, `PhoneBrowseTests`) still pass.
- [ ] **Step 5:** Commit `Phone: Apps on Home; Netflix and Disney+ spaces in their own look`.

### Task 6: Phone app — the other four, title page skin, long-press, search inside

**Files:**
- Modify: `Baird/Resources/phone-app.js`, `phone-app.css`

**Interfaces:**
- Consumes: Task 5 `openSpace`, `applySkin`, `rowRenderers`, hero renderers; Task 4 show `provider` field and hold messages.
- Looks (each following its TV skin and its own phone app; colours from `skin`):
  - iPlayer: #0D0D0D / pink #FF4C98, split hero adapted to phone (picture above, pink "NEW SERIES" label, pink Play), category pills that swap the rows below (scope ref), BBC channels row.
  - ITVX: #0A0A17 / #DEEB52, full-bleed hero with "BOX SET" label and "▶ Watch now", Live now row (channel progress).
  - Channel 4: black / #AAFF89, full-width hero, square green Play, big box-set tiles.
  - Prime Video: #0F171E / #1A98FF, full-bleed hero with "prime ✓ Included with Prime", Top 10 blue numbers.
  - Menu placement: pills for iPlayer/ITVX/C4, a top text menu for Prime (as its app), builder's call within those.
- Title page: when `show.provider` is set, the page takes the space's skin (fonts, colours, Play style as the mockup's Netflix page) and its back label is the service name; More like this opens inside the space.
- Long-press a tile in a space → `hold` request (existing), sheet shows the server's options; a second `hold` message with the same id replaces the sheet's content.
- Search inside a space: `{t:"search", query, provider:key}`; results page in the skin.
- Hero buttons work: Play → `play` action on the hero item; More info → open title page; + My List / Watchlist → `watchlist` action; channel hero: Play only.
- [ ] **Step 1:** Extend fixtures (`space-*.json` already) with `show-prime-request-only.json`, `search-netflix.json`.
- [ ] **Step 2:** Implement.
- [ ] **Step 3:** Verify with the preview harness: screenshots of all six spaces + Netflix title page + Prime request-only title page + a long-press sheet + Netflix search; every pill/menu word/dot produces a request or navigation (click each in the preview; fake-ws logs requests — no element without a handler).
- [ ] **Step 4:** Commit `Phone: iPlayer, ITVX, Channel 4 and Prime spaces; title pages, long-press and search inside a space`.
- [ ] **Step 5 (owner checkpoint):** put the screenshots of all six spaces + title pages in the brainstorm companion (or `docs/superpowers/specs/2026-12-10-phone-provider-spaces/shots/`) for the owner's look before merge.
