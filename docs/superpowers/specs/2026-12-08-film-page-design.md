# Film page: worth watching, more like this, play from…

Date: 2026-12-08. Status: approved by the owner 2026-12-08.

## Why

The film page is the series page with the series parts taken away: the bottom half (season tabs and episodes) is
hidden and nothing replaces it, the synopsis is cut to two lines (`ShowPage.cs:341`, a limit that only exists to leave
room for episodes), and a film usually ends up with two buttons, e.g. "Play on YouTube" and "Watchlist". The owner
finds it insufficient.

What the owner wants from a film page, in order:

1. **Decide whether it's worth watching**: learn a little about it.
2. **Find something similar.** This applies to series too.
3. **Choose where it plays, only when they want to.** Baird picking the best source is the point and stays; a
   long press on Play offers the choice.

## Goals

- A film page that reads as made for a film: full synopsis, the facts people use to decide (genres, running time,
  age rating, review score, director, main cast), and a **Trailer** button.
- A **"More like this"** row: the only row below the buttons on a film page; below the episodes on a series page.
- **Hold OK on Play** opens "Play from…", listing every place the title can play.
- Nothing new ever delays or blocks the Play button or the "where it streams" line.

## Non-goals

- Changing how Baird picks the best source, or how availability/requests are worked out (`ShowData`, `ShowActions`
  rules for Play/Request/Delete stay as they are).
- Facts, full synopsis or trailer on **series** pages (my call: the owner's series page is fine as is; only the
  "More like this" row is added there). Easy to extend later because the loader handles TV too.
- The phone remote's show page (my call: unchanged in this work).
- Saving the new information to disk.

## Anti-goals (would make this a failure even if it works)

- The page opening slower, hanging, or showing a spinner for longer because of the new information.
- An error toast or "couldn't load" message because Seerr's extra details didn't arrive. Missing details simply
  don't show.
- Making the viewer choose a source to play. Plain OK on Play still plays straight away.

## Constraints

- The show page's loading pipeline (`ShowData`, deadlines, `ShowStore`) has a history of hangs and is deliberately
  strict; this work must not touch it (owner chose approach 2 for that reason).
- TV, 1920×1080 at 10 ft, remote-only: ▴▾◂▸, OK, hold OK, Back. Arrow keys never open panels (owner's UX rule);
  hold OK is "actions" everywhere.
- Seerr is the only metadata source; a title with no Seerr reference (`CatalogueTitle.Seerr == null`) gets none of
  the new sections, and the page looks as it does today apart from the full synopsis.

## Approaches considered

1. **Add the fields to the existing Seerr status call in `ShowData`.** One request, saved with the show so reopening
   is instant. Rejected: changes the fragile loading pipeline and the on-disk store format.
2. **A separate loader for the extra information (chosen by the owner).** A new adapter fetches the details and the
   recommendations from Seerr when the page opens; each section appears when its answer arrives; an in-memory cache
   makes reopening within a session instant. Cost: Seerr is asked about the same film twice (local, cheap), and
   details take a moment the first time after a restart.
3. Use Jellyfin's metadata for library films and Seerr for the rest. Dropped: two sources for the same fields, and
   most titles worth deciding about aren't in the library yet.

## Design

### What the viewer sees (film)

```
 Arrival                                                        
 2016   Film · 1 h 56 min   12A   ★ 7.6                         
 ▤ On Jellyfin · also on Netflix                                
 Sci-fi · Drama · Mystery                                       
 Directed by Denis Villeneuve                                   
 Amy Adams, Jeremy Renner, Forest Whitaker                      
 Full synopsis, wrapping over as many lines as it needs (capped  
 so the buttons stay on screen)…                                
 [▶ Play]  [▶ Trailer]  [On TV …]  [Watchlist]  [Delete…]        

 More like this                                                 
 [poster] [poster] [poster] [poster] [poster] [poster] …        
```

- **Meta line**: year, "Film · 1 h 56 min" (running time from Seerr when the source didn't give one), UK age
  rating, and TMDB's score as "★ 7.6" (omitted when TMDB has fewer than a handful of votes; builder picks the
  threshold).
- **Genres**, **director**, **up to three main cast**: one line each, each omitted when unknown. They fade in when
  the details arrive; the layout above them doesn't jump (they're below the "where" line, and the synopsis and
  buttons move down once, which is acceptable; builder may reserve space if it looks better).
- **Synopsis**: films show it in full. Cap at a generous number of lines (around 6) with an ellipsis so the buttons
  and the start of "More like this" always fit on screen. Series keep the two-line cap.
