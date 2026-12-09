# Cinematic Openings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the six provider openings with the approved cinematic, sound-timed versions, built on a seekable timeline.

**Architecture:** A small keyframe timeline (tracks of property keyframes with easing, evaluated at time t) drives each opening's controls; a frame clock advances t while playing, and `Seek(t)` renders any exact moment for tests and comparison. Each opening is a builder that lays out its controls and registers its tracks. Sound plays from t=0 and stops at the end.

**Tech Stack:** C# / .NET 9, Avalonia (headless rendering in tests), xUnit, `pw-play`.

**Spec:** `docs/superpowers/specs/2026-12-09-cinematic-openings-design.md` (mockup `2026-12-09-cinematic-openings/mockup.html` + `gen_mockup.py` hold every timing/keyframe).

## Global Constraints

- Durations: netflix 2.8 s, disney 3.5 s, iplayer 2.6 s, itvx 3.0 s, channel4 3.2 s, prime 3.4 s.
- One timeline drives picture and sound; the opening ends and stops its sound at its duration; seekable to exact t.
- Any key skips (stops sound, 150 ms fade, key consumed); never on Back; never on scoped pages (existing behaviour).
- Logos never on a box nor scaled above bitmap size; Pi 5: shapes/gradients/transforms/opacity only, ≤ ~60 moving elements, nothing runs after the end.
- Locate code by symbol; `dotnet format`; known flakes: WarmerTests, IntroTests disc, ProviderShowTests.Inside_netflix…, ProviderDataTests.A_load_that_runs_out_of_time_is_not_kept. Never broad `pkill`; don't play sounds on the dev box.

## Review Focus
1. **Skip mid-opening** → sound stops at once, picture fades, key not acted on (Task 1).
2. **A held key at entry** (repeat) → only one skip, no double navigation (Task 1).
3. **Seek beyond the end** → final frame (empty) and no exception (Task 1).
4. **Missing sound file / no pw-play** → silent opening, same timing (Task 1).
5. **Opening on a slow Pi frame** → timeline is time-based, not frame-counted: late frames jump to the right t (Task 1).

---

### Task 1: Timeline engine, sounds, and the opening shell

**Files:** Create `Baird/NewUi/Shell/Timeline.cs`; modify `Baird/NewUi/Screens/ProviderOpening.cs` (rebuild on the timeline; keep `Skip`, `End`, the page wiring, `DurationOf`); add `Baird/Assets/Sounds/opening-{disney,itvx,channel4,prime}.wav` from `/tmp/opening-sounds/snd-*.wav` (netflix keeps `netflix-tadum.wav`, re-cut to 0–2.8 s with 0.3 s fade per the spec); modify `ProviderAssets.OpeningSound` (per-provider files); tests `Baird.Tests/NewUi/TimelineTests.cs`, `ProviderOpeningTests.cs`.

**Interfaces (produced):**
- `public sealed class Timeline { void Add<T>(AvaloniaObject target, AvaloniaProperty<T> property, params Key<T>[] keys); void Add(Action<double> onTime); void Seek(double seconds); double Duration { get; } }` with `public readonly record struct Key<T>(double At, T Value, Easing? Ease = null)` — values interpolated between keys (double, Color/IBrush via colour lerp, `ITransform` via a `TransformValue(translateX, translateY, scaleX, scaleY, rotateDeg)` helper; clip/dash progress via `Add(Action<double>)`). Before the first key a track holds its first value; after the last, its last.
- `ProviderOpening`: `public void Seek(double seconds)` (renders that moment, no sound), plays via a frame clock (`TopLevel.RequestAnimationFrame` or a 16 ms DispatcherTimer) that computes t from a Stopwatch; `DurationOf(style/key)` returns the spec durations; builders per opening register on one `Timeline`.
- Sound: started at t=0 via `ctx.Sounds`, handle stopped at End/Skip/teardown.

