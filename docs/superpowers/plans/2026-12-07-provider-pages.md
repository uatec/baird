# Provider Pages (phase 1) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Home row 3 becomes round provider icons (Netflix, Disney+, BBC iPlayer, ITVX, Channel 4); each opens a themed provider page of rows (Continue watching, Trending, New, genres); titles chosen there open a provider-themed show page that plays from that provider first; the playback overlay shows the provider icon; Back retraces video → show → provider page → Home.

**Architecture:** One `Providers` definition drives icons, themes and source matching. Home's row/hero/focus machinery is extracted from `HomeScreen` into a reusable `RowBrowser`, used by Home and the new `ProviderPage`. Provider rows come from row sources (`IProviderRowSource`) combined by `ProviderData`, so phase 2's account rows (Netflix/Disney+ spikes) slot in later. The show page learns a preferred service through a new `CatalogueTitle.PreferService`.

**Tech Stack:** C# / .NET 9, Avalonia, xUnit (`[Fact]`, `[AvaloniaFact]`), Seerr (Jellyseerr) HTTP API.

**Spec:** `docs/superpowers/specs/2026-12-07-provider-pages-design.md` (phase 1 only; phase 2 spikes are separate work).

## Global Constraints

- Provider order everywhere: Netflix, Disney+, BBC iPlayer, ITVX, Channel 4.
- Service names (as `CatalogueSearch.ServiceOf(source)` returns them): `"Netflix"`, `"Disney+"`, `"BBC iPlayer"`, `"ITVX"`, `"Channel 4"`. TMDB watch-provider ids: 8, 337, 38, 54, 103.
- Home rows: Continue watching, On now, **Providers**, Your watchlist, Downloads, Discover. The five per-service trending rows are removed from Home.
- Inside a provider (provider page, and a show page opened from one): no "get"/"requested"/download badges, no Request actions, no library/download status.
- Provider icons draw without network; provider rows never prompt for a login; a failing or slow row source is left out, never an error wall.
- No request bursts: Seerr-backed provider rows are cached per provider for `HomeData.ServiceCacheLifetime` (30 min); at most 4 Seerr requests in flight per page load.
- Pi 5: themed backgrounds and icons are static (no animated or video backgrounds).
- Run `dotnet format` before each commit (the pre-commit hook checks it). Tests: `dotnet test Baird.Tests/Baird.Tests.csproj`.

## Review Focus

1. **Seerr not configured** → a provider page shows only its Continue watching row, or "Nothing to show from Netflix yet" when that is empty (test in Task 7).
2. **One row source hangs or throws** → the page shows the other rows within the source timeout (test in Task 3).
3. **Back from a video started on a provider page** → the same provider page instance returns with the same card lit (test in Task 7).
4. **Title not found on the provider** → the show page's button says where it will play from ("Play from your library", "Play on BBC iPlayer") (test in Task 6).
5. **Going back to a provider page repeatedly** → Seerr isn't asked again within the cache lifetime (test in Task 3).

---

### Task 1: Providers definition and icon

**Files:**
- Create: `Baird/NewUi/Model/Providers.cs`
- Create: `Baird/NewUi/Controls/ProviderIcon.cs`
- Test: `Baird.Tests/NewUi/ProvidersTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record Provider(string Key, string Name, string Service, int TmdbId, Color Background, Color BackgroundEnd, Color Accent, string Mark, Color MarkColour)` in `Baird.NewUi.Model`.
  - `public static class Providers { IReadOnlyList<Provider> All; Provider? ByKey(string key); Provider? ForService(string? service); Provider? ForSource(string? source); IBrush BackgroundBrush(Provider p); }`. `ForSource` applies `CatalogueSearch.ServiceOf` then `ForService`. `BackgroundBrush` is a vertical `LinearGradientBrush` Background→BackgroundEnd.
  - `public static class ProviderIcon { Control Create(Provider p, double size); }`: a circle (`Border` with `CornerRadius = size/2`, `ClipToBounds`) filled with `p.Background`, `p.Mark` centred in `p.MarkColour`, bold, font size scaled so the mark fits (~0.5×size for one character, ~0.22×size for longer marks).

