# Provider pages: "open Netflix" from Home (design)

## Intent and why
The owner's wife won't use Baird because she "just wants to open Netflix and Disney". The fact that Baird already plays
both doesn't matter to her: she browses one service at a time, as every smart TV does. So Home gets a row of round
provider icons; OK on one opens a page that looks and feels like being "in" that service, built on Baird's own
browsing and playback. That it is really a provider-specific Baird page needn't be obvious.

Success: she picks Netflix or Disney+ from Home, browses, plays something, and Back takes her back to where she was
browsing, without anyone explaining Baird to her.

## Goals
- **Home row 3: provider icons.** Circular icons, in this order: Netflix, Disney+, BBC iPlayer, ITVX, Channel 4. Rows
  become: Continue watching, On now, **Providers**, Your watchlist, Downloads, Discover.
- **The five per-service trending rows come off Home.** Their content moves into the provider pages.
- **Provider page.** OK on an icon opens a page for that service, themed to it (Netflix: black and red; Disney+: dark
  blue gradient; the others in their brand colours). It shows as much of the service's own recommendations as can be
  had: continue watching, recommended for you, trending, categories. Back returns to Home.
- **Overlay shows the provider.** While a video from a service plays, the playback overlay shows that service's round
  icon (replacing today's grey service-name text at `PlaybackOverlays.cs:174`), so she knows she's still "in Netflix".
- **Back from the video returns to the provider page** (and the show page if she went through one), with the card she
  played from still lit, not to Home.

## Non-goals
- Not a pixel copy of the services' UIs. Their colours and logos, Baird's layout and controls.
- No change to how playback works (browser engine for Netflix/Disney+/ITVX/C4, mpv for iPlayer).
- The remote/controller problem is separate (CEC with the TV remote, phone remote) and is not part of this.

## Anti-goals (failure even if it "works")
- Her first look at the Netflix page shows nothing of *her* Netflix and feels like a generic list. (Mitigated by phase 2;
  the owner won't show her until at least Netflix's real rows are in.)
- Choosing something on the Netflix page and it plays from somewhere else (Jellyfin, a download) without her choosing
  that. Inside a provider page, that provider is the source.
- Home gets slower, or returning to Home or a provider page sets off a burst of requests (see the home-return stall fixed
  in ce6ff50).
- A provider page that fails to load shows an error wall. A failing row is left out; an empty page says so plainly.

## Constraints
- Seerr must be configured for the TMDB rows (as Home's Discover is today).
- Netflix's and Disney+'s own data needs their signed-in browser sessions (as search does today). Account rows must
  never trigger a login prompt or block the page; no session means no account rows.
- Pi 5 performance: icons and themed backgrounds are static (no video or heavy animation behind the page).
- Tests alongside the existing `HomeDataTests`/`HomeScreenTests`/`NavigatorTests`.

## Approaches
- **A. Real account data first:** spike Netflix's and Disney+'s home feeds (and the public iPlayer/ITVX/C4 APIs), then
  build the pages on them. Most convincing; slowest; nothing to show if a spike fails.
- **B. TMDB only:** pages from Seerr discover-by-provider (Trending, New, genres) plus Baird's own history for that
  service. Fast and dependable; not "her" Netflix.
- **C. (chosen) B now, A layered on:** build icons, themes, overlay, Back and pages on TMDB data; each page is a list of
  rows from row sources, so real account rows slot in at the top as spikes succeed and TMDB fills the rest. A failed
  spike leaves that page working. Chosen so the "app" feel can be judged early without betting on the hard part.

## Design

### Providers (one definition)
One list of providers, used by Home's icon row, the provider page, and the overlay: id/key, display name, Baird source
name(s) it matches (`ServiceOf(card.Source)`: "Netflix", "Disney+", "BBC iPlayer", "ITVX", "Channel 4"), TMDB watch
provider id (from `HomeData.ServiceRows`: 8, 337, 38, 54, 103), theme (background, accent), and icon. Icons are bundled
assets (not fetched at run time), circular.

### Home
- Row 3 is the providers row: circle-shaped cards, one per provider, no network needed to draw it. The hero for a lit
  provider icon says what it is (e.g. "Netflix" and a line like "Films and series on Netflix").
- OK opens `PageRef("provider", <provider key>, <name>)`.
- The service trending rows (`HomeData.ServiceRows` loop in `HomeScreen.LoadRowsAsync`) are removed from Home.

### Provider page
- A new screen created by `CreatePage` for `"provider"` pages, using Home's row-and-hero layout (hero describing the lit
  card, rows below, same focus and paging behaviour) over the provider's themed background, with the provider's logo
  at the top. Itemactions (long-press/menu) work as on Home.
- Rows come from **row sources**, each returning zero or more titled rows of `HomeCard`s; rows with no cards are
  skipped; sources load in parallel and a slow or failing source doesn't hold up the others.
- **Phase 1 sources (all providers):**
  - *Continue watching*: Baird's own Continue watching filtered to this provider's source.
  - *Trending*: Seerr discover by provider (existing `GetProviderTrendingAsync`), films and series.
  - *New*: Seerr discover by provider ordered by release date (my call; builder may drop it if Seerr can't do it).
  - *Genre rows*: a handful of Seerr discover-by-provider-and-genre rows (e.g. Comedy, Drama, Crime, Documentary,
    Kids & family, Action), my call on the list; builder may tune per provider.
- **Phase 2 sources (spikes, then built):** Netflix's own home rows (continue watching, My List, recommended,
  "Because you watched…", Top 10) via its internal API in the signed-in session (as `NetflixSearch` does); Disney+'s
  home collections and continue watching (as `DisneySearch`); iPlayer, ITVX, Channel 4 public home/category feeds.
  Account rows go above the TMDB rows; a TMDB row that duplicates one (e.g. two "Trending") is dropped.
- Cached in memory per provider (like the trending cache, ~30 min) so Back to a provider page doesn't refetch.

### Staying "in" the provider
- Choosing a title on a provider page opens the existing show page, but **told which provider it came from**: the
  provider's source is ranked first and is what OK/Play uses; other sources remain listed lower on the page. The show
  page carries the provider's theme (background and accent) so she doesn't visibly leave "Netflix". (My call: needed
  for the anti-goal about playing from elsewhere.)
- Account-row cards (phase 2) that already know the provider's own id play directly or open the show page the same way.
- **When the provider's copy can't be found** (TMDB's watch-provider data is stale, or name matching misses): the show
  page falls back to the next source, and says so on the button ("Play from your library", "Play on BBC iPlayer"), so
  she can still watch and nothing is hidden. Cards are **not** pre-checked against the provider (that would be a burst of
  searches per page). (Owner's decision.)
- **Baird's download features are hidden inside a provider:** no "get"/"requested" badges on provider-page cards, and no
  request actions or library/download status on a show page opened from a provider. They stay everywhere else.
  (Owner's decision.)

### Unusable services
- Provider icons always show, signed in or not, and the row needs no network. Playing from a service that isn't signed
  in uses that service's existing sign-in flow (e.g. Channel 4's "Press OK to sign in"); account rows (phase 2) are
  simply absent without a session. If Seerr isn't configured, a provider page has only its Continue watching row, or an
  "Nothing to show from <provider> yet" message when that's empty. (My call.)
- Netflix and Disney+ plays already save Baird history (`PlaybackController.SaveCurrent` doesn't exclude browser
  engines), so phase 1's per-provider Continue watching is real from day one.

### Back
- `Navigator` already keeps the pages a video was started from and Back from the video restores them. Required: the
  provider page (and show page) come back with the same card lit and rows scrolled as when she left. Builder to check
  whether the shell re-creates pages on return and, if so, keep the screen instance or restore its position.

### Overlay
- When the playing card's service matches a provider, the overlay shows that provider's round icon (small, beside the
  title row) instead of the service-name text. Other sources (Jellyfin, YouTube, live TV) are unchanged.

## Phasing
1. Providers list + icons; Home row 3 and removal of service rows; provider page with phase-1 sources and themes;
   provider-aware show page; overlay icon; Back position restore.
2. Spike Netflix home rows → build the Netflix account source. Then Disney+, then the public iPlayer/ITVX/C4 feeds.
   Each spike's findings go in `docs/` like the earlier spikes.

## Left to the builder
Exact theme colours and icon art; hero text for icons; genre list and row counts; Seerr params for "New" and genres;
whether Back restoration keeps the instance or restores position; caching details; tests.