- [ ] Tests (RED first): `Timeline_interpolates_between_keys_with_easing`, `Timeline_holds_first_and_last_values`, `Seek_past_the_end_is_the_last_frame` (Review 3), `Late_frames_jump_to_the_right_time` (Review 5: fake clock jumps 0→1.0 → tracks at 1.0), `Durations_match_the_spec` (all six), `The_sound_starts_with_the_picture_and_stops_at_the_end`, `A_held_key_skips_once` (Review 2), `Skip_stops_the_sound_and_consumes_the_key` (Review 1), `A_missing_sound_is_a_silent_opening` (Review 4).
- [ ] Implement; keep the existing three openings' look temporarily by porting them onto the timeline (Tasks 2–4 replace them).
- [ ] Run focused tests, full suite; `dotnet format`; commit `"Openings: a seekable timeline drives picture and sound"`.

### Task 2: Netflix and Disney+

**Files:** `ProviderOpening.cs` (builders `Netflix(Timeline)`, `Disney(Timeline)`); tests in `ProviderOpeningTests.cs`.
Exact shapes, colours, times per the spec and `gen_mockup.py` (`netflix_body`/`T.netflix`, `disney_body`/`T.disney`), scaled ×2. Netflix ribbons: ~40 `Border`s with vertical `LinearGradientBrush`es (transparent ends). Disney arc: a `Path` (quadratic arc) with a dash-reveal driven by `Add(Action<double>)`; glow a radial-gradient ellipse; wordmark silhouette via a black-tinted copy (e.g. `OpacityMask` of the wordmark over a black/white fill) crossfading to the white wordmark.
- [ ] Tests: `Netflix_at_0_2_shows_the_left_stem_only`, `Netflix_at_2_4_is_ribbons_with_no_N`, `Disney_at_1_0_is_the_gold_arc_alone`, `Disney_at_3_0_is_the_silver_wordmark_on_teal` (assert visibility/opacity/colour of named parts at seek times).
- [ ] Implement; run; commit `"Openings: Netflix's ribbon N and dive; Disney+'s arc, glow and silver wordmark"`.

### Task 3: BBC iPlayer and ITVX
Same pattern (`iplayer_body`/`T.iplayer`, `itvx_body`/`T.itvx`). iPlayer uses `ProviderAssets.TitleFont("iplayer")` (Reith) for the B, B, C and "iPLAYER"; triangle a rounded `Path` with the pink→violet gradient. ITVX chevrons as `Polyline`s; the X as a `Path`; the final wordmark `Wordmark("itvx")`. The skin's opening styles map: iplayer → iPlayer2022, itvx → Itvx (update `OpeningStyle`/skins).
- [ ] Tests: `Iplayer_at_0_5_shows_white_bbc_blocks`, `Iplayer_at_2_2_is_the_triangle_and_iplayer`, `Itvx_at_1_0_shows_x_and_eight_chevrons`, `Itvx_at_2_5_is_the_wordmark`.
- [ ] Implement; commit `"Openings: iPlayer's blocks into the play triangle; ITVX's chevrons into itvX"`.

### Task 4: Channel 4 and Prime Video
Same pattern (`channel4_body`/`T.channel4` with the `four` geometry and start positions; `prime_body`/`T.prime`). Prime arcs as six `Ellipse`/`Arc` strokes centred off the top-left with gradient strokes; the smile as a `Path` with arrowhead; hard cut at 1.98 to `Wordmark("prime")`.
- [ ] Tests: `Channel4_at_1_0_shows_four_coloured_blocks`, `Channel4_at_2_5_is_a_green_4`, `Prime_at_0_9_is_blue_arcs`, `Prime_at_2_5_is_the_wordmark_on_black`.
- [ ] Implement; commit `"Openings: Channel 4's blocks into the 4; Prime's arcs, smile and cut"`.

### Task 5: Frame comparison
**Files:** create `Baird.Tests/NewUi/OpeningFramesTests.cs` (an opt-in test, skipped unless `BAIRD_OPENING_FRAMES=<dir>` is set) that renders each opening headlessly at 1920×1080 at the check times — netflix 0.1, 0.25, 0.6, 1.8, 1.95, 2.35; disney 0.5, 1.2, 1.7, 2.4, 3.0; iplayer 0.3, 1.0, 1.6, 2.2; itvx 0.2, 0.6, 1.2, 2.0, 2.5; channel4 0.3, 1.0, 2.0, 2.5; prime 0.5, 1.15, 1.6, 2.5 — to PNGs `<key>-<t>.png`.
- [ ] Implement and run it; the controller compares these with the mockup frozen at the same times.
- [ ] Commit `"Openings: render frames for comparison with the mockup"`.