Values (builder may fine-tune colours on the Pi; keys and order are fixed):

| Key | Name | Service | TmdbId | Background → End | Accent | Mark | MarkColour |
|---|---|---|---|---|---|---|---|
| netflix | Netflix | Netflix | 8 | #000000 → #141414 | #E50914 | N | #E50914 |
| disney | Disney+ | Disney+ | 337 | #1A3A8F → #040714 | #0063E5 | Disney+ | #FFFFFF |
| iplayer | BBC iPlayer | BBC iPlayer | 38 | #1B0B2E → #0A0A0A | #FF4C98 | iPlayer | #FFFFFF |
| itvx | ITVX | ITVX | 54 | #101828 → #05070C | #DEEB52 | ITVX | #DEEB52 |
| channel4 | Channel 4 | Channel 4 | 103 | #1E1E1E → #0A0A0A | #AAFF89 | 4 | #FFFFFF |

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Providers_are_in_the_agreed_order() =>
    Assert.Equal(new[] { "netflix", "disney", "iplayer", "itvx", "channel4" }, Providers.All.Select(p => p.Key));
[Fact] public void Tmdb_ids_match_the_watch_providers() =>
    Assert.Equal(new[] { 8, 337, 38, 54, 103 }, Providers.All.Select(p => p.TmdbId));
[Theory]
[InlineData("Netflix", "netflix")] [InlineData("Disney+", "disney")] [InlineData("BBC iPlayer", "iplayer")]
[InlineData("ITVX", "itvx")] [InlineData("Channel 4", "channel4")] [InlineData("Netflix: Stranger Things", "netflix")]
public void ForSource_finds_the_provider(string source, string key) => Assert.Equal(key, Providers.ForSource(source)?.Key);
[Theory] [InlineData("Jellyfin")] [InlineData("YouTube")] [InlineData("TV")] [InlineData("Seerr")] [InlineData(null)]
public void ForSource_is_null_for_other_sources(string? source) => Assert.Null(Providers.ForSource(source));
[AvaloniaFact] public void Icon_is_a_circle_of_the_given_size()
{
    var icon = (Border)ProviderIcon.Create(Providers.ByKey("netflix")!, 200);
    Assert.Equal(200, icon.Width); Assert.Equal(200, icon.Height); Assert.Equal(new CornerRadius(100), icon.CornerRadius);
}
```

- [ ] **Step 2: Run** `dotnet test Baird.Tests/Baird.Tests.csproj --filter ProvidersTests` → FAIL (types don't exist).
- [ ] **Step 3: Implement** `Providers.cs` and `ProviderIcon.cs` per the Interfaces block and table.
- [ ] **Step 4: Run** the same filter → PASS.
- [ ] **Step 5: Commit** `git commit -m "Providers: one definition (order, service, TMDB id, theme) and a round icon"`

---

### Task 2: Seerr discover by provider with sort, genre and release cut-off

**Files:**
- Modify: `Baird/Services/IJellyseerrService.cs` (next to `GetProviderTrendingAsync`, line 16)
- Modify: `Baird/Services/JellyseerrService.cs:88-109`
- Test: `Baird.Tests/Services/JellyseerrDiscoverTests.cs`

**Interfaces:**
- Produces:
  - `IJellyseerrService.GetProviderDiscoverAsync(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, CancellationToken cancellationToken = default)` returning `Task<IEnumerable<JellyseerrSearchResult>>`, **default interface implementation returns empty** (so existing fakes keep compiling).
  - `JellyseerrService.DiscoverUrl(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore)`. The existing two-argument `DiscoverUrl` delegates to it with `"popularity.desc", null, null` and its output must not change.
  - Release cut-off parameter: `primaryReleaseDateLte` for movies, `firstAirDateLte` for tv (date `yyyy-MM-dd`); genre parameter `genre`. **Before finishing, confirm these parameter names against the live Seerr** (the Pi's Seerr, via its API docs at `/api-docs` or a curl) and adjust the URL builder and tests if they differ.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void DiscoverUrl_old_form_is_unchanged() =>
    Assert.Equal("api/v1/discover/movies?watchProviders=8&watchRegion=GB&sortBy=popularity.desc&page=1", JellyseerrService.DiscoverUrl(8, "movie"));
[Fact] public void DiscoverUrl_with_genre() =>
    Assert.Equal("api/v1/discover/tv?watchProviders=337&watchRegion=GB&sortBy=popularity.desc&page=1&genre=35",
        JellyseerrService.DiscoverUrl(337, "tv", "popularity.desc", 35, null));
[Fact] public void DiscoverUrl_newest_movies_stop_at_today() =>
    Assert.Equal("api/v1/discover/movies?watchProviders=8&watchRegion=GB&sortBy=primary_release_date.desc&page=1&primaryReleaseDateLte=2026-12-07",
        JellyseerrService.DiscoverUrl(8, "movie", "primary_release_date.desc", null, "2026-12-07"));
[Fact] public void DiscoverUrl_newest_tv_uses_first_air_date() =>
    Assert.Equal("api/v1/discover/tv?watchProviders=8&watchRegion=GB&sortBy=first_air_date.desc&page=1&firstAirDateLte=2026-12-07",
        JellyseerrService.DiscoverUrl(8, "tv", "first_air_date.desc", null, "2026-12-07"));
```

