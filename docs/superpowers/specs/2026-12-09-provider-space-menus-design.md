# Provider spaces: working menus and hero buttons (short design)

Follows `2026-12-08-provider-spaces-design.md`. Owner (2026-12-09): the spaces' menu words (Home, TV Shows, Films, My List…)
and the hero's buttons ("▶ Play", "More info", "+ Add"…) look choosable but aren't — confusing. Option A chosen: make them
real; drop the words that have nothing behind them.

## Goals
- **Focus path, like the Netflix TV app:** ▴ from the first row lights the hero's buttons; ▴ again lights the menu; ▾ goes
  back down. ◂ ▸ move along the buttons / menu. Back from the buttons or menu returns to the first row (one more Back leaves
  the space as today).
- **Hero buttons are real** and describe the lit title (the card lit when you pressed ▴):
  - "▶ Play" / "▶ Watch now" / "▶ Play S1 E1" → the same as OK on that card (play it, or open its page if it needs one).
  - "More info" / "ⓘ More info" → its show page inside the provider.
  - "+ Add" / "＋ Watchlist" → add to (or remove from) the Baird watchlist; the label shows "✓ Added"/"✓ In watchlist" when it's on.
  - Over a brand tile or category pill there are still no buttons (▴ goes straight to the menu).
- **Menu words are real** (owner-approved table); each opens a page inside the space (pushed; Back returns to the menu
  word), except Home (lights the first row) and Search:

| Space | Words → what they open |
|---|---|
| Netflix | Home · TV Shows (series only) · Films (films only) · My List (Baird watchlist, Netflix titles) |
| Disney+ | HOME · SEARCH (Baird search, Disney+ results only) · WATCHLIST · ORIGINALS (Disney+ network's own series) · MOVIES · SERIES |
| ITVX | Home · Live (ITV live channels) · Categories (the category pills page) · Box sets (series only) · My ITVX (watchlist) |
| Channel 4 | Home · Box sets (series only) · Categories (category pills page) · Live (Channel 4 live channels) — "Coming soon" removed |
| Prime Video | Home · Films · TV shows — "Live TV" and "Subscriptions" removed |
| BBC iPlayer | unchanged (its category pills are its menu) |

- A menu page uses the space's skin and header (logo + the word as the page name) and the same rows/tiles; empty → "Nothing
  in My List yet" style message. Watchlist pages list the Baird watchlist's titles whose source is that service.
- Search inside a space: the Search place's screen, opened as a page inside the space, showing only that service's results
  (titles whose sources include the service); its header carries the space's logo.

## Non-goals
- No new services, no account data (phase 2), no Prime playback.
- No search typing changes beyond filtering results to the service.

## Constraints
- Phase 1/2 rules inside a provider stand (no request/download/library features; provider's copy first).
- Back is a stack (spec §5). Pi 5: no extra work on key-hold (the buttons row is part of the existing hero; no rebuild per
  ▴/▾ beyond restyling focus).
- Home unchanged.

## Approach
Menu items and hero buttons become focusable rows owned by `ProviderPage` (above `RowBrowser`'s rows), not by `RowBrowser`
(Home has neither). Menu destinations reuse `ProviderScope` pages (MediaType for TV/Films/Box sets, company for Originals,
kind-only scopes for Live and Categories, a watchlist scope) — one page type, one Back behaviour. Search reuses
`SearchScreen` with a service filter.
Rejected: putting the menu in the Shell's tab bar (it's the space's own chrome, and Back semantics differ).

## Left to the builder
Exact focus styling (each skin's accent/ring), Disney+ Originals' TMDB network id (Disney+ 2739, verify), how SearchScreen
takes the filter, test layout.

## Revision 2026-12-10: requests inside a provider (owner)
Replaces "no request features" in Constraints, for requests only (downloads, library status and deleting stay out):
- **Heroes:** no Request pill on any hero (Prime's included). Prime has no playback yet, so its "▶ Play" on a title it can't
  play already opens the title's page (OK on the card does), never a dead button.
- **Title page inside a provider:** nothing can play it (no service or library copy, once checking settles) → "Request…" is
  the only button, when Seerr can take it (it knows the title and nothing of it is in the library or asked for); a title
  already asked for shows its "Requested"/progress button instead. Something plays it → Play stays first (the provider's copy
  first, others say where) and "Request…" is the alternative right after it, and in Hold OK on Play's "Play … from…" sheet.
  The line under the title, season tabs and episode tiles still show no library/download status.
- **Hold OK on any tile in a space** (not brand tiles or category pills) opens its options (`itemactions-provider`, the
  ItemActions overlay's inside-a-provider variant): Play on the service, the other places it plays, More info, Add to /
  Remove from watchlist, Request… (same rule); Continue watching's also keep Forget this. Tiles still carry no badges.
