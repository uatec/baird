# Phone Remote Input Echo Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The phone remote shows what the TV currently holds for the input being entered (search query, channel number, sign-in code).

**Architecture:** `RemoteState` gains an optional `Input`, filled by `PhoneRemote.StateOf` from the shell's active screen and pushed in the existing state message; `PhoneRemote` also pushes right after each phone key/text/backspace. The page draws an echo strip from it. The phone never edits the text.

**Tech Stack:** .NET 9, Avalonia, xUnit; vanilla JS in `Baird/Resources/phone-remote.html`.

**Spec:** `docs/superpowers/specs/2026-12-06-phone-remote-input-echo-design.md`

## Global Constraints

- The phone only sends events; it renders `input` exactly as received and never keeps or edits its own copy.
- Wire field name `input`; `kind` is exactly `"search"`, `"channel"` or `"code"`; `null` when nothing is being entered.
- Existing state fields and messages unchanged; old pages ignoring `input` keep working.

## Review Focus

1. **Search screen open but tab bar lit / query empty** — `input` is `{kind:"search", text:""}` only while Search is the active screen; leaving Search clears it. → Task 1 test `Search_input_follows_the_active_screen`.
2. **Number panel showing an error** — hint is the error text, not a stale match. → Task 1 test `Channel_input_hint_is_match_or_error`.
3. **Echo lag after a phone key** — the state after handling a phone command already contains the new text. → Task 1 test `Phone_typing_pushes_state_at_once`.
4. **Long query** — the strip shows the end of the text (caret side), not the start. → Task 2 harness check.
5. **Input disappears mid-typing** (screen changes) — strip hides; no stale text. → Task 2 harness check.

---

### Task 1: Input in the state message

**Files:**
- Modify: `Baird/Services/Remote/RemoteProtocol.cs` (`RemoteState` + `Serialize`)
- Modify: `Baird/NewUi/Remote/PhoneRemote.cs` (`StateOf`, push after commands)
- Test: `Baird.Tests/Services/RemoteProtocolTests.cs`, `Baird.Tests/NewUi/PhoneRemoteTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record RemoteInput(string Kind, string Text, string? Hint, bool IsError = false);`
  - `RemoteState(string? Title, string? Subtitle, bool Paused, ScrubBar? Bar, RemoteInput? Input = null)` (optional last parameter so existing callers compile).
  - Serialized as `"input": null | {"kind":…, "text":…, "hint": null | …, "error": bool}`.
  - `internal static RemoteInput? PhoneRemote.InputOf(IScreen? active)`:
    `SearchScreen s` → `("search", s.Query, null)`;
    `NumberPanel n` → `("channel", n.Text, n.Error ?? n.Match?.Name, IsError: n.Error != null)`;
    `CodeEntry c` → `("code", c.Code, CodeEntry.Length.ToString())`;
    otherwise null. `StateOf` passes `InputOf(shell.ActiveScreen)` (give `StateOf` access to the shell as it needs; keep its existing behaviour).
  - After `Handle` runs a `KeyCommand`, `TextCommand` or `BackspaceCommand`, `PhoneRemote` pushes state immediately (same push as the timer; nothing new when no hub is attached).

- [ ] **Step 1: Write failing tests**: `Serialize_input` (input round-trips; `null` when absent); `Search_input_follows_the_active_screen` (Search active → kind "search", text = query; Home active → null); `Channel_input_hint_is_match_or_error` (NumberPanel with a match → hint = channel name; with an unknown number → hint = its `Error`); `Code_input_has_length_hint`; `Phone_typing_pushes_state_at_once` (a `TextCommand` produces a broadcast containing the new text without the timer).
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter "FullyQualifiedName~RemoteProtocol|FullyQualifiedName~PhoneRemote"` — fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — all pass; `dotnet format --verify-no-changes` reports no `error WHITESPACE`.
- [ ] **Step 5: Commit** `Phone remote: the TV's input travels with the state`

---

### Task 2: Echo strip on the page

**Files:**
- Modify: `Baird/Resources/phone-remote.html`
- Test: `Baird.Tests/Services/CastTests.cs` (`Remote_page_has_the_controls` also asserts `id="echo"`)

**Interfaces:**
- Consumes: `state.input` from Task 1.
- Strip `id="echo"`: directly above the keyboard field, and at the top of the digit pad while it is shown; hidden when `input` is null. Rendering (exact text):
  - search: `🔍 ` + text + caret `▏`
  - channel: text + `▏` + (hint ? `  → ` + hint : ""); if `error` is true render the hint in the error style without the arrow.
  - code: the digits so far then `_` up to `hint` boxes, space-separated: `Code 4 8 2 _ _ _`
  - Overflow: single line, shows the end (caret side).

- [ ] **Step 1: Extend the page test** — fails.
- [ ] **Step 2: Build the strip.** Verify with a throwaway Playwright harness in /tmp (iPhone profile; inject state messages for each kind, long text, then `input:null`); screenshots to the plan workspace.
- [ ] **Step 3: Run** `dotnet test Baird.Tests` — passes.
- [ ] **Step 4: Commit** `Phone remote page: shows what the TV holds while you type`