- [ ] **Step 2: Run** `--filter JellyseerrDiscoverTests` → FAIL.
- [ ] **Step 3: Implement** the URL builder and `GetProviderDiscoverAsync` (same error handling and `ParseSearchResults(json, ..., mediaType)` as `GetProviderTrendingAsync`); make `GetProviderTrendingAsync` call the same code path.
- [ ] **Step 4: Run** → PASS; also check parameter names against live Seerr (above).
- [ ] **Step 5: Commit** `"Seerr: discover by provider with sort, genre and release cut-off"`

---

### Task 3: Provider rows data (row sources, cache, fault isolation)

**Files:**
- Create: `Baird/NewUi/Adapters/ProviderData.cs`
- Modify: `Baird/NewUi/Adapters/HomeData.cs` (extract the movie/tv interleave from `ServiceTrendingAsync` into `internal static List<JellyseerrSearchResult> Interleave(IReadOnlyList<JellyseerrSearchResult> movies, IReadOnlyList<JellyseerrSearchResult> tv, int max)`; make `SeerrCard` `internal static`)
- Test: `Baird.Tests/NewUi/ProviderDataTests.cs`

**Interfaces:**
- Consumes: `Provider`, `Providers.ForSource` (Task 1); `GetProviderDiscoverAsync` (Task 2); `HomeData.UpNextAsync`, `HomeData.ServiceTrendingAsync(int)`, `HomeData.ServiceCacheLifetime`.
- Produces (namespace `Baird.NewUi.Adapters`):
  - `public sealed record ProviderRow(string Title, IReadOnlyList<HomeCard> Cards);`
  - `public interface IProviderRowSource { Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct); }`
  - `public sealed class ContinueWatchingSource(HomeData home) : IProviderRowSource`: one row `"Continue watching"` = `home.UpNextAsync()` filtered to cards whose `Providers.ForSource(card.Source) == p`. Not cached.
  - `public sealed class SeerrProviderSource(HomeData home, IJellyseerrService? seerr, Func<DateTimeOffset> now) : IProviderRowSource`: rows in this order: `"Trending on {p.Name}"` (from `home.ServiceTrendingAsync(p.TmdbId)`), `"New on {p.Name}"` (movie sort `primary_release_date.desc`, tv sort `first_air_date.desc`, cut-off today), then genre rows. Each row interleaves movies and tv, max 20 cards, as `SeerrCard` with **null badge**. Empty when `seerr` is null. Results cached per provider key for `home.ServiceCacheLifetime`; at most 4 Seerr calls in flight (a `SemaphoreSlim(4)`).
  - Genre rows (title, movie genre id, tv genre id): `("Comedy", 35, 35)`, `("Drama", 18, 18)`, `("Crime", 80, 80)`, `("Documentaries", 99, 99)`, `("Kids & family", 10751, 10762)`, `("Action & adventure", 28, 10759)`.
  - `public sealed class ProviderData(IReadOnlyList<IProviderRowSource> sources) { public static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(8); public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct = default); }`: runs all sources in parallel, each bounded by `SourceTimeout` (a timed-out or throwing source contributes nothing and is logged `[ProviderData] …`), concatenates rows in source order, drops rows with no cards, and drops a row whose title (case-insensitive) already appeared.

