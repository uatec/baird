# Cinematic provider openings (motion spec)

Follows `2026-12-08-provider-spaces-design.md` §3. The owner found the first openings ad hoc ("the Netflix sound lasts
longer than the image", "the Disney glint is larger than the logo, which is a floating square") and asked for a proper
design-led approach. The six openings were redesigned from the real idents, tightened, and approved as playable mockups
("A — these are right, build them"). They are cinematic, so they get this care; other transitions are out of scope for now.

## Sources
- **Approved mockup (the reference to match):** `2026-12-09-cinematic-openings/mockup.html` — self-contained (sounds and
  fonts embedded); open in a browser, press ▶ Play. Its generator `gen_mockup.py` holds every timing and keyframe used
  below. Appending `#<key>@<seconds>` to the file URL freezes that opening at that time (used for frame comparison).
- **Real idents, frame by frame (0.1 s):** `2026-12-09-cinematic-openings/ref-<key>.png` (YouTube: Netflix 6Jg_rkKtJgo,
  Disney+ EWxFJlPN8Iw, iPlayer 2022 G2230WJxX24, ITVX iL6Os0J5oV8, All 4 SyVglkHmAJA, Prime QJNynN61wHA).
- **Sounds** (personal project; cut from the reference clips with ffmpeg, 20 ms fade-in, fade-out of the given length,
  48 kHz stereo WAV): netflix = the existing `netflix-tadum.wav` 0–2.8 s (0.3 s fade); disney = EWxFJlPN8Iw 0.75 s + 3.5 s
  (0.6 s fade); itvx = iL6Os0J5oV8 0.45 s + 3.0 s (0.6 s); channel4 = SyVglkHmAJA 1.3 s + 3.2 s (0.5 s); prime =
  QJNynN61wHA 1.2 s + 3.4 s (0.6 s); iPlayer: none (the real ident is silent). Prepared copies: `/tmp/opening-sounds/`
  on the dev box (recreate with the cuts above if missing).

## Rules (all openings)
- **One timeline** drives picture and sound: sound starts at t=0 with the picture, and the opening ends (and stops its
  sound) at its duration. Durations: netflix 2.8 s, disney 3.5 s, iplayer 2.6 s, itvx 3.0 s, channel4 3.2 s, prime 3.4 s.
- **Seekable:** the opening can be rendered at any exact time t (for tests and frame comparison) — no reliance on
  wall-clock timers for its look.
- Any key skips (stops sound, fades out 150 ms, key consumed); never on Back; never on scoped (brand/menu) pages — as today.
- Logos are never on a box or scaled above their bitmap size; the ground is each opening's own colour, edge to edge.
- Pi 5: flat shapes, gradients, transforms and opacity only; ≤ ~60 moving elements; nothing runs after the end.

## The six (times in seconds; positions on a 960×540 mockup stage — scale ×2 for 1920×1080)

**Netflix (2.8)** — black. The N is three parts in a 190×300 box centred: left stem (#B1060F) scales up from its foot
0.05–0.21; diagonal (#E50914, parallelogram) reveals top-to-bottom 0.15–0.35; right stem (#B1060F) scales down from its top
0.26–0.39 (the "ta-dum" lands at ~0.39). Slow push-in 1.00→1.07 scale 0.39–1.70. Dive 1.70–2.15 (ease-in): origin on the
left stem's centre, it moves to screen centre and scales to ~14 while the diagonal and right stem fade out (1.72–1.90),
so one red stem fills the screen, then fades. Burst 2.05–2.75: ~40 vertical light ribbons (red/orange/pink/blue/white
gradients, transparent ends) spread outward from the centre, widening then fading.

**Disney+ (3.5)** — near-black navy. A gold arc of light (#FFC46B, soft orange glow) draws itself over where the
wordmark's arc will be, 0.10–1.50. A cyan radial glow bursts behind the "+" 1.45–2.25 (on the crescendo), while the
wordmark appears as a black silhouette against it (1.50–1.85). 2.0–2.6: a teal haze rises from the bottom, the wordmark
turns silver-white with a soft glow, the gold arc and the glow fade. Hold; fade out 3.2–3.5. Uses
`ProviderAssets.Wordmark("disney")`.

**BBC iPlayer, 2022 (2.6)** — dark with a purple bloom. Three white blocks (B, B, C in BBC Reith Bold) slide in from the
right, staggered 0.05/0.17/0.29 (0.3 s each). 0.75–0.90 they turn pink (#FF4C98) and their letters vanish. 0.90–1.40 they
spin and shrink onto the corners of a play triangle. 1.35–1.70 the rounded pink→violet (#FF4C98→#B94FF0) play triangle
lands; 1.55–1.90 "iPLAYER" (Reith Bold, pink) slides in beside it; a pink glow swells behind. Fade out 2.35–2.6.

**ITVX (3.0)** — dark teal-navy (#12344A→#081A27). A tiny lime (#DEEB52) × twinkles 0.0–0.35. 0.38 the big X lands
(scale 0.4→1.1→1). Four chevrons each side fly in from off-screen 0.40–0.96 (staggered 0.07) and pulse 0.85–1.6; they
collapse into the X 1.6–1.9. 1.95–2.25 the X slides into its place in the wordmark as `Wordmark("itvx")` fades in. Fade
out 2.7–3.0.

**Channel 4 (3.2)** — black. Six coloured blocks (#1F3A93, #7B2CBF, #F4C20D, #8ECAE6, #E63946, #2EC4B6), each with a
flat drop shadow, pop in one by one at scattered positions and angles (every 0.26 s from 0.05). 1.75–2.20 they fly
together (ease-in-out) into the 4 and turn Channel 4 green (#AAFF89) 2.10–2.35. Fade out 2.9–3.2. Block geometry: the
mockup's `four` list (stem, diagonal, crossbar, lower stem, two short pieces).

**Prime Video (3.4)** — black. Six thick concentric blue arcs (gradient #0A3FB8→#1A7BFF→#0B1F4D) centred off the top-left
sweep in (rotate −14°→0, staggered 0.1) 0.05–1.3; 1.0–1.35 they scale up past the camera (fly-through) and vanish as a
bright blue field (#2D8CFF→#031A52) fills the screen 1.15–1.40. 1.35–1.90 the Amazon smile draws left-to-right (gradient
#0D5CFF→#7EC3FF, arrowhead). 1.98 hard cut to black with `Wordmark("prime")` (on the sound's peak). Fade out 3.1–3.4.

## Non-goals
Other transitions (entering/leaving spaces, pages, hero, Home scroll) — a later piece with the same approach.

## Acceptance
For each opening, Baird's render at the mockup's check times (see plan) is compared side by side with the mockup frozen
at the same times; the owner judges motion and sound on the TV.

How to compare: `BAIRD_OPENING_FRAMES=/tmp/opening-frames dotnet test Baird.Tests --filter OpeningFramesTests` writes
`<key>-<t>.png` (1920x1080) for every check time. Freeze the mockup at the same moment with
`mockup.html#<key>@<t>` (e.g. `#netflix@1.8`) in headless Chrome and put the two side by side.

## Revision 2026-12-09 (owner: "pretty janky", "truncated a bit — make them longer?")

**Measured on the Pi (v0.0.350):** the 5 s frame window containing a Netflix opening ran at 40 fps with one 287 ms
freeze and 35 frames over 25 ms; the windows either side were a steady 60 fps. Cause: pressing OK builds the whole
provider page (rows, hero, pictures), decodes the opening's bitmaps and spawns `pw-play` in the same frame (~0.3 s freeze);
the timeline is clock-based, so the opening's first ~0.3 s (Netflix's N build and "ta-dum") is skipped — the "truncated"
feel — and the page's loading continues behind the opening (decodes, data fetches), costing the remaining dropped frames.

**Smoothness rules (added):**
- The opening's t=0 (and its sound) is the first frame actually presented after the opening is on screen — never a time
  that passed during a stall. Its controls and bitmaps are prepared before that frame.
- While an opening plays, its page defers its own work (row loading, hero pictures, image decoding, prefetching/warming)
  until the opening is about to end (≈0.6 s before; Netflix 0.05 s), then asks for its rows (off the UI thread) and
  builds them once the opening has gone (perf, 2026-12-09: the build is one long UI-thread pass, a 240–380 ms freeze
  when it ran under the opening on the Pi).
- While an opening covers its page (its ground is opaque until its fade-out), the page's own content and ground are not
  drawn; they show again as the fade-out starts, or at a skip, an end, a hide or the page going.
- Every run logs one line: `[Opening] <key>: <frames> frames in <s> s, slowest <ms> ms, <n> over 25 ms, started <ms> ms after OK`,
  then where: `[Opening] <key> slow: <t>s/<ms>ms, …` (each gap over 25 ms at the opening's time, the first 30; `none`).

**Longer (approved: "I trust you"):** each opening follows the real ident's own pace (only its dead black lead-in
trimmed). Reference: `2026-12-09-cinematic-openings/mockup-long.html` (generator `gen_mockup_long.py`): the tightened
timings above map onto the longer ones through each opening's anchor list `WARP` (piecewise-linear, tightened time →
longer time), plus Netflix's closing red ribbon (3.45–3.95 s, unwarped). Durations: netflix 4.0, disney 4.9, iplayer 3.2,
itvx 4.1, channel4 4.8, prime 5.2. Sounds re-cut from the reference clips at those lengths: netflix 6Jg_rkKtJgo 0–4.0 s
(0.5 s fade), disney EWxFJlPN8Iw 0.75 s + 4.9 s (0.5), itvx iL6Os0J5oV8 0–4.1 s (0.4), channel4 SyVglkHmAJA 0–4.8 s (0.4),
prime QJNynN61wHA 0–5.2 s (0.5); 48 kHz stereo WAVs prepared in `/tmp/opening-sounds-long/`.
