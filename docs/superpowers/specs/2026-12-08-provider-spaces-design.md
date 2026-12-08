# Provider spaces, real logos, stack Back (design)

Follows `2026-12-07-provider-pages-design.md` (phase 1, merged 29d4bc1). Mockups the owner approved ("very nice, let's
give it all a try"): `docs/superpowers/specs/2026-12-08-provider-spaces/mockup.html` (an HTML fragment; open it in a
browser — styling is inline, pictures load from TMDB). The six logos (300×300 PNG) are beside it.

## Intent and why
The owner's wife wants to "open Netflix" and feel she is in Netflix. Phase 1's provider pages are Baird pages with a
small icon, partly hidden under the "Back to Home" chip; nothing else says Netflix. This makes each provider page a
**space** that looks and behaves like that service's own TV app (colours, logo, menu words, hero, tile shapes, signature
rows, a branded opening), uses the services' **real logos**, adds an **Amazon Prime Video** space (look only), and makes
**Back** behave like a stack so she always returns to the tile she came from.

Success: she opens Netflix from Home, recognises it as Netflix without being told, browses, plays, and Back takes her
back through exactly where she was.

## Goals

### 1. Real logos
- Use the services' square app icons from TMDB (via Seerr's watch-provider list), bundled as app assets (not fetched at
  run time). Paths (TMDB `/t/p/w300` + path): Netflix `/rK1KljqmbvO9HQa1PBFLILWah72.png`, Disney+
  `/5eZ872CghnHFLB1j8grszbrx0dx.png`, BBC iPlayer `/vi6XJCpJ9GpAPD3rDSRzMC812Z.png`, ITVX `/nIViE3wOPV5Jyv45T7hetHyG6iS.png`,
  Channel 4 `/kMT8p43W3BsXBe9mqCIPDNepser.png`, Prime Video (TMDB id 9) `/gMZdpavHmxFNnLpMHwVxfqeux2g.png`.
- In a circle the logo is drawn at ~86% of the diameter, centred, over the logo's own background so nothing touches the
  edge (checked: Disney+, iPlayer and Prime clip when cropped full-bleed). Disney+ and iPlayer have gradient backgrounds:
  fill the circle with the same image scaled to cover, then the 86% logo on top.
- Used everywhere a provider icon appears today (Home row 3, provider page, show page inside a provider, playback overlay)
  and replaces `ProviderIcon`'s drawn marks.
- Wordmarks for headers where the space uses a wordmark (Netflix "NETFLIX", Prime "prime video", ITVX "itvX"): real logo
  images (e.g. Wikimedia Commons SVG/PNG, rasterised and bundled) where obtainable; the builder may fall back to the app
  icon if a clean wordmark can't be sourced.

### 2. Provider spaces (per-service look)
One `ProviderPage`, styled by a per-provider **skin**. Each space has: the service's logo (wordmark or icon) **top-left
where the Back chip sits** (the Back chip is not shown on a provider page; Back still works), followed by its menu words
as decoration (not focusable in this phase); its colours and fonts; its hero style; its tile shape and focus style; its
row names; and its signature rows. Per the mockups:

| Space | Ground / accent | Hero | Tiles / focus | Signature rows |
|---|---|---|---|---|
| Netflix | #141414 / #E50914 | full-bleed backdrop fading to black on the left and bottom; eyebrow red "N" + "SERIES"/"FILM"; title in a tall condensed bold face; meta "NN% Match" (green), year, rating box; white "▶ Play" + grey "ⓘ More info" pills (decorative; OK on the lit card is the action) | 16:9, 4 px radius, white ring + small lift; red progress bars | "Continue Watching", "Top 10 TV Shows in the UK Today" (big outlined numbers beside posters), "Trending Now" |
| Disney+ | navy radial gradient (#1f2a4d → #040714) / white | rounded banner (8–10 px radius) with soft shadow, carousel dots | 16:9, 8 px radius, shadow; white ring + lift + glow | brand tiles: Disney, Pixar, Marvel, Star Wars, National Geographic, Star — each opens a row/page of that brand's titles |
| BBC iPlayer | #0D0D0D / #FF4C98 | split: picture left (pink underline), text right with pink "NEW SERIES" label and pink Play pill | 16:9 square corners, pink ring; pink progress | category pills (Featured, Drama, Comedy, Documentaries, Films, Sport, CBBC, CBeebies) that switch the rows below; a BBC channels row (live channels from TvHeadend) |
| ITVX | #0A0A17 / #DEEB52 | full-bleed with left fade; "BOX SET" label; pill "▶ Watch now" | 16:9, 6 px radius, yellow-green ring | "Live now": ITV channels (ITV1, ITV2, ITV3, ITV4, ITVBe) with what's on and progress, from TvHeadend |
| Channel 4 | #000000 / #AAFF89 | full-width picture, green eyebrow ("STREAM THE WHOLE SERIES"), square green Play | big 16:9 square-corner box-set tiles, green ring | "Box sets" (larger tiles); Channel 4 live channels if present in TvHeadend |
| Prime Video | #0F171E / #1A98FF | full-bleed with left fade; "prime ✓ Included with Prime"; white Play + grey Watchlist | 16:9, 8 px radius, white ring + lift; blue progress | "Top 10 in the UK" (blue outlined numbers) |

Rows come from phase 1's row sources (Continue watching for that service, Seerr Trending/New/genres), renamed and
reshaped per skin; the new signature rows add sources:
- **Top 10**: the provider's Seerr trending, first 10 (TV for Netflix's "Top 10 TV Shows"; mixed for Prime), shown as
  posters with numbers.