- [ ] **Step 1: Write the failing tests** (reuse `HomeServiceRowsTests.Seerr`-style fake, extended to implement `GetProviderDiscoverAsync` and count calls; `HomeDataTests.Build` for history; it has item `nf1` "Stranger Things" with source `"Netflix"`)

```csharp
[Fact] async Task Continue_watching_keeps_only_this_providers_items()
// history: nf1 (Netflix) and film1 (Jellyfin) part-watched → Netflix row has nf1 only; Disney+ source returns no rows.
[Fact] async Task Seerr_rows_come_in_order_trending_new_then_genres()
// titles: "Trending on Netflix", "New on Netflix", "Comedy", "Drama", "Crime", "Documentaries", "Kids & family", "Action & adventure"
[Fact] async Task Seerr_cards_carry_no_badge() // all cards Badge == null, Source == "Seerr"
[Fact] async Task Genre_rows_use_the_tv_genre_id_for_tv() // Kids & family asks movie 10751, tv 10762
[Fact] async Task No_seerr_means_no_seerr_rows() // new SeerrProviderSource(home, null, now) → empty
[Fact] async Task Second_load_within_cache_lifetime_does_not_ask_seerr_again() // Calls unchanged after second RowsAsync
[Fact] async Task A_hanging_source_does_not_hold_up_the_others()
// one source never completes, one returns a row; with SourceTimeout shortened via an internal settable for tests
// (make SourceTimeout an init property defaulting to 8 s) → RowsAsync returns the good row within ~timeout.
[Fact] async Task A_throwing_source_is_left_out()
[Fact] async Task Duplicate_row_titles_keep_the_first()
```

- [ ] **Step 2: Run** `--filter ProviderDataTests` → FAIL.
- [ ] **Step 3: Implement** per the Interfaces block. (Make `SourceTimeout` an `init` property on `ProviderData`, default 8 s, so tests can shorten it.)
- [ ] **Step 4: Run** `--filter "ProviderDataTests|HomeServiceRowsTests"` → PASS.
- [ ] **Step 5: Commit** `"Provider rows: row sources for continue watching, trending, new and genres"`

---

### Task 4: Circle cards and a reusable RowBrowser extracted from HomeScreen

A refactor: Home must look and behave exactly as before. The existing `HomeScreenTests` are the safety net and must pass unchanged.

**Files:**
- Modify: `Baird/NewUi/Model/Records.cs:18` (add `CardKind.Provider`)
- Modify: `Baird/NewUi/Controls/Card.cs` (add `CardShape.Circle`)
- Create: `Baird/NewUi/Screens/RowBrowser.cs`
- Modify: `Baird/NewUi/Screens/HomeScreen.cs` (use `RowBrowser`)
- Test: `Baird.Tests/NewUi/RowBrowserTests.cs`

