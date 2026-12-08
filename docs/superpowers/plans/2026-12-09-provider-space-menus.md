# Provider Space Menus Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The provider spaces' hero buttons and menu words become real, focusable controls; words with nothing behind them are removed.

**Architecture:** `ProviderPage` gains two focus zones above `RowBrowser`'s rows (hero buttons, menu). Menu destinations are scoped provider pages (`ProviderScope` grows kinds for series/films-only, watchlist, live, categories, originals) plus a service-filtered `SearchScreen` opened as a page.

**Tech Stack:** C# / .NET 9, Avalonia, xUnit (`[Fact]`, `[AvaloniaFact]`).

**Spec:** `docs/superpowers/specs/2026-12-09-provider-space-menus-design.md` (follows `2026-12-08-provider-spaces-design.md`).

## Global Constraints

- Menus (exact words, in order; removed words absent):
  - netflix: Home, TV Shows, Films, My List
  - disney: HOME, SEARCH, WATCHLIST, ORIGINALS, MOVIES, SERIES
  - itvx: Home, Live, Categories, Box sets, My ITVX
  - channel4: Home, Box sets, Categories, Live
  - prime: Home, Films, TV shows
  - iplayer: none (its category pills are its menu)
- Focus: ▴ from the first row → hero buttons (if any) → menu; ▾ reverses; ◂ ▸ move along; Back from buttons/menu → first row; Back again leaves the space.
- Inside a provider, phase-1/2 rules stand (provider's copy first; no Seerr request/download/library features). Back is a stack. Home unchanged.
- Pi 5: no hero rebuild on ▴/▾ (restyle focus only).
- Code: locate by symbol; `dotnet format` before each commit (pre-existing xUnit1031 warning is not ours); never broad `pkill`. Known order-dependent flakes: WarmerTests, IntroTests disc, ProviderShowTests.Inside_netflix_a_library_film_offers_no_delete….

## Review Focus

1. **▴ over a brand tile / category pill** (no hero buttons) → straight to the menu (test in Task 2).
2. **Watchlist page with nothing from that service** → "Nothing in My List yet" (with the word's own name), not a blank page (test in Task 1).
3. **Back from a menu page** → the space with the same menu word lit; Back again → first row (test in Task 3).
4. **"+ Add" on a title already in the watchlist** → label "✓ Added" and pressing it removes it (test in Task 2).
5. **Search inside Disney+** → only Disney+ results; a title on Disney+ and Jellyfin still appears (test in Task 3).

---

### Task 1: Menu data — items, scopes and rows

**Files:**
- Modify: `Baird/NewUi/Theme/ProviderSkins.cs` (replace `MenuWords` with `Menu`)
- Modify: `Baird/NewUi/Adapters/ProviderData.cs` (`ProviderScope` kinds; scoped rows for them)
- Modify: `Baird/NewUi/Adapters/HomeData.cs` only if a watchlist helper is needed
- Test: `Baird.Tests/NewUi/ProviderSkinsTests.cs`, `Baird.Tests/NewUi/ProviderDataTests.cs`

**Interfaces:**
- Produces (namespace `Baird.NewUi.Theme`):
  - `public enum MenuTarget { Home, Series, Films, Watchlist, Originals, Live, Categories, Search }`
  - `public sealed record MenuItem(string Label, MenuTarget Target);`
  - `ProviderSkin.Menu` : `IReadOnlyList<MenuItem>` (replaces `MenuWords`; header drawing reads labels from it). Values per Global Constraints: netflix Home/Series("TV Shows")/Films/Watchlist("My List"); disney Home/Search/Watchlist/Originals/Films("MOVIES")/Series; itvx Home/Live/Categories/Series("Box sets")/Watchlist("My ITVX"); channel4 Home/Series("Box sets")/Categories/Live; prime Home/Films/Series("TV shows"); iplayer empty.
- Produces (namespace `Baird.NewUi.Adapters`):
  - `public static ProviderScope ProviderScope.For(MenuTarget target, Provider p)` — Series → `MediaType = "tv"`; Films → `"movie"`; Originals → `TvCompany` = the provider's originals network (disney: Disney+ network, verify 2739 on the owner's Seerr read-only from the Pi as in phase 2; others: none → not offered); Watchlist/Live/Categories → a scope with `Kind` set. Key strings `menu:<target>`.
  - `ProviderScope` gains `public MenuTarget? Kind { get; init; }`.
  - `ProviderData.RowsAsync(p, scope, …)` answers: Series/Films → that media type's Trending, New and genre rows; Originals → "Originals" row(s) (provider + network); Live → the provider's LiveChannels row; Categories → the category pills row (same pills as iPlayer's `CategoryPillsSource`, now for any provider whose menu has Categories) followed by Featured rows; Watchlist → one row "<label>" of the Baird watchlist (`HomeData.WatchlistAsync`) filtered by `Providers.ForSource(card.Source) == p` (not cached — it changes).
  - Empty scoped page message: `$"Nothing in {label} yet"` (Task 3 shows it; this task makes rows empty when empty).

- [ ] **Step 1: Failing tests**

```csharp
[Fact] void Menus_match_the_owner_table()            // labels per skin exactly as Global Constraints; iplayer empty
[Fact] void Removed_words_are_gone()                  // channel4 has no "Coming soon"; prime has no "Live TV"/"Subscriptions"
[Fact] async Task Series_scope_asks_only_for_tv()      // fake Seerr records mediaType "tv" only
[Fact] async Task Watchlist_scope_lists_only_that_services_titles() // watchlist with a Netflix and a Jellyfin item → Netflix page has only the Netflix one
[Fact] async Task Empty_watchlist_scope_has_no_rows()  // Review Focus 2 (data side)
[Fact] async Task Live_scope_gives_the_live_row()
[Fact] async Task Categories_scope_starts_with_the_pills_for_itvx()
```

- [ ] **Step 2:** Run `--filter "ProviderSkinsTests|ProviderDataTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run (+ `ProviderPagesTests`) → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: menu items and the pages behind them"`

---

### Task 2: Focusable hero buttons and menu

**Files:**
- Modify: `Baird/NewUi/Screens/ProviderHero.cs` (buttons become identifiable/focusable visuals; no rebuild to restyle)
- Modify: `Baird/NewUi/Screens/ProviderPage.cs` (focus zones Rows / Buttons / Menu; key handling; header menu as focusable items)
- Test: `Baird.Tests/NewUi/ProviderPagesTests.cs`

**Interfaces:**
- Consumes: `ProviderSkin.Menu`, `MenuItem`, `MenuTarget` (Task 1).
- Produces:
  - `public enum HeroButton { Play, MoreInfo, Watchlist }`; `ProviderHero` exposes the buttons it drew in order (e.g. `IReadOnlyList<(HeroButton Kind, Control View)>` via the built hero) so `ProviderPage` can light one by restyling (accent ring/fill per skin) without rebuilding.
  - Button labels per skin as today; the watchlist button reads "✓ Added" (iPlayer) / "✓ In watchlist" (Prime) when the lit title is on the Baird watchlist (`ctx.Shows.InWatchlist(ShowData.FromCard(card))`).
  - Actions: Play → same as OK on the lit card (ProviderPage's existing activation); MoreInfo → `ctx.OpenShow(ShowData.FromCard(card) with { PreferService = p.Service })`; Watchlist → `ctx.Shows.ToggleWatchlistAsync(...)` then relabel.
  - `ProviderPage` focus: rows (default) → ▴ on row 0 → Buttons (first button lit) if the lit card's hero has buttons, else Menu → ▴ on Buttons → Menu → ▴ on Menu → stays. ▾ reverses to rows (same card lit). ◂ ▸ within zone. Back in Buttons/Menu → rows (row 0, the card that was lit). Menu item OK → Task 3's `OpenMenu(MenuItem)` (stub this task: Home only; others no-op until Task 3).
  - `ProviderPage.Focus` : `public enum ProviderFocus { Rows, Buttons, Menu }` property for tests; `LitElement` returns the lit button / menu item control in those zones.
  - Home menu item: focus returns to rows at (0,0).

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaFact] async Task Up_from_the_first_row_lights_play_then_the_menu()
[AvaloniaFact] async Task Up_over_a_brand_tile_goes_straight_to_the_menu()        // Review Focus 1 (disney)
[AvaloniaFact] async Task Play_button_does_what_ok_on_the_card_does()
[AvaloniaFact] async Task More_info_opens_the_show_page_inside_the_provider()       // PreferService == p.Service
[AvaloniaFact] async Task Add_button_toggles_the_watchlist_and_relabels()          // Review Focus 4 (iplayer "+ Add" → "✓ Added" → "+ Add")
[AvaloniaFact] async Task Back_from_the_menu_returns_to_the_first_row_with_the_same_card()
[AvaloniaFact] async Task Home_menu_item_lights_the_first_card()
[AvaloniaFact] async Task Moving_up_and_down_does_not_rebuild_the_hero()          // same hero control instance before/after ▴▾
```

- [ ] **Step 2:** Run `--filter ProviderPagesTests` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run (+ `ProviderHeroTests|RowBrowserTests|HomeScreenTests`) → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: the hero's buttons and the menu can be chosen"`

---

### Task 3: Menu destinations and search inside a space

**Files:**
- Modify: `Baird/NewUi/Screens/ProviderPage.cs` (`OpenMenu`; scoped menu pages' header and empty message)
- Modify: `Baird/NewUi/Screens/SearchScreen.cs` (optional service filter + space header)
- Modify: `Baird/NewUi/NewShellView.cs` (route a `"provider-search"` page)
- Test: `Baird.Tests/NewUi/ProviderPagesTests.cs`, `Baird.Tests/NewUi/SearchAndShowTests.cs` (or a new `ProviderSearchTests.cs`)

**Interfaces:**
- Consumes: `ProviderScope.For(MenuTarget, Provider)` (Task 1), focus zones (Task 2).
- Produces:
  - `ProviderPage.OpenMenu(MenuItem item)`: Home → rows (0,0); Search → `Nav.OpenPage(new PageRef("provider-search", p.Key, $"Search {p.Name}"))`; others → `Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams(p.Key, ProviderScope.For(item.Target, p)), item.Label))`.
  - A menu page: same skin, no opening, header = logo + the item's label (as brand pages do); empty → `$"Nothing in {label} yet"`.
  - `SearchScreen(NewUiContext ctx, ITimers? timers = null, Provider? within = null)`: when `within` is set, results keep only titles with a source whose `ServiceOf` is `within.Service` (a title on Disney+ and Jellyfin stays; Seerr-only/request results are dropped, per the inside-a-provider rule), titles opened from results get `PreferService = within.Service`, and the screen shows the space's logo top-left and its ground colour.
  - Back from a menu page or search returns to the space with that menu item lit (Shell keeps the instance; `ProviderPage` keeps `Focus == Menu` and the item index across OnShow).

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaFact] async Task Tv_shows_opens_a_series_only_page_named_tv_shows()
[AvaloniaFact] async Task My_list_page_shows_nothing_message_when_empty()          // "Nothing in My List yet" — Review Focus 2
[AvaloniaFact] async Task Back_from_a_menu_page_lights_that_menu_word()             // Review Focus 3
[AvaloniaFact] async Task Disney_search_shows_only_disney_results()                // Review Focus 5
[AvaloniaFact] async Task Opening_a_search_result_inside_disney_prefers_disney()
```

- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run (+ `SearchAndShowTests|ShellTests`), then the full suite → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: menu words open their pages; search inside a space"`
