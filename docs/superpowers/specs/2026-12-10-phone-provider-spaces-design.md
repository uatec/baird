# Provider spaces on the phone remote (design)

Follows the TV provider spaces (`2026-12-08-provider-spaces-design.md`, `2026-12-09-provider-space-menus-design.md`
incl. its "Revision 2026-12-10" on requests). Mockup the owner approved ("Great"):
`docs/superpowers/specs/2026-12-10-phone-provider-spaces/mockup.html` (built by `gen_mockup.py` beside it; real logos
and fonts embedded, artwork from TMDB). It shows phone Home with the Apps row, Netflix, Disney+ and a title page inside
Netflix.

## Intent and why
The owner's wife won't use Baird unless she can "just open Netflix and Disney". The TV now has provider spaces that look
like each service's app. She also picks things from the sofa on her phone (the phone web remote, `Baird/Resources/
phone-app.js`), which today has no notion of services at all. This brings the same spaces to the phone, in each
service's **phone-app** look, so she can open Netflix on her phone, recognise it as Netflix, pick something, and it
plays on the TV.

Success: on the phone she taps Netflix, browses Netflix-looking rows, taps a title, taps Play, and it plays on the TV
from Netflix. Back on the phone retraces her steps.

## Goals
1. **Apps row on phone Home.** Phone Home today copies the TV Home rows but drops the "Apps" row
   (`PhoneApp.Browse.cs` `NotOnPhoneHome`). Show it instead, **first**, as round logo icons (62 px circles, the TV's
   real logos, name underneath), all six services in `Providers.All` order. Tapping one opens that service's space.
2. **A space per service** (Netflix, Disney+, BBC iPlayer, ITVX, Channel 4, Prime Video) on the phone, drawn by the
   phone app in that service's phone-app style, using the TV's data:
   - the same rows the TV space shows (`ProviderData.RowsAsync` — Continue watching for that service, Top 10, Seerr
     trending/new/genres, Disney+ brand tiles, iPlayer category pills, live channel rows, Watchlist), in the skin's
     row order and with the skin's row names (`ProviderSkins`);
   - the service's real logo/wordmark, colours and font (the same assets the TV bundles);
   - the same menu words as the TV space (TV Shows, Films, My List, Originals, Live, Categories/Kids…, Search), each
     doing what it does on the TV (scoped rows, watchlist, search within the service). Placement per service as in
     the mockup: Netflix = pill strip under the wordmark; Disney+ = its own bottom menu bar above Baird's tabs; the
     others = the builder's call following each service's phone app (pills or a bar), consistent with the TV skin.
   - the hero: one tall card (Netflix) / wide banner (Disney+) / the TV skin's hero translated to phone width for the
     others, with the same working buttons as the TV hero (Play / More info / + My List / Watchlist; channels: Play
     only). Disney+'s banner dots really page through titles (swipe, and auto-advance every ~6 s) — on the phone they
     are not decoration.
   - tiles in the service's shapes (Netflix posters + red progress; Disney+ 16:9 rounded; Top 10 big outlined
     numbers; brand tiles; category pills).
3. **Title page inside a space.** Tapping a tile opens the phone's existing title page, styled in the service's skin,
   and **scoped to that service**: the same rules as the TV title page inside a provider (2026-12-10 revision):
   - Play first, the service's copy preferred; Play sends it to the TV.
   - Request… and other Play-from options (library, other services) offered as alternatives under Play.
   - If nothing can play it, Request… is the only button (or "Requested · x%" once asked).
   - No library download status / Request badges on tiles or episodes inside a space.
   "More like this" opens inside the same space.
4. **Long-press on a tile** opens the same options as the TV's Hold OK inside a provider (`itemactions-provider`):
   Play on <service>, the other places it plays, More info, Add to / Remove from watchlist, Request… (same rule),
   Forget this (Continue watching). Uses the phone's existing hold/sheet mechanism.
5. **Opening:** a short logo flourish (≈0.6–0.8 s: the service's logo scales/fades in on its ground colour, then the
   space fades up). **No sound on the phone.** Skipped if the space was opened within the last minute (re-opening).
6. **Back:** a stack inside the Home tab: title page → space → Home. The space's own sub-pages (a brand page, a
   category, My List, search) are stack entries too. Tapping the Home tab while in a space returns to Home's top, as
   tapping the current tab does today.

## Non-goals
- The phone never drives the TV's screen: opening a space on the phone does not open it on the TV, and browsing never
  interrupts what the TV is showing. Only Play (and remote keys) reach the TV. (Owner: "browse on the phone and only
  play on the TV" — existing behaviour.)
- No opening sounds on the phone.
- No playback on the phone itself.
- No new data sources: whatever the TV space can show is what the phone shows. Prime Video stays look-only for
  playback (Play options appear only when something can play it; otherwise Request).
- Apple TV+ (backlog).

## Anti-goals
- A space that looks like Baird with a logo on it. If she can't tell Netflix from Disney+ at a glance, it failed.
- Dead buttons: every pill, menu word and dot does something (owner: "menus/buttons must be real").
- A phone that takes over or wakes the TV when she's only browsing.

## Constraints
- The phone app is one HTML/JS/CSS bundle embedded in Baird (`Baird/Resources/phone-remote.html`, `phone-app.js`,
  `phone-app.css`), talking to Baird over one WebSocket (`PhoneApp.cs` request types, `PhoneAppJson.cs`), served
  under `/phone/<token>/remote/…` by `Services/Cast/CastApi.cs`, every route gated by the pairing token. No framework,
  no build step — keep it plain JS like the rest.
- Artwork goes through the existing opaque-ref art route (`remote/art/<ref>`, `PhoneArt`); the phone never gets
  third-party URLs.
- Logos, wordmarks and fonts are Avalonia resources today (`avares://Baird/Assets/Providers/…`,
  `Assets/Fonts/Providers/…`). Serve them to the phone from a new token-gated route (e.g.
  `remote/provider/<key>/<asset>`), with long cache headers. Personal project: reusing the real fonts/logos is fine
  (owner decision), but they are only ever served to paired phones.