**Interfaces:**
- Produces:
  - `CardShape.Circle`: `Card.SizeOf(Circle) == new Size(200, 200)`; art border and focus ring fully round. A `Card` whose `Data.Kind == CardKind.Provider` draws `ProviderIcon.Create(Providers.ByKey(data.Id["provider:".Length..])!, 200)` as its art, no title overlay, no badge. Row height for Circle: 330; step: 200 + 36.
  - `public sealed class RowBrowser` (namespace `Baird.NewUi.Screens`), owning the hero (art, scrims, text) and the rows canvas that `HomeScreen` has today:
    - `RowBrowser(NewUiContext ctx)`; `Control View`; `Control? LitElement`; `bool Lit { get; set; }`; `(int Row, int Col) Position { get; }`; `string? LitRowTitle`; `HomeCard? LitCard`.
    - `void Build(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)` (keeps the lit card lit by id, as `HomeScreen.Build` does today); `bool RebuildIfChanged(...)` (same tuple type); `List<(…)> CurrentRows()`; `void Layout()`; `void Reset()`.
    - `bool OnAction(UiAction a)`: handles Up/Down/Left/Right/PageUp/PageDown (returns false on Up from row 0, as Home does), and on Ok/PlayPause raises `Action<HomeCard, string>? Activated` (card, row title), on HoldOk raises `Action<HomeCard, string>? Held`; returns false for anything else. Raises `Action? Moved` after a move.
    - `Func<HeroContent?>? HeroOverride` (Home's "Now playing" hero); `public sealed record HeroContent(string Key, string? Image, string Eyebrow, string Title, string? Meta, string? Synopsis);`
    - `Func<HomeCard, string, HeroContent>? HeroFor`: optional per-card hero (default: today's card hero logic from `HomeScreen.RenderHero`).
  - `HomeScreen` keeps its public API (`View`, `LitElement`, `Ready`, `LoadAsync`, `Build`, `CurrentRows`, `Reset`, `RefreshOnNowAsync`, `OnAction`, `OnShow`, focus methods); `WithNowPlaying`, On now refresh, Up next refresh and now-playing hero stay in `HomeScreen`.

- [ ] **Step 1: Write failing tests** in `RowBrowserTests.cs`:

```csharp
[AvaloniaFact] void Ok_raises_Activated_with_the_lit_card_and_its_row_title()
[AvaloniaFact] void Up_from_the_first_row_returns_false()
[AvaloniaFact] void Rebuild_keeps_the_lit_card_lit_by_id() // build, move to (1,2), rebuild with row 1 reordered → LitCard.Id unchanged
[AvaloniaFact] void A_provider_card_is_a_200_circle() // Card(new HomeCard(CardKind.Provider, "provider:netflix", "Netflix", …), CardShape.Circle).Width == 200
```

- [ ] **Step 2: Run** `--filter RowBrowserTests` → FAIL.
- [ ] **Step 3: Implement** `CardShape.Circle`/`CardKind.Provider` in `Card`, then move the row/hero/focus code from `HomeScreen` into `RowBrowser` and make `HomeScreen` compose it.
- [ ] **Step 4: Run** `--filter "RowBrowserTests|HomeScreenTests|HomeDataTests|ItemActionsTests"` → all PASS, with no edits to existing HomeScreenTests.
- [ ] **Step 5: Commit** `"Home: extract RowBrowser; circle provider cards"`

---

### Task 5: Home's providers row (row 3) and the provider page route

**Files:**
- Modify: `Baird/NewUi/Screens/HomeScreen.cs` (`LoadRowsAsync` at ~96-119; hold-OK; hero)
- Modify: `Baird/NewUi/Adapters/HomeData.cs` (remove `ServiceRows`; add `public static IReadOnlyList<HomeCard> ProviderCards()`)
- Modify: `Baird/NewUi/NewUiContext.cs:150` (`Activate`)
- Modify: `Baird.Tests/NewUi/HomeServiceRowsTests.cs` (drop the `ServiceRows` order test; keep `ServiceTrendingAsync` tests)
- Test: `Baird.Tests/NewUi/ProviderPagesTests.cs` (new; Home part)

**Interfaces:**
- Consumes: `Providers` (Task 1), `CardKind.Provider`/`CardShape.Circle`, `RowBrowser.HeroFor` (Task 4).
- Produces:
  - `HomeData.ProviderCards()`: one `HomeCard(CardKind.Provider, $"provider:{p.Key}", p.Name, $"Films and series on {p.Name}", null, null, null, p.Service, PlayVia.None)` per provider, in order.
  - Home row tuple `("Providers", "Apps", CardShape.Circle, HomeData.ProviderCards())` inserted third.
  - `NewUiContext.Activate`: `CardKind.Provider` → `Nav.OpenPage(new PageRef("provider", key, name))` where `key` is the id after `"provider:"`.
  - `public const string ProviderPage = "provider";` on `NewUiContext` (used by the shell route in Task 6).
  - Hero for a provider card: eyebrow `"Apps"`, title `p.Name`, meta `"Films and series on {p.Name}"`, no art. Hold-OK on a provider card does nothing (returns true).

- [ ] **Step 1: Write failing tests**

```csharp
[AvaloniaFact] async Task Home_rows_are_continue_watching_on_now_providers_then_the_rest()
// with seerr fake returning cards for everything: titles == ["Continue watching","On now","Providers","Your watchlist","Downloads","Discover"]
[AvaloniaFact] async Task Providers_row_has_the_five_in_order()
// row "Providers" card ids == provider:netflix, provider:disney, provider:iplayer, provider:itvx, provider:channel4
[AvaloniaFact] async Task Ok_on_a_provider_opens_its_page()
// move to the Netflix icon, Ok → Nav.State.Pages[^1] is PageRef("provider", "netflix", "Netflix")
[AvaloniaFact] async Task Providers_row_shows_without_seerr() // seerr null → "Providers" row still present
```

- [ ] **Step 2: Run** `--filter "ProviderPagesTests|HomeScreenTests|HomeServiceRowsTests"` → new tests FAIL.
- [ ] **Step 3: Implement** per the Interfaces block; remove the service-rows loop from `LoadRowsAsync` and the `ServiceRows` list (update its XML doc comment on `HomeScreen` listing the rows).
- [ ] **Step 4: Run** the same filter → PASS (fix any HomeScreenTests that asserted the old row list only where they asserted the removed service rows).
- [ ] **Step 5: Commit** `"Home: provider icons as row 3; service trending rows move into provider pages"`

---

### Task 6: Show page inside a provider

**Files:**
- Modify: `Baird/NewUi/Model/Catalogue.cs:25` (`CatalogueTitle`)
- Modify: `Baird/NewUi/Adapters/ShowData.cs` (`DetailsAsync` cache key, `ComputeAsync` ~160-196)
- Modify: `Baird/NewUi/Screens/ShowPage.cs` (`Buttons()` ~284-326, root background, episode badges)
- Test: `Baird.Tests/NewUi/SearchAndShowTests.cs` (or a new `ProviderShowTests.cs`)

**Interfaces:**
- Produces:
  - `CatalogueTitle` gains a last optional parameter `string? PreferService = null` and `public CatalogueTitle Preferring()`: when `PreferService` is set, a copy whose `Sources` are stably reordered with that service's sources first; otherwise `this`.
  - `ShowData`: the details cache keys on `$"{title.Key}|{title.PreferService}"` (including `IsKnown`); `ComputeAsync` applies `Preferring()` to the title on entry and again after it adopts a search match's `Sources`, so `Best`, seasons (`LibrarySeasonsAsync`, which lets the first source win a season) and `Merge(…, t.Best?.Service)` all follow the provider.
  - `public static string ShowPage.PlayLabel(string label, string? bestService, Provider? provider)`:
    - provider null, bestService null, or bestService == provider.Service → `label`
    - bestService == `"Jellyfin"` → `$"{label} from your library"`
    - else → `$"{label} on {bestService}"`
  - In `ShowPage`, `_provider = Providers.ForService(_title.PreferService)`. When non-null:
    - root background `Providers.BackgroundBrush(_provider)`, and `ProviderIcon.Create(_provider, 72)` top-right (`Margin = (0, 56, T.SafeX, 0)`);
    - the Play/Resume button and the series Next button labels go through `PlayLabel(label, t.Best?.Service, _provider)`;
    - `canRequest` is false; the "Requested · n%" and "In your library" buttons are not added; episode cards show no download/requested badges;
    - the final fallback button reads `$"Not on {_provider.Name} right now"` (toast: `$"{t.Name} isn't streaming on {_provider.Name} or anywhere else Baird knows."`).
  - Without a provider, `ShowPage` behaves exactly as today.

- [ ] **Step 1: Write failing tests**

```csharp
[Theory]
[InlineData("Play", "Netflix", "netflix", "Play")]
[InlineData("Play", "Jellyfin", "netflix", "Play from your library")]
[InlineData("Resume", "BBC iPlayer", "netflix", "Resume on BBC iPlayer")]
[InlineData("Play", "Jellyfin", null, "Play")]
public void PlayLabel_says_where_it_plays_when_not_the_provider(string label, string best, string? key, string expected) =>
    Assert.Equal(expected, ShowPage.PlayLabel(label, best, key == null ? null : Providers.ByKey(key)));
[Fact] void Preferring_puts_the_provider_first_and_keeps_the_rest_in_order()
// Sources [Jellyfin a, BBC iPlayer b, Netflix c] with PreferService "Netflix" → [c, a, b]
[Fact] async Task Details_for_the_same_title_with_and_without_a_preference_are_cached_separately()
[AvaloniaFact] async Task Show_page_inside_netflix_plays_the_netflix_copy()
// title found in Jellyfin and Netflix → primary button "Play"; Ok → engine got the Netflix item
[AvaloniaFact] async Task Show_page_inside_netflix_offers_no_requests()
// Seerr-known, not streaming → ButtonLabels has no "Request…", last is "Not on Netflix right now"
[AvaloniaFact] async Task Show_page_without_a_provider_is_unchanged() // same title, no PreferService → Jellyfin first, "Request…" present when applicable
```

- [ ] **Step 2: Run** `--filter "ProviderShowTests|SearchAndShowTests|CatalogueTests"` → new tests FAIL.
- [ ] **Step 3: Implement** per the Interfaces block.
- [ ] **Step 4: Run** the same filter → PASS.
- [ ] **Step 5: Commit** `"Show page: inside a provider, play its copy first and hide requests"`

---

### Task 7: The provider page

**Files:**
- Create: `Baird/NewUi/Screens/ProviderPage.cs`
- Modify: `Baird/NewUi/NewShellView.cs:140` (`CreatePage` route for `"provider"`; build one `ProviderData` with `[new ContinueWatchingSource(home), new SeerrProviderSource(home, seerr, now)]` and put it on the context)
- Modify: `Baird/NewUi/NewUiContext.cs` (add `public ProviderData? Providers { get; set; }`)
- Test: `Baird.Tests/NewUi/ProviderPagesTests.cs`; `Baird.Tests/NewUi/ShellTests.cs`

**Interfaces:**
- Consumes: `RowBrowser` (Task 4), `ProviderData`/`ProviderRow` (Task 3), `Providers`/`ProviderIcon` (Task 1), `CatalogueTitle.PreferService` (Task 6).
- Produces:
  - `public sealed class ProviderPage : IScreen` with `ProviderPage(NewUiContext ctx, Provider p)`; `Task Loaded`; `IReadOnlyList<string> RowTitles`; `LitElement` from the browser.
  - Look: root background `Providers.BackgroundBrush(p)`; `ProviderIcon.Create(p, 96)` plus `p.Name` (bold, 40) at top-left (`T.SafeX`, 56); `RowBrowser` below with Poster rows (Continue watching row Wide). Hero scrims tinted to `p.BackgroundEnd` rather than black.
  - Rows: from `ctx.Providers.RowsAsync(p)`; eyebrow for each row = row title. Empty → a centred message `"Nothing to show from {p.Name} yet"`.
  - OK on a card: if `card.Via != PlayVia.None && card.StreamUrl != null && card.Kind != CardKind.Series` → `ctx.Activate(card)`; else `ctx.OpenShow(ShowData.FromCard(card) with { PreferService = p.Service })`.
  - Hold-OK: only on the `"Continue watching"` row → `itemactions-upnext` overlay (as Home); elsewhere nothing.
  - Up from the first row: returns true (nothing above). Back: returns false (the shell pops to Home).
  - `OnShow` must not reset the lit position (Back returns to the same card).

- [ ] **Step 1: Write failing tests**

```csharp
[AvaloniaFact] async Task Provider_page_lists_its_rows() // fake sources → RowTitles == ["Continue watching","Trending on Netflix",…]
[AvaloniaFact] async Task Ok_on_a_seerr_card_opens_the_show_page_preferring_the_provider()
// Nav top page is "show" with CatalogueTitle.PreferService == "Netflix"
[AvaloniaFact] async Task Ok_on_a_continue_watching_card_plays_it() // engine received the stream url
[AvaloniaFact] async Task Without_seerr_the_page_shows_continue_watching_only()
[AvaloniaFact] async Task With_nothing_the_page_says_so() // a TextBlock with "Nothing to show from Netflix yet"
[AvaloniaFact] async Task Back_from_video_returns_to_the_same_card()
// move to (1,3), Ok on a playable card → video; Nav.Back() → OnShow → LitCard.Id is the card played
```

In `ShellTests.cs`:

```csharp
[AvaloniaFact] async Task A_page_survives_a_video_started_from_it()
// CreatePage counts calls; open page P, nav.Play(video), nav.Back() → CreatePage called once and P's view is shown again
```

- [ ] **Step 2: Run** `--filter "ProviderPagesTests|ShellTests"` → new tests FAIL (the Shell test may already pass: `Shell` keeps pages that are in `OriginPages`; keep it as a pin).
- [ ] **Step 3: Implement** `ProviderPage` and the routes per the Interfaces block.
- [ ] **Step 4: Run** the same filter → PASS.
- [ ] **Step 5: Commit** `"Provider page: themed rows of the provider's titles"`

---

### Task 8: Provider icon in the playback overlay

**Files:**
- Modify: `Baird/NewUi/Screens/PlaybackOverlays.cs:171-176` (`InfoBar.Draw`)
- Test: `Baird.Tests/NewUi/WatchingTests.cs`

**Interfaces:**
- Consumes: `Providers.ForSource`, `ProviderIcon.Create` (Task 1).
- Produces: in the on-demand header, when `Providers.ForSource(card.Source) is { } p`, add `ProviderIcon.Create(p, 48)` (vertically centred) instead of the service-name `TextBlock`; other services keep the text as today.

- [ ] **Step 1: Write failing tests**

```csharp
[AvaloniaFact] void Info_bar_shows_the_netflix_icon_while_netflix_plays()
// NowPlaying card Source "Netflix" → the bar contains a Border created by ProviderIcon (find by a Tag/Name "provider-icon:netflix" that ProviderIcon.Create sets)
[AvaloniaFact] void Info_bar_shows_the_service_name_for_jellyfin() // TextBlock "Jellyfin", no provider icon
```

(Add `Name = $"provider-icon:{p.Key}"` in `ProviderIcon.Create` so tests can find it.)

- [ ] **Step 2: Run** `--filter WatchingTests` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `"Overlay: show the provider's icon while its video plays"`

---

### Task 9: Whole-suite check and on-screen verification on the Pi

**Files:** none (unless fixes are needed).

- [ ] **Step 1:** `dotnet format --verify-no-changes` and `dotnet test Baird.Tests/Baird.Tests.csproj` → all pass (report any pre-existing failures separately, with output).
- [ ] **Step 2:** Install the build on the Pi using the usual release/install route (see memory notes "Baird Pi ops" and "Pi installs"; keep the test low-impact). Then, driving with keys as in "Home-return stall":
  - Home: screenshot showing row 3's five round icons, Netflix lit (hero says "Netflix").
  - OK → Netflix page: screenshot (black/red theme, logo, rows).
  - OK on a Trending title → show page in Netflix theme with "Play"; play it; screenshot the overlay with the Netflix icon.
  - Back → show page; Back → Netflix page with the same card lit; Back → Home. Screenshot each step.
  - Repeat the open/close for Disney+ once (blue theme).
  Verify by looking at the screenshots, not by counters alone.
- [ ] **Step 3:** Note anything off (colours, legibility at TV distance) and fix in a follow-up commit; record findings for the owner.
