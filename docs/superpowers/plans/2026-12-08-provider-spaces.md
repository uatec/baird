# Provider Spaces Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Each provider page becomes a "space" styled like that service's own TV app (real logos, fonts, colours, hero, tiles, signature rows, a branded opening), a Prime Video space is added (look only), and Back works as a stack everywhere.

**Architecture:** One `ProviderPage` styled by a data-only `ProviderSkin` per provider; `RowBrowser`/`Card` gain styling hooks (tile style, hero renderer); signature rows are new row sources plus card variants (ranked, brand, pill, live channel) that any skin can list. Navigation moves to a pure stack in `Navigator` and `Shell` loses its Home⇄video and tab-bar Back special cases.

**Tech Stack:** C# / .NET 9, Avalonia, xUnit (`[Fact]`, `[AvaloniaFact]`), Seerr (Jellyseerr) HTTP API, `pw-play` on the Pi.

**Spec:** `docs/superpowers/specs/2026-12-08-provider-spaces-design.md` (mockup: `docs/superpowers/specs/2026-12-08-provider-spaces/mockup.html`, logos beside it). Follows `2026-12-07-provider-pages-design.md`.

## Global Constraints

- Provider order: Netflix, Disney+, BBC iPlayer, ITVX, Channel 4, Prime Video. Prime: key `prime`, Name `Prime Video`, Service `Prime Video`, TMDB id 9. No Prime playback code.
- Logos/wordmarks/fonts/sounds are bundled assets (personal project; the services' own are allowed and preferred); nothing fetched at run time to draw a space's chrome.
- Logo in a circle: drawn at 86% of the diameter, centred, over the logo's own background; Disney+ and iPlayer: circle filled with the same image scaled to cover, then the 86% logo on top.
- Inside a provider, phase 1 rules stand: provider's copy first, labelled fallback, no Seerr request/download/library features.
- Seerr rows: 30-min cache (2-min retry for incomplete), single-flight per key, ≤4 discover calls in flight.
- Pi 5: static colours/gradients/images; the opening is one short (~1.5 s) animation; no continuous animation or video backgrounds.
- Back: stack semantics from spec §5 (tabs are branches; Back from any tab's bottom goes straight to Home; Back on Home lights the first Continue watching card; Back at a video returns to where it was started, tile lit; the most recent start wins).
- Code: locate by symbol, not line numbers. `dotnet format` before each commit (pre-existing xUnit1031 warning in ShowStoreTests.cs is not ours). Tests: `dotnet test Baird.Tests/Baird.Tests.csproj`. Never broad `pkill`.

## Review Focus

1. **Back from a video started on the guide** → the guide, same programme lit (test in Task 3).
2. **Back from a video started from Home's On now / Continue watching** → Home with that card lit, not the first card (test in Task 3).
3. **Reopening a provider space within the cache lifetime** → lands on the first row's first card (Continue watching when present), not a later row (test in Task 4).
4. **Opening animation on Back / on a key press** → never on Back; any key skips and is not also acted on (test in Task 8).
5. **A space whose signature-row data is missing** (no Seerr, no matching TV channels, brand with nothing on Disney+) → the row is left out, the rest of the space still shows (tests in Task 6).

---

### Task 1: Bundled provider assets (logos, wordmarks, fonts, sounds)

**Files:**
- Create: `Baird/Assets/Providers/<key>.png` for netflix, disney, iplayer, itvx, channel4, prime (copy from `docs/superpowers/specs/2026-12-08-provider-spaces/logo-<key>.png`)
- Create: `Baird/Assets/Providers/<key>-wordmark.png` where a clean wordmark can be sourced (at least Netflix "NETFLIX", Prime "prime video", ITVX "itvX"; transparent background, ≥ 96 px tall)
- Create: `Baird/Assets/Fonts/Providers/*.ttf|otf` — each service's own typeface where obtainable (Netflix Sans, Disney+'s, BBC Reith Sans, ITVX's, Channel 4's, Amazon Ember); fallback Bebas Neue (Netflix titles) — Avalonia needs TTF/OTF (convert woff/woff2 with fontTools if that is all that's available)
- Create: `Baird/Assets/Sounds/netflix-tadum.wav` (and any other recognisable opening sound found; none required for the others)
- Modify: `Baird/Baird.csproj` (sounds copied to output as Content so `pw-play` can open them by path; fonts/images stay AvaloniaResource under `Assets/**`)
- Create: `Baird/NewUi/Theme/ProviderAssets.cs`
- Test: `Baird.Tests/NewUi/ProviderAssetsTests.cs`

**Interfaces:**
- Produces (namespace `Baird.NewUi.Theme`):
  - `public static class ProviderAssets { Uri Logo(string key); Uri? Wordmark(string key); FontFamily TitleFont(string key); FontFamily BodyFont(string key); string? OpeningSound(string key); }` — `OpeningSound` returns an absolute file path under `AppContext.BaseDirectory` or null.
  - Record in `docs/superpowers/specs/2026-12-08-provider-spaces/ASSETS.md` where each asset came from (URL) and any conversion done.

- [ ] **Step 1: Write failing tests**

```csharp
[Theory] [InlineData("netflix")] [InlineData("disney")] [InlineData("iplayer")] [InlineData("itvx")] [InlineData("channel4")] [InlineData("prime")]
public void Every_provider_has_a_logo(string key) => Assert.True(AssetLoader.Exists(ProviderAssets.Logo(key)));
[AvaloniaTheory] /* same keys */ public void Title_and_body_fonts_resolve_to_a_glyph_typeface(string key)
// FontManager.Current.TryGetGlyphTypeface(new Typeface(ProviderAssets.TitleFont(key)), out _) is true for both fonts
[Fact] public void Netflix_has_an_opening_sound_file_on_disk() => Assert.True(File.Exists(ProviderAssets.OpeningSound("netflix")));
[Fact] public void Wordmarks_that_exist_load() // for each key whose Wordmark != null, AssetLoader.Exists
```

- [ ] **Step 2:** Run `--filter ProviderAssetsTests` → FAIL.
- [ ] **Step 3:** Source the assets, add them, write `ProviderAssets` and ASSETS.md.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `"Assets: real provider logos, wordmarks, fonts and opening sound"`

---

### Task 2: Real logos in the provider icon; Prime Video provider

**Files:**
- Modify: `Baird/NewUi/Model/Providers.cs` (add Prime; colours from Global Constraints/spec table: Background #0F171E, BackgroundEnd #0F171E, Accent #1A98FF)
- Modify: `Baird/NewUi/Controls/ProviderIcon.cs`
- Modify: `Baird.Tests/NewUi/ProvidersTests.cs`, Home row tests that count five providers (`ProviderPagesTests`)

**Interfaces:**
- Consumes: `ProviderAssets.Logo(key)` (Task 1).
- Produces: `ProviderIcon.Create(Provider p, double size)` unchanged signature, still `Name = "provider-icon:{key}"`; now a circle containing the bundled logo at 86% (cover-filled backdrop for `disney` and `iplayer`, `p.Background` fill otherwise). `Providers.All` has six entries; `Providers.ForService("Prime Video")` → prime.

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void Providers_are_in_the_agreed_order() =>
    Assert.Equal(new[] { "netflix", "disney", "iplayer", "itvx", "channel4", "prime" }, Providers.All.Select(p => p.Key));
[Fact] public void Prime_is_tmdb_9() => Assert.Equal(9, Providers.ByKey("prime")!.TmdbId);
[AvaloniaFact] public void Icon_draws_the_logo_at_86_percent()
// ProviderIcon.Create(netflix, 200): a descendant Image whose Width and Height == 172 and Source is a Bitmap
[AvaloniaFact] public async Task Home_providers_row_has_six_icons() // in ProviderPagesTests
```

- [ ] **Step 2:** Run `--filter "ProvidersTests|ProviderPagesTests"` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `"Provider icons: real logos; Prime Video (look only)"`

---

### Task 3: Back is a stack

**Files:**
- Modify: `Baird/NewUi/Core/Navigator.cs` (`Back`, `Play`, `ToVideo`; remove the provider-only Back branch and the `else if (_video != null) _atVideo = true` cycle)
- Modify: `Baird/NewUi/Shell/Shell.cs` (key routing: tab-bar Back, the "Home ⇄ what's playing" case, the "Back from inside a place lights its tab" case, the `fromVideo → home.Reset()` call)
- Modify: `Baird/NewUi/Screens/HomeScreen.cs` (`OnShow` no longer rewinds to the first card when returning from a video; add `bool BackToStart()`)
- Test: `Baird.Tests/NewUi/CoreTests.cs` (Navigator), `Baird.Tests/NewUi/ShellTests.cs` / `ShellGuideKeyTests.cs` (keys), `HomeScreenTests.cs`

**Interfaces:**
- Navigator rules (pure):
  - `Back()`: overlay → close; pages → pop; at a video → `_atVideo = false; _pages = _originPages; _originPages = new()` (place unchanged, video keeps playing behind); place ≠ Home → Home; else no change (returns, no `Raise`).
  - `Play(...)`: unchanged rule (pages become origin; at the video with no pages keeps the origin).
  - `ToVideo()`: unchanged (from a page/place: that stack becomes the origin).
- Shell rules:
  - Back on a place's content when the place ≠ Home → `nav.SetPlace(Place.Home)` (no tab-bar step). Back on the tab bar: place ≠ Home → Home; Home → leave the tab bar and `home.BackToStart()`.
  - Back on Home content → `home.BackToStart()` (lights the first card of the first row); never `ToVideo`.
  - ▴ off the top of a place's content still lights the tab bar (unchanged).
  - Back from the video → `nav.Back()`; no `home.Reset()`.
- `HomeScreen.BackToStart()`: returns true if it moved focus to (0,0), false if already there.

- [ ] **Step 1: Failing tests**

```csharp
// CoreTests (Navigator)
[Fact] void Back_from_a_video_started_on_a_page_returns_to_that_page()       // Home→OpenPage(show)→Play→Back: Top is show page, Video still set
[Fact] void Back_from_a_video_started_on_a_place_returns_to_that_place()     // SetPlace(LiveTv)→Play→Back: Top == Place.LiveTv
[Fact] void Back_on_home_with_a_video_does_not_return_to_the_video()        // Play from Home→Back (Home)→Back: Top == Place.Home, AtVideo false
[Fact] void Most_recent_start_wins()                                         // OpenPage(provider)→Play→Back→Home()→ToVideo()→Back: Top == Place.Home
[Fact] void Channel_change_at_the_video_keeps_where_back_goes()              // OpenPage(provider)→Play(a)→Play(b)→Back: Top is provider page
// Replace/retire: Back_from_the_video_goes_home_and_back_again_returns_to_it (behaviour intentionally changed by the spec)
// Shell / screens
[AvaloniaFact] async Task Back_from_search_goes_straight_home()             // SetPlace(Search), content focused, Back → Place.Home, TabFocus false
[AvaloniaFact] async Task Back_on_home_lights_the_first_continue_watching_card()
[AvaloniaFact] async Task Back_from_a_video_played_from_on_now_lights_that_card() // Review Focus 2
[AvaloniaFact] async Task Back_from_a_video_played_from_the_guide_returns_to_that_programme() // Review Focus 1
```

- [ ] **Step 2:** Run `--filter "CoreTests|ShellTests|ShellGuideKeyTests|HomeScreenTests"` → new tests FAIL.
- [ ] **Step 3:** Implement per the Interfaces block; update any existing test whose assertion pins the replaced behaviour (list them in the report).
- [ ] **Step 4:** Run the same filter, then the full suite → PASS.
- [ ] **Step 5:** Commit `"Back is a stack: return to the tile you came from; tabs go Home"`

---

### Task 4: Skin model, styled tiles, space header

**Files:**
- Create: `Baird/NewUi/Theme/ProviderSkins.cs`
- Modify: `Baird/NewUi/Model/Records.cs` (`HomeCard` gains last optional `string? BackdropUrl = null`)
- Modify: `Baird/NewUi/Adapters/HomeData.cs` (`SeerrCard` sets `BackdropUrl` = `https://image.tmdb.org/t/p/w780{BackdropPath}` when present)
- Modify: `Baird/NewUi/Adapters/ProviderData.cs` (`ProviderRow` gains `ProviderRowKind Kind`; existing sources set it)
- Modify: `Baird/NewUi/Controls/Card.cs` (optional `TileStyle`; Wide cards prefer `BackdropUrl`)
- Modify: `Baird/NewUi/Screens/RowBrowser.cs` (tile style per row; `HeroRenderer` hook, used in Task 5)
- Modify: `Baird/NewUi/Screens/ProviderPage.cs` (header, row naming/order, landing fix)
- Modify: `Baird/NewUi/Shell/Shell.cs` (hide the Back chip when the top page is a provider page)
- Test: `Baird.Tests/NewUi/ProviderSkinsTests.cs`, `ProviderPagesTests.cs`

**Interfaces:**
- Produces (namespace `Baird.NewUi.Theme`):
  - `public enum ProviderRowKind { ContinueWatching, Top10, Trending, New, Genre, BrandTiles, LiveChannels, CategoryPills }`
  - `public enum HeroStyle { FullBleed, Banner, Split, FullWidth }`; `public enum OpeningStyle { NetflixN, Sparkle, LogoFade }`
  - `public sealed record TileStyle(double CornerRadius, Color Ring, bool Lift, bool Glow, Color Progress);`
  - `public sealed record ProviderSkin(string Key, Color Ground, Color GroundEnd, bool RadialGround, Color Accent, IReadOnlyList<string> MenuWords, HeroStyle Hero, TileStyle Tiles, IReadOnlyList<ProviderRowKind> RowOrder, IReadOnlyDictionary<ProviderRowKind, string> RowNames, string? Eyebrow, OpeningStyle Opening)` — `Eyebrow` e.g. Netflix "SERIES"/"FILM" handled by Task 5 via a flag; keep as a format string `"N {0}"` (null = none).
  - `public static class ProviderSkins { ProviderSkin For(Provider p); }`
- Values (from spec table/mockup):

| key | Ground→End (radial?) | Accent | Tiles (radius, ring, lift, glow, progress) | Hero | Row order | Row names (CW / Trending / New / Top10 / Live) | Menu words |
|---|---|---|---|---|---|---|---|
| netflix | #141414→#141414 | #E50914 | 4, #FFFFFF, lift, –, #E50914 | FullBleed | CW, Top10, Trending, New, Genre | Continue Watching / Trending Now / New Releases / Top 10 TV Shows in the UK Today | Home, TV Shows, Films, My List |
| disney | #1F2A4D→#040714 radial | #FFFFFF | 8, #FFFFFF, lift, glow, #FFFFFF | Banner | BrandTiles, CW, Trending, New, Genre | Continue Watching / Trending / New to Disney+ | HOME, SEARCH, WATCHLIST, ORIGINALS, MOVIES, SERIES |
| iplayer | #0D0D0D→#0D0D0D | #FF4C98 | 0, #FF4C98, –, –, #FF4C98 | Split | CategoryPills, LiveChannels, CW, Trending, New, Genre | Continue Watching / Most Popular / New / – / Channels | (pills are the menu) |
| itvx | #0A0A17→#0A0A17 | #DEEB52 | 6, #DEEB52, –, –, #DEEB52 | FullBleed | LiveChannels, CW, Trending, New, Genre | Continue watching / Popular box sets / New on ITVX / – / Live now | Home, Live, Categories, Box sets, My ITVX |
| channel4 | #000000→#000000 | #AAFF89 | 0, #AAFF89, –, –, #AAFF89 | FullWidth | Trending, CW, LiveChannels, New, Genre | Continue watching / Box sets / New on Channel 4 / – / Live | Home, Box sets, Categories, Live, Coming soon |
| prime | #0F171E→#0F171E | #1A98FF | 8, #FFFFFF, lift, –, #1A98FF | FullBleed | CW, Top10, Trending, New, Genre | Continue watching / Trending now / New on Prime / Top 10 in the UK | Home, Films, TV shows, Live TV, Subscriptions |

  Openings: netflix NetflixN, disney Sparkle, others LogoFade. Eyebrow: netflix `"N {0}"`, others null.
- `ProviderPage`:
  - Header top-left at (`T.SafeX`, 48): the wordmark (`ProviderAssets.Wordmark`) else the logo icon (64), then the menu words (24 px, Text2, decorative) in the body font; nothing else above the hero.
  - Rows: skin `RowOrder`, then title from `RowNames` (genre rows keep their genre name); rows of a kind the space has no data for are left out. Tiles: Wide (16:9) everywhere except Top10 (Task 7) and Channel 4's Trending row ("Box sets", larger Wide: 1.3×).
  - Landing (Review Focus 3): until the viewer moves, every rebuild lights (0,0); once they move, rebuilds keep the lit card by id (as today).
- Shell: the Back chip is hidden while the top page is a `Navigator.ProviderPage` page.

- [ ] **Step 1: Failing tests**

```csharp
[Fact] void Every_provider_has_a_skin()                       // ProviderSkins.For(p).Key == p.Key for all six
[Fact] void Netflix_rows_are_in_its_order_and_names()          // RowOrder and RowNames as in the table
[AvaloniaFact] async Task Space_header_shows_the_wordmark_top_left_and_no_back_chip()
[AvaloniaFact] async Task Tiles_use_the_skins_ring_and_radius()           // lit Card's ring BorderBrush == #FFFFFF for netflix, #FF4C98 for iplayer; radius 4 / 0
[AvaloniaFact] async Task Wide_tiles_use_the_backdrop()                    // a Seerr card with BackdropUrl → the Card's art uses it
[AvaloniaFact] async Task Reopen_lands_on_the_first_card_even_when_cached_rows_arrive_first() // Review Focus 3
```

- [ ] **Step 2:** Run `--filter "ProviderSkinsTests|ProviderPagesTests|RowBrowserTests|HomeScreenTests"` → new FAIL.
- [ ] **Step 3:** Implement. Home must look exactly as before (no TileStyle → today's card look).
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: skins, styled tiles, wordmark header"`

---

### Task 5: Hero styles

**Files:**
- Create: `Baird/NewUi/Screens/ProviderHero.cs`
- Modify: `Baird/NewUi/Screens/ProviderPage.cs`, `Baird/NewUi/Screens/RowBrowser.cs` (the hook from Task 4)
- Test: `Baird.Tests/NewUi/ProviderHeroTests.cs`

**Interfaces:**
- Consumes: `ProviderSkin.Hero`, `Eyebrow`, `Accent`, fonts from `ProviderAssets`.
- Produces: `public static class ProviderHero { Control Build(ProviderSkin skin, HeroContent content, HomeCard card); }` plugged into RowBrowser's hero hook for provider spaces (Home unchanged).
  - FullBleed (Netflix, ITVX, Prime): backdrop full width, top 66%, fading to the ground on the left and bottom; text block left at ~16% height: eyebrow (Netflix: accent "N" + spaced "SERIES"/"FILM"; ITVX: accent "BOX SET" label for series; Prime: accent "prime" + "✓ Included with Prime"), title in the title font (Netflix: uppercase condensed, ~104 px), meta line (year; Netflix adds green "NN% Match" from the TMDB vote ×10, rounded, when present), synopsis (2 lines), decorative pills ("▶ Play" white + "ⓘ More info" grey for Netflix; "▶ Watch now" accent pill for ITVX; "▶ Play" + "＋ Watchlist" for Prime).
  - Banner (Disney+): rounded (10 px) backdrop banner inset by `T.SafeX`, ~38% height, left gradient, title + synopsis; three carousel dots (decorative).
  - Split (iPlayer): picture left 58% with a 4 px accent underline; text right: accent "NEW SERIES"/"FILM" label, title, synopsis, accent "▶ Play" pill + outline "+ Add".
  - FullWidth (Channel 4): full-width picture 44% height with bottom fade; accent eyebrow "STREAM THE WHOLE SERIES" for series, title, square accent "▶ Play".
  - Pills are decorative: OK on the lit card remains the action.

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaTheory] /* netflix, disney, iplayer, itvx, channel4, prime */ void Hero_has_the_title_in_the_skins_title_font(string key)
[AvaloniaFact] void Netflix_hero_has_the_red_N_eyebrow_and_match()   // TextBlocks "N" (Foreground #E50914), "SERIES", "NN% Match" for vote 7.6 → "76% Match"
[AvaloniaFact] void Disney_hero_is_a_rounded_banner()                // a Border with CornerRadius 10 containing the backdrop
[AvaloniaFact] void Iplayer_hero_is_split_with_a_pink_underline()
[AvaloniaFact] void Hero_without_a_picture_still_shows_the_title()
```

(Add `VoteAverage` to `HomeCard` only if needed for the match line: last optional `double? Rating = null`, set by `SeerrCard`.)

- [ ] **Step 2:** Run `--filter ProviderHeroTests` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run (plus `ProviderPagesTests|HomeScreenTests`) → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: each service's hero"`

---

### Task 6: Signature-row data (Top 10, live channels, brands, categories)

**Files:**
- Modify: `Baird/Services/IJellyseerrService.cs`, `Baird/Services/JellyseerrService.cs` (discover with studio/network filter)
- Modify: `Baird/NewUi/Adapters/ProviderData.cs` (new sources; scoped loads)
- Test: `Baird.Tests/NewUi/ProviderDataTests.cs`, `Baird.Tests/Services/JellyseerrDiscoverTests.cs`

**Interfaces:**
- Seerr: `GetProviderDiscoverAsync(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, int? companyId = null, CancellationToken ct = default)` — `companyId` adds `studio={id}` for movies and `network={id}` for tv. **Verify the parameter names** against the Jellyseerr source (`server/routes/discover.ts`) and record the result in the report. Keep the existing URL outputs unchanged when `companyId` is null.
- Sources (namespace `Baird.NewUi.Adapters`), all `IProviderRowSource`, each producing rows with the matching `ProviderRowKind`:
  - `Top10Source(HomeData home, IJellyseerrService? seerr)`: netflix → provider trending **tv** first 10; prime → `ServiceTrendingAsync` first 10; other providers → no row. Cards in rank order.
  - `LiveChannelsSource(HomeData home)`: from `home.OnNowAsync(now)`, channels whose name matches: iplayer `^(BBC|CBBC|CBeebies)`, itvx `^ITV`, channel4 `^(Channel 4|E4|More4|Film4|4seven)`; others none. Card kind stays Channel (OK plays live).
  - `BrandTilesSource()`: disney only → one row of `HomeCard(CardKind.Brand, "brand:<id>", <name>, …)` for Disney, Pixar, Marvel, Star Wars, National Geographic, Star (local, no network; `CardKind.Brand` added to `Records.cs`).
  - `CategoryPillsSource()`: iplayer only → one row of `HomeCard(CardKind.Category, "category:<slug>", <label>, …)` for Featured, Drama, Comedy, Documentaries, Films, Sport, CBBC, CBeebies.
  - Scoped loads: `ProviderData.RowsAsync(Provider p, ProviderScope? scope, …)` where `public sealed record ProviderScope(string Key, int? Genre, int? MovieCompany, int? TvCompany);` — a brand scope yields rows "Films" and "Series" (Seerr discover by provider + company), a category scope yields that genre's rows; Featured = no scope. Cache key includes the scope key.
  - Brand → TMDB ids: builder looks up and verifies on the owner's Seerr (`/api/v1/studio/{id}`, `/api/v1/network/{id}` or discover results); record them in a table in the report. A brand whose both lists come back empty → that brand page shows its empty message (no crash).
  - CBBC/CBeebies categories use the TMDB Family/Kids genres (movie 10751, tv 10762).

- [ ] **Step 1: Failing tests**

```csharp
[Fact] void DiscoverUrl_with_a_studio_and_a_network()                 // movie → "...&studio=3", tv → "...&network=2739"
[Fact] async Task Netflix_top10_is_the_first_ten_trending_series()
[Fact] async Task Live_channels_match_the_providers_channels()          // channels BBC One, ITV1, Channel 4, Dave → iplayer [BBC One], itvx [ITV1], channel4 [Channel 4]
[Fact] async Task No_matching_channels_means_no_live_row()             // Review Focus 5
[Fact] async Task Brand_scope_loads_films_and_series_for_that_company()
[Fact] async Task Scoped_loads_are_cached_separately()
[Fact] async Task Without_seerr_signature_rows_that_need_it_are_left_out() // Review Focus 5
```

- [ ] **Step 2:** Run `--filter "ProviderDataTests|JellyseerrDiscoverTests"` → FAIL.
- [ ] **Step 3:** Implement; register the sources in `NewShellView` where `ProviderData` is built (after the existing ones).
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: Top 10, live channels, brands and categories data"`

---

### Task 7: Signature-row visuals and actions

**Files:**
- Modify: `Baird/NewUi/Controls/Card.cs` (shapes `Ranked`, `Pill`; kinds `Brand`, `Category`)
- Modify: `Baird/NewUi/Screens/RowBrowser.cs` (row heights/steps for the new shapes)
- Modify: `Baird/NewUi/Screens/ProviderPage.cs` (actions; scoped pages; category switching)
- Modify: `Baird/NewUi/NewShellView.cs` (route `"provider"` pages with a `ProviderScope` param)
- Test: `Baird.Tests/NewUi/ProviderPagesTests.cs`

**Interfaces:**
- Card shapes: `CardShape.Ranked` = a poster (216×324) with its rank (1–10) drawn to its left in the skin's title font, ~260 px tall, outlined in grey (Netflix #8C8C8C) or the accent (Prime), total width 216+110; `CardShape.Pill` = text pill (height 56, padding 28, radius 28), lit = accent fill with ground-coloured text.
- Brand tiles: Wide-shaped, the brand's gradient (Disney #0B3D91→#1A5FD1, Pixar #0A6E8A→#21A3C4, Marvel #7A0B0B→#D42A2A, Star Wars #111→#3A3A3A, National Geographic #A88400→#FFCC00, Star #3A1C71→#D76D77) with the brand name centred in the body font (a brand logo image may replace the name if sourced in Task 1).
- Actions on a provider page: Top 10 / Trending / … cards as today (phase 1 rule); `CardKind.Channel` → play live (existing `ctx.Activate`); `CardKind.Brand` → `Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams(p.Key, scope), name))`; `CardKind.Category` → the page swaps the rows below the pill row for that category's rows (pill row stays, the chosen pill shows as selected), no navigation.
- `public sealed record ProviderPageParams(string ProviderKey, ProviderScope? Scope);` — `"provider"` PageRef params may be a bare key string (unscoped, from Home) or `ProviderPageParams`.
- A scoped page uses the same skin, header shows the brand name after the logo, no opening animation.

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaFact] async Task Netflix_top10_shows_ranked_posters_1_to_10()
[AvaloniaFact] async Task Ok_on_a_brand_tile_opens_the_brand_page_and_back_returns_to_the_tile()
[AvaloniaFact] async Task Ok_on_a_category_pill_swaps_the_rows_below_and_keeps_the_pills()
[AvaloniaFact] async Task Ok_on_a_live_channel_plays_it_and_back_returns_to_the_space()
```

- [ ] **Step 2:** Run `--filter ProviderPagesTests` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run (plus `RowBrowserTests|HomeScreenTests`) → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: Top 10, brand tiles, category pills and live channels"`

---

### Task 8: Opening

**Files:**
- Create: `Baird/NewUi/Screens/ProviderOpening.cs`
- Create: `Baird/NewUi/Playback/SoundPlayer.cs`
- Modify: `Baird/NewUi/Screens/ProviderPage.cs`, `Baird/NewUi/NewUiContext.cs` (`ISoundPlayer? Sounds`), `Baird/NewUi/NewShellView.cs` (wire `PwPlaySoundPlayer`)
- Test: `Baird.Tests/NewUi/ProviderOpeningTests.cs`

**Interfaces:**
- `public interface ISoundPlayer { void Play(string path); }`; `public sealed class PwPlaySoundPlayer : ISoundPlayer` — starts `pw-play <path>` if `pw-play` is on PATH, else does nothing; never throws, never blocks the UI thread.
- `ProviderOpening`: a full-screen control in the space's ground colour placed over the page on **first show of an unscoped provider page only** (never on Back, never on brand pages). Styles: NetflixN (red "N" in the title font scales 0.2→1 then zooms out, ~1.5 s, with `ProviderAssets.OpeningSound("netflix")`), Sparkle (Disney+ logo fades in with a light sweep, ~1.2 s), LogoFade (logo fades/scales in and out, ~0.9 s). Plays its sound via `ctx.Sounds` if the skin has one. Removes itself at the end. Any key while it shows ends it and is consumed (not passed to the page).

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaFact] async Task Opening_shows_on_first_entry_and_plays_netflix_sound() // fake ISoundPlayer records the tadum path
[AvaloniaFact] async Task Opening_does_not_show_again_on_back()                  // Review Focus 4
[AvaloniaFact] async Task A_key_skips_the_opening_and_is_not_acted_on()          // Ok during opening → no navigation; opening gone
[AvaloniaFact] async Task Brand_pages_have_no_opening()
[Fact] void PwPlay_missing_is_silent()                                            // PATH without pw-play → Play doesn't throw
```

- [ ] **Step 2:** Run `--filter ProviderOpeningTests` → FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit `"Provider spaces: branded opening"`

---

### Task 9: Whole suite and owner check on the TV

- [ ] **Step 1:** `dotnet format --verify-no-changes` and the full suite → pass (report failures with output).
- [ ] **Step 2:** Stop and ask the owner before installing on the Pi (installs restart Baird). With their go-ahead: install, then drive with keys and screenshot Home row 3, each of the six spaces (opening, header, hero, signature row), a Disney+ brand page, an iPlayer category, a live channel from ITVX, and the Back paths in Review Focus 1–3. Verify by looking at the screenshots.
- [ ] **Step 3:** Fix what looks wrong (legibility at TV distance, logo fit, font rendering) in follow-up commits.
