# Search in a fixed order

Date: 2026-12-09. Status: agreed with the owner 2026-12-09 (mockup "search-order"; "do the reordering").

## Why

The owner can't predict where things appear in search. Today the TV shows Channels · Top result · Shows and films ·
On TV, the phone shows Top · Channels · Shows & films · On TV, and "Top result" can be a channel, a film or a guide
listing — it pulls a channel out of the Channels row (which then may vanish) and changes as sources answer. YouTube
videos *about* a title sit in the same row as the title ("Mission Impossible" → stunt compilations beside the film).

The owner's model: there are four kinds of thing — **Live** (TV and radio channels), **On demand** (Jellyfin, iPlayer,
Netflix, Disney+, ITVX, Channel 4), **guide listings** (may be on nowhere else), and **YouTube** (overlaps on-demand
but is full of other material).

## Design

- Search results are four sections, always in this order, on the TV and the phone alike, each shown only when it has
  something: **Live** · **On demand** · **On TV** · **YouTube**.
  - Live = today's channel hits (TV + radio stations, mixed, best match first).
  - On demand = today's title hits whose sources aren't only YouTube (`CatalogueSearch.OnYouTube` false), plus
    Seerr-only titles (requestable), ranked as today.
  - On TV = today's guide listings.
  - YouTube = titles found only on YouTube, ranked by match.
- **No "Top result".** `SearchResults` drops `Top`; nothing is lifted out of its section. The TV search screen loses
  its Top/hero section; the cursor starts on the first card of the first section shown.
- Section titles exactly: "Live", "On demand", "On TV", "YouTube" (TV); the phone uses the same words.
- Unchanged: the empty-query screen (Browse / Recent searches / Popular to request), Downloads, progressive arrival of
  sources (rows fill as sources answer, in their fixed place), the digits rule (a number typed lists channels).
- `CatalogueSearch.FindProgrammeAsync` (which used `Top`) keeps its behaviour: best non-episode title whose name
  matches, series preferred when the programme has an episode title.

## Non-goals

Changing ranking within a section; changing what counts as a match; the show page; the Downloads tag.

## Approaches

Only one sensible way: reshape `SearchResults` and the two renderers. (Keeping Top but placing it inside its own
section was rejected — it still reorders cards as sources answer.)

## Plan (one task)

Files: `Baird/NewUi/Model/Catalogue.cs` (`SearchResults(string Query, IReadOnlyList<SearchHit> Live, IReadOnlyList<SearchHit> OnDemand, IReadOnlyList<SearchHit> OnTv, IReadOnlyList<SearchHit> YouTube, IReadOnlyList<string>? Pending)` — rename `Channels`→`Live`, `Titles`→`OnDemand`, add `YouTube`, drop `Top`); `Baird/NewUi/Adapters/CatalogueSearch.cs` (`Assemble`, `FindProgrammeAsync`); `Baird/NewUi/Screens/SearchScreen.cs` (sections; remove the Top shape/hero if unused elsewhere); `Baird/NewUi/Remote/PhoneApp*.cs` + `Baird/Resources/phone-app.js:~292-299` (groups `live`, `onDemand`, `onTv`, `youTube` in that order); every test using `.Top`/`.Titles`/`.Channels`.
Tests (write first): `Search_sections_come_in_a_fixed_order` (a query matching a channel, a film, a listing and a YouTube video → Live, OnDemand, OnTv, YouTube each hold exactly their kind); `YouTube_only_titles_never_sit_with_on_demand` ("mission impossible": film in OnDemand, "Every Mission Impossible stunt" in YouTube); `A_single_channel_match_stays_in_Live` (previously lifted to Top); `Rows_keep_their_place_as_sources_answer` (Assemble with pending sources then complete: section order unchanged); TV `SearchScreen` section titles in order; phone JSON keys/order; `FindProgrammeAsync` existing tests still pass.
Commit: "Search: Live · On demand · On TV · YouTube, in that order everywhere; no Top result".
