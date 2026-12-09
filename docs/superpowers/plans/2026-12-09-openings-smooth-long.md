# Openings: smooth start and longer timings — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development. Steps use checkbox (`- [ ]`) syntax.

**Goal:** Openings start on their first presented frame without a stall, their page stays out of their way, every run logs its smoothness, and each opening runs at the real ident's pace.

**Spec:** `docs/superpowers/specs/2026-12-09-cinematic-openings-design.md` (see "Revision 2026-12-09").

## Global Constraints
- Durations: netflix 4.0, disney 4.9, iplayer 3.2, itvx 4.1, channel4 4.8, prime 5.2.
- t=0 and sound start = first presented frame; no stall-time skipped. Page work deferred until ≈0.6 s before the end.
- Log line per run exactly: `[Opening] <key>: <frames> frames in <s> s, slowest <ms> ms, <n> over 25 ms, started <ms> ms after OK`.
- Existing rules stand (skip, Back, scoped pages, OnHide, bitmaps disposed, no per-frame allocation, frames match the mockup).
- Never broad pkill; don't play sounds; known flakes as before.

### Task 1: Smooth start, deferred page work, per-run log
Files: `Baird/NewUi/Screens/ProviderOpening.cs`, `Baird/NewUi/Screens/ProviderPage.cs` (and whatever triggers its loading/warming), tests in `ProviderOpeningTests.cs` / `ProviderPagesTests.cs`.
- [ ] Tests (RED): `The_clock_starts_on_the_first_presented_frame` (a 300 ms stall before the first frame → first frame renders t≈0, not 0.3); `The_sound_starts_with_the_first_frame`; `The_page_defers_its_rows_until_the_opening_is_nearly_over` (no row/Seerr/picture work requested before duration−0.6 s; then it loads); `The_page_loads_at_once_when_there_is_no_opening` (Back, scoped pages); `Each_run_logs_its_smoothness` (exact format; counts frames, slowest gap, >25 ms count, start delay from OK).
- [ ] Implement (prepare controls + bitmaps before showing; start the clock/sound on the first frame callback; ProviderPage gates LoadAsync/hero pictures/warming behind the opening's "nearly done" signal).
- [ ] Focused + full suite; `dotnet format`; commit.

### Task 2: Longer timings, new sounds, Netflix's closing ribbon
Files: `ProviderOpening.cs` (each builder's keys re-timed through the opening's WARP anchors from `gen_mockup_long.py`; `DurationOf`), `Baird/Assets/Sounds/*` (replace with `/tmp/opening-sounds-long/*.wav`: netflix → `netflix-tadum.wav`, others → `opening-<key>.wav`), `ASSETS.md`, tests (durations, sound audible length vs duration, a new Netflix closing-ribbon test at 3.7 s), opt-in frame test check times scaled through the warp.
- [ ] Implement with a shared `Warp(anchors, t)` helper applied to every key time (not hand-edited numbers); add Netflix's closing ribbon (unwarped 3.45–3.95 s).
- [ ] Render frames with the opt-in frame test and compare with `mockup-long.html#<key>@<t>` frozen in headless Chrome at the same times; save side-by-side sheets.
- [ ] Focused + full suite; `dotnet format`; commit.

### Task 3: Measure on the Pi (controller)
After merge/release: open each space on the Pi (key injection), read the `[Opening]` lines from the journal; target: started < 50 ms after OK, ≤ 2 frames over 25 ms, slowest < 50 ms. Fix and re-measure if not.