- **Trailer button**: after the Play/Request button, only when Seerr lists a YouTube trailer. Plays the trailer in
  the normal player (a YouTube watch URL, as YouTube cards already play via mpv); Back returns to the film page.
  Works inside a provider page too (it's not a "play from elsewhere" for the film itself).
  My call: a trailer is **not** saved to watch history and never appears in Continue watching. Today every mpv play
  goes through `HistoryWriter.SaveAsync` (`NewShellView.cs:72`), with only phone links excluded, so the trailer needs
  the same kind of "not tracked" marker.
- **More like this**: a row of poster cards (the Discover row's card style), up to 20, from Seerr's
  recommendations for the title, falling back to Seerr's "similar" list when recommendations are empty. Hidden
  when both are empty or failed. ▾ from the buttons moves to it, and the page lifts so the lit card is fully on
  screen (as the episodes row does). OK opens that title's page (as a Discover card does); hold OK opens the item
  actions, as everywhere. Inside a provider page, the row is shown the same way (my call; its cards open normal
  pages, not provider-scoped ones).

### Series

Unchanged except for a **"More like this"** row below the episodes (▾ from the episodes). Series recommendations
come from Seerr's TV recommendations/similar.

### Hold OK on Play: "Play from…"

- On the Play/Resume button, hold OK opens a choice list titled "Play {name} from…" with one entry per source in
  `CatalogueTitle.Sources` (already best-first): label is where (Jellyfin shown as "Your library"), sublabel shows
  resume position/progress when there is one. Choosing one plays that source, exactly as Play would have for it.
- Shown even when there's one source, so the long press always explains where it plays.
- Holding OK on Play used to open the title's item actions, which include "Play from the start", the watchlist and
  "Delete from the server…" (`CardActions.cs`). Those must still be reachable from the long press, because a film page
  can have Play as its only button. Owner agreed: after the sources, a separator, then **"Play from the start"** (only
  when part-watched) and **"More…"** (opens the usual item actions). Each source entry resumes where the viewer left off.

  ```
   Play Arrival from…
     Your library         Resume from 42 min
     Netflix
     YouTube
     ─────────
     Play from the start
     More…
  ```
- Inside a provider page, the list shows every source, with the provider's own copy first and the others labelled
  the way that page already labels them ("From your library", "On BBC iPlayer"). My call: the list is about choosing,
  so hiding sources would defeat it.
- `SearchAndShowTests.cs:648` (hold OK on Play opens item actions) is rewritten to match.
- Hold OK on any other button keeps today's behaviour (the title's item actions).
- For a series, the Play button plays an episode; hold OK on it opens "Play from…" for that episode only if the
  episode data has more than one source. Today an `Episode` has a single `Source`, so (my call) for series hold OK on
  Play keeps today's item actions. This feature is films-first.

### The loader

- New adapter in `Baird/NewUi/Adapters/` (e.g. `TitleAbout`), reached through `NewUiContext` like `Shows`.
  Separate from `ShowData`; it never feeds `ShowDetails`.
- New `IJellyseerrService` calls:
  - details: `GET api/v1/movie/{id}` / `api/v1/tv/{id}`, parsed into a new record: genres, runtime, vote average and
    count, UK certification (movie: `releases` → GB release dates' certification; TV: `contentRatings` → GB),
    director(s) from `credits.crew` (job "Director"; for TV, "created by"), top-billed cast from `credits.cast`
    (by `order`), and the first YouTube trailer from `relatedVideos` (type "Trailer", else "Teaser").
    The builder should confirm the field names against the owner's Seerr instance.
  - recommendations: `GET api/v1/{movie|tv}/{id}/recommendations?page=1`, else `/similar?page=1`, parsed with the
    existing search-result parser.
- Details and recommendations are fetched in parallel, each independently: each section appears when its own
  answer arrives.
- Each call has its own timeout (builder picks; a few seconds) and is cancelled when the page closes. Failure is
  logged and the section stays hidden. No retries beyond the next time the page opens.
- In-memory cache keyed by Seerr media type + TMDB id, for the life of the process (or a long expiry; builder's
  call), holding successful answers only.

### Where it lands in code

- `ShowPage.cs`: synopsis cap by kind; new meta/facts lines; new row kind for "More like this" in `_rows`;
  hold-OK on Play; the Trailer button.
- `ShowActions.cs`: a `Trailer` action kind placed after the primary action, given the trailer when known, so the
  button order stays decided in one place.
- `JellyseerrService` / `IJellyseerrService`: the new calls and parsers.
- The recommendations' cards reuse the Discover card shape (`HomeData.DiscoverAsync`), so opening one goes through
  the existing `tmdb:{type}:{id}` path.

## Testing

- Parser tests with saved Seerr JSON (movie and TV): genres, runtime, certification, director, cast, trailer;
  missing fields give nulls, not exceptions.
- Loader: caches successes, not failures; a timeout leaves the section empty; cancelled with the page.
- Show page (headless, in `FilmPageTests`): full synopsis on films, two lines on series; facts lines appear after
  the details arrive; Trailer button present only with a trailer; "More like this" row present and navigable, hidden
  when empty; hold OK on Play opens "Play from…" listing every source and plays the chosen one; plain OK still plays
  the best source; the page's `Loaded` doesn't wait for the new information.
- On the Pi: check the page on the TV itself (screenshot or ask the viewer), not just the test output.

## Left to the builder

- Exact typography, spacing, fade-in, and whether to reserve space for the facts lines.
- Score vote-count threshold, synopsis line cap, timeouts, cache expiry.
- Names of the new types and adapter.
