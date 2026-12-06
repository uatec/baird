# Phone remote: input echo — short design

2026-12-06 · approved by the owner in conversation

**Why:** typing a search or a channel number from the phone, you look at the phone, not the TV, and can't see what you've
entered. **Principle kept:** the phone only fires events; the TV owns the text and the phone only displays it.

**Goals:** the phone shows what the TV currently holds for the input being entered — search query, channel-number entry
(with its match or error), sign-in code — while it is being entered. **Non-goals:** editing on the phone, mirroring any
other UI. **Anti-goal:** phone and TV disagreeing about the text.

**Approaches:** (1) push the TV's input as part of the existing state message — *chosen*, one source of truth, no new
channel; (2) the phone keeps its own copy of what it typed — rejected, breaks the principle and drifts when the physical
remote types; (3) a separate input message type — rejected, same data as state, two ordering paths.

**Design**
- `RemoteState` gains `Input`: `null` or `{kind: "search" | "channel" | "code", text, hint}`:
  - search — `SearchScreen` query while it is the active screen (hint null);
  - channel — `NumberPanel.Text`; hint = matched channel (`"BBC Four"`) or its error;
  - code — `CodeEntry.Code`, hint = the 6-box length so the phone can draw `4 8 2 _ _ _`.
- Baird pushes state immediately after handling each phone key/text/backspace command (own typing echoes at once);
  physical-remote typing appears within the existing 1 s tick.
- Phone: an echo strip directly above the keyboard field and at the top of the digit pad, shown only while `input` is
  non-null: `🔍 gavin▏`, `10▏ → BBC Four` / `No channel 999`, `Code 4 8 2 _ _ _`. The keyboard field itself is unchanged.

**Left to the builder:** how the snapshot finds the active input (e.g. an optional `IScreen` member vs. checking the
active screen's type), styling of the strip.