- **Disney+ brand tiles**: each tile opens a **brand page** in the Disney+ skin (a pushed page; Back returns to the tile)
  listing that brand's titles **that are on Disney+**: Seerr discover filtered by studio (movies) / network (tv) **and**
  watch provider 337, region GB — not the bare studio/network endpoints, which return the whole studio's catalogue
  (much of Marvel/Lucasfilm in the UK is elsewhere). The builder verifies Seerr's filter parameter names (e.g.
  `studio`, `network` alongside `watchProviders`) and the brand → TMDB ids (e.g. Pixar studio 3, Marvel Studios 420,
  Lucasfilm 1, National Geographic). Cached like the other Seerr rows. (My call: page, not in-place swap, to match the
  Disney+ app and the stack Back.)
- **Live channel rows** (iPlayer, ITVX, Channel 4): the existing TvHeadend channels filtered by name (BBC …, ITV…,
  Channel 4/E4/More4/Film4), with what's on now and progress, as in Home's On now; OK plays the channel live.
- **iPlayer category pills**: a focusable row of pills; choosing one replaces the rows below with that category (genre
  rows from Seerr discover by provider + genre; CBBC/CBeebies may use the Kids genre).

### 3. Opening
Entering a space plays a short branded opening (~1.5 s): Netflix's red N animating in, with the "ta-dum" sound; Disney+
a sparkle/shine over its logo; the others a quick logo fade/scale. Any key skips it. Played sounds are short bundled
clips, played on the Pi via `pw-play` (present on the Pi) or the existing mpv; no sound for services without a
recognisable one. Never plays when returning to a space with Back (only on entry from Home).

### 4. Amazon Prime Video (look only)
A sixth provider: Home icon after Channel 4, and a Prime space with Seerr rows (TMDB provider 9). **No playback
integration** — another agent will build the Prime provider. Show pages opened from it prefer service "Prime Video";
until that provider exists they fall back as usual ("Play from your library", or "Not on Prime Video right now").

### 5. Back is a stack
- Opening a page or playing something pushes; Back pops one step and lands on the **tile it came from** (same card lit).
- Back at a video returns to wherever it was started: the provider space/page stack, a show page, the guide (on that
  programme), Search, or Home — with that tile lit. This replaces both phase 1's provider-only rule and main's e226669
  "Back goes Home, Back again returns to the video".
- Top-bar tabs (Home, Live TV/guide, Search, Settings) are branches, not pushes: switching tab starts a new stack from
  that tab, and Back from any tab's bottom goes **straight to Home** (no intermediate "light the tab bar" step) — owner:
  "back through tabs at the top should always take me back to the home page".
- Each start of a video records where it was started from; going back to a playing video from somewhere else (e.g. OK on
  Home's Continue watching card for the film started in Netflix) is a new start from *there*, so Back then returns there
  (Home, that card lit). Only the stack that led to the current playback is kept; earlier stacks are not resurrected.
  (My call, from the owner's "back is where I've just come from".)
- Back on Home moves focus to the first card of Continue watching (when something is playing, that card is the playing
  item, so OK returns to the picture). Back with that card already lit does nothing.
- Starting a video while one is playing (channel up/down, number entry, next episode) does not change where Back goes.

## Non-goals
- No Prime Video playback or account integration.
- No phase 2 account data (her own Netflix rows) in this piece.
- Services' menu words are decoration; no separate TV Shows/Films/My List screens.
- Not a pixel copy of each app's layout.
- Licensing: this is a personal, non-commercial project (owner), so the services' own logos, wordmarks, fonts and
  sounds may be bundled. Use each service's own typeface where it can be obtained (e.g. Netflix Sans, Disney+'s
  typeface, BBC Reith Sans for iPlayer, ITVX's typeface, Channel 4's typeface, Amazon Ember for Prime), bundled as app
  fonts; fall back to a close font (e.g. Bebas Neue for Netflix's condensed titles, Instrument Sans otherwise) only
  where a service's font can't be found.

## Anti-goals
- She can't tell which service she's in, or the space feels like Baird with a tint.
- Back lands somewhere she didn't come from, or loses the card she was on.
- The opening becomes annoying: it must be short, skippable, and never replay on Back.
- Pi 5 slows: skins are static colours/gradients and images; the opening is a single short animation; no video
  backgrounds, no continuous animation.
- Home gets slower or bursts requests (Home's row 3 is still local assets).

## Constraints
- Phase 1 behaviour inside a provider stands: provider's copy first, labelled fallback, no Seerr request/download/library
  features.
- Seerr caching rules from phase 1 apply to new sources (30-min cache, single-flight, ≤4 discover calls in flight).
- Logos and sounds are bundled assets; nothing fetched at run time to draw a space's chrome.
- Tests alongside existing `NewUi` tests; `dotnet format` clean.

## Approaches
- **A. (chosen) One provider page + data-driven skins + reusable signature-row components.** A skin is data (colours,
  fonts, logo, menu words, hero style, tile shape/focus, row names, signature rows); signature rows (Top 10, brand tiles,
  live channels, category pills) are components any skin can use. New services (Prime) are mostly a new skin.
- B. A separate screen per service: maximum freedom, six copies of focus/Back/loading logic. Rejected.
- C. Render spaces as web pages in the existing browser engine: matches the HTML mockups exactly, but remote/focus,
  Back and Pi performance get harder. Rejected.

## Left to the builder
Exact sizes/positions (follow the mockups at 1920×1080), font sourcing (owner prefers the services' own), wordmark sourcing, brand TMDB ids,
channel-name matching rules, sound clips and the animation details, how skins are expressed in code, test layout.

## Known follow-ups carried from phase 1
Reopen-within-30-min lights Trending instead of Continue watching (fix as part of this work, since the Back/landing rules
change anyway); owner to see it on the TV.
