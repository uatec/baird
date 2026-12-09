# Phone app: five tabs, a reworked Remote, hold menus — design

2026-12-08 · asked for by the owner after using the phone app (v0.0.339); built the same day.

## What the owner asked for

- Search box: a clear (✕) button; tapping anywhere outside a text field puts the keyboard away.
- Opening Now playing from the strip animates instead of flicking.
- Tabs: **Home · Search · Guide · Remote · Settings** (owner: "do 5 tabs").
  - Home: the TV's Home rows (incl. Downloads).
  - Settings: everything on the TV's Settings page.
  - Guide: the now & next list agreed in the phone app design (stage 4).
- Search, when empty, lists recent searches to tap.
- Remote: a one-tap switch to arrow keys + OK; the "type to search" field only while the TV is asking for text; the
  keyboard must not shove the page up; the layout re-thought so reaching the pad doesn't hit Back / ⏯ / Home.
- Long press on the phone offers what holding OK offers on the TV (Play from another service, Open the series…).
- Now playing's artwork sometimes didn't show (Bluey).

## Approach

Built on the existing phone app (plain JS served by Baird, one WebSocket, opaque refs). New request/answer messages:
`home`, `guide`, `schedule`, `recent`, `remember`, `hold`, `settings`, `setting`. Rules are shared with the TV, not copied:

- Settings' rows and rules moved out of the TV's `SettingsScreen` into a UI-free `SettingsModel`; the TV page draws it and the
  phone uses the same instance (one update check, one "press again" state).
- Hold menus come from `CardActions.For` (the TV's hold-OK rules) with `canOpenPages`/`canFindSeries` on; pages open on the
  phone, never on the TV. Films on several services add `ShowActions.PlayFrom` entries.
- Home rows are `HomeScreen.CurrentRows()` read on the UI thread; the guide is `GuideData.LoadAsync` (the TV guide's cache).
- Recent searches are the household's list (`CatalogueSearch.RecentAsync`/`Remember`), shared with the TV.

## Calls made (owner can override)

- **Remote layout**, top to bottom: what's playing (tap → Now playing; the strip is hidden on this tab), the type field (only
  while the TV takes text, near the top so the keyboard never covers it), a slim row Vol− Mute Vol+ Ch− Ch+ ⏻, then Home ·
  Guide · ⏯ · Back, then a Swipe / Arrows / 123 switch and the surface at the bottom where the thumb rests. The chosen surface
  is remembered.
- Arrow keys repeat when held (like Vol/Ch); OK held is the TV's hold-OK (Baird's own timing).
- Home leaves out the **Apps** row (it opens provider spaces on the TV, which phone browsing must not do) and empty rows.
- The phone opens on the tab used last (first time: Home).
- A show page now opens over whichever tab it was tapped on and slides in; another tab closes it.
- A search is remembered when Enter is pressed, a result is tapped, or a recent search is tapped (the TV remembers on choosing a
  result).
- Settings: "OK to …" reads "Tap to …"; Restart Baird, Forget phones and Restart device ask on the phone first (the device
  restart is also enforced by Baird). Connect a phone shows its codes on the TV. Interface size changes the TV's.
- Now playing artwork: an episode with no picture of its own (or one that fails) shows its show's — likely Bluey's case
  (Disney+/iPlayer episodes often have none). Not confirmed on the Pi.

## Not done / left open

- On-device check (iPhone keyboard behaviour on the Remote tab, long-press feel, home-screen app) — needs the Pi.
- Guide: one list for now & next; a channel's schedule is a sheet (from ⋯ or holding the row). No reminders.