- Provider row data, skins and `Provider` records use Avalonia `Color`/`IBrush`; send colours to the phone as hex.
- Rows reuse the TV's caches (`ProviderData` single-flight, 30 min fresh / 2 min retry). Opening a space on the phone
  must not trigger extra Seerr fan-out beyond what opening it on the TV would.
- The phone is on Wi-Fi to a Pi 5; first paint of a space should be quick: send the skin and hero immediately, rows as
  they arrive (the TV's `progress` callback already streams rows).
- Phone widths 360–430 px, portrait; safe-area insets as the existing CSS does.

## Approaches
- **A. Phone draws the spaces from data Baird sends (chosen).** New request type returns a space's skin + rows (as the
  phone's existing item JSON with refs); the phone renders with per-service CSS. Fits how the phone app already works
  (it draws Home, Search, Guide and title pages itself from JSON) and reuses the TV's row sources, skins and title-page
  rules on the server.
- B. Baird renders HTML per space server-side — rejected: fights the phone app's single-page/WebSocket design and
  duplicates state.
- C. Mirror the TV (phone opens the space on the TV too) — rejected by the owner: browsing must not touch the TV.

## Decided
- Six services, same as the TV. Apps row first on phone Home.
- Look: each service's *phone* app look (mockup for Netflix/Disney+; others follow their TV skins' colours, fonts,
  hero style and signature rows, adapted to phone width).
- Behaviour mirrors the TV space: same rows, menu words, title-page rules, long-press options, Back as a stack.
- Short silent logo flourish as the opening.

## Left to the builder
- Wire format of the new request(s) (e.g. `{t:"space", key, scope?}` → `{t:"space", skin, rows…}` with incremental
  row messages) and how scope (menu word, brand, category pill) is expressed — reuse `ProviderScope`.
- How the title-page request carries "inside provider X" (e.g. `{t:"show", ref, provider}`) and how the server applies
  the TV rules (`ShowActions`, `ItemActions.InsideOptions`, `ShowPage` provider rules) without Avalonia controls.
- Exact phone layouts for iPlayer, ITVX, Channel 4 and Prime, following their apps and TV skins.
- CSS organisation (one stylesheet with `.sp-<key>` sections is fine).
- Tests: C# tests for the new request types, JSON, asset route (token gating, unknown key → 404) and the provider rules
  on the phone title page; the JS has no test harness today — verify in a browser (headless screenshot of each space
  against the mockup).

## Calls made after the builder check (my calls; owner to correct)
- **Shared rules, not copies.** Where the TV's inside-provider rules (title-page actions, Request rule, tile options,
  preferred service) live in Avalonia screens (`ShowPage`, `ItemActions`), the builder first moves them into a
  UI-free layer (e.g. beside `Adapters/ShowActions.cs`) that both the TV and the phone call, so the two can't drift.
- **Play carries the service.** Phone Play/actions from inside a space carry the provider key; the TV plays that
  service's copy first exactly as the TV's own Play inside the space does, without opening the space on the TV.
  Prime: Play appears only when something can play it (same rule as the TV).
- **Forget this** (Continue watching) and watchlist changes are server writes the phone already has or gets as new
  `action` ids; the phone's hold sheet shows the per-tile option list the server sends.
- **Other four looks:** built in the same pass, then headless screenshots of all six spaces go to the owner for a look
  before merge (one review checkpoint), not a separate mockup round.
- **Flourish skip** is per phone, per service, kept on the phone (session storage); a reload shows it again.
- **Reconnects:** after a WebSocket drop the phone stays on the space it was on and re-requests it (rows come from the
  server's cache); it doesn't fall back to Home.
- **Apps row** shows all six services always, as on the TV.
