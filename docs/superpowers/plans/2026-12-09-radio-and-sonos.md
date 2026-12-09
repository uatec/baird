# Radio stations and listening on the Sonos — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Internet radio stations in Baird that behave like live channels, and a "Listen on Living Room" switch that sends any audio-only station to the Sonos.

**Architecture:** A new `RadioBrowserService : IMediaProvider` supplies stations as channel items (`radio:<uuid>`); radio stations reuse the channel paths (search hits, Continue watching, watchlist, `PlayLive`, `RadioCard`). `Channel` gains `IsRadio` and `SonosUrl`; TvHeadend radio channels get a `SonosUrl` through a TvHeadend AAC-LC profile that `configure_pi.sh` provisions. `PlaybackController` gains a sticky output (TV / Sonos) driving an `ISonosSpeaker` (UPnP/SOAP on port 1400).

**Tech Stack:** .NET / C#, Avalonia, xUnit + Avalonia.Headless, libmpv, TvHeadend 4.3, Sonos UPnP (AVTransport, RenderingControl), radio-browser.info JSON API.

**Spec:** `docs/superpowers/specs/2026-12-08-radio-and-sonos-design.md` (approved 2026-12-09). Read it first.

## Global Constraints

- Radio station ids are `radio:<stationuuid>`; `Source = "Radio"`; `Type = MediaType.Channel`; `IsLive = true`.
- UK first: query radio-browser with `countrycode=GB` first, then worldwide; `hidebroken=true`, `order=clickcount&reverse=true`.
- radio-browser requests send `User-Agent: Baird` and nothing identifying the household.
- One tile per station: an internet station whose name matches a TvHeadend channel is dropped from search.
- TvHeadend stream profile name `baird-radio-aac`, uuid `e72aa1b9529f4c46a60eb4a9a33267e9` (the spike's, reused so provisioning is idempotent); codec profile name `baird-aac-lc`, AAC, `"profile": 1` (LC), 48000 Hz, stereo.
- Sonos URI form: `x-rincon-mp3radio://<host:port/path?query>` (the `http://` replaced), DIDL-Lite class `object.item.audioItem.audioBroadcast`.
- The Sonos option is offered only for audio-only streams that have a `SonosUrl`; anything with a picture always plays on the TV.
- Speaker label = the Sonos room name ("Living Room"); menu copy "Listen on Living Room" / "Listen on the TV"; RadioCard line "Playing on Living Room"; fallback notice "Playing on the TV".
- Search, Home and playback must never wait on radio-browser or the Sonos: failures contribute nothing (search) or fall back to the TV (playback, volume keys to CEC).
- Never play sound on the Sonos during automated tests; on-device checks are announced to the owner first (the household was startled by the spike).

## Review Focus

1. **radio-browser down or slow** → search still returns everything else within its normal time; Continue watching/Watchlist still show radio tiles from the persistent cache. (Task 1 test `Search_failure_returns_empty_not_throw`; DataService already serves `JsonMediaDataCache` first.)
2. **A station with no logo / odd name** ("BBC Radio 4 Extra", "Kiss UK ", "") → tile shows the name, no "  " number prefix, never a blank card. (Task 3 test `Numberless_channel_label_is_its_name`.)
3. **Sonos unreachable mid-listen** (speaker unplugged, Wi-Fi) → volume keys go to the TV, transport polling notices, output returns to TV, nothing hangs. (Task 10 tests `Volume_falls_back_to_cec_when_speaker_fails`, `Speaker_stopped_elsewhere_clears_sonos_output`.)
4. **Changing to a TV channel while on the Sonos** → picture plays on the TV, Sonos stops, notice "Playing on the TV". (Task 9 test `Picture_while_on_sonos_falls_back_to_tv`.)
5. **TV standby / leaving the player while on the Sonos** → the Sonos keeps playing (no Park/Release, no standby pause, no idle prompt). (Task 9 `Park_is_ignored_on_sonos`; Task 10 `Standby_does_not_pause_sonos`.)

---

## File structure

| File | Responsibility |
|---|---|
| `Baird/Services/RadioBrowserService.cs` (new) | radio-browser API → `MediaItemData` stations; search, lookup by id |
| `Baird/Services/StationNames.cs` (new) | Normalising station names so Freesat and internet copies match |
| `Baird/Services/Sonos/SonosSpeaker.cs` (new) | `ISonosSpeaker` + SOAP client for one speaker |
| `Baird/Services/Sonos/SonosDiscovery.cs` (new) | SSDP search + device description → speaker address and room name |
| `Baird/Models/MediaItemData.cs`, `Baird/ViewModels/MediaItemViewModel.cs` | `IsRadio`, `SonosUrl` carried through |
| `Baird/NewUi/Model/Records.cs` | `Channel` gains `IsRadio`, `SonosUrl`, `Label` |
| `Baird/Services/TvHeadendService.cs` | radio tag → `IsRadio`; `SonosUrl` for radio channels |
| `Baird/NewUi/Adapters/CatalogueSearch.cs` | numberless radio hits; drop internet twins |
| `Baird/NewUi/Adapters/CardActions.cs`, `HomeData.cs` | watchlist for channels; channel tiles in Watchlist |
| `Baird/Playback/IPlaybackEngine.cs`, `Baird/Mpv/MpvPlayer.cs`, `EngineRouter.cs` | `StreamTitle` (ICY) |
| `Baird/NewUi/Playback/PlaybackController.cs` | `StreamTitle`; output mode TV/Sonos |
| `Baird/NewUi/Lifecycle/TvLifecycle.cs` | volume to Sonos; standby/idle exceptions |
| `Baird/NewUi/Screens/RadioCard.cs`, `PlaybackOverlays.cs` (`ActionsPanel`) | song line, "Playing on …", menu items |
| `Baird/NewUi/Adapters/LegacyServices.cs`, `Baird/NewUi/NewShellView.cs` | wiring |
| `configure_pi.sh` | TvHeadend codec/stream profile + access entry |

---

## Part 1 — Radio

### Task 1: RadioBrowserService

**Files:**
- Create: `Baird/Services/RadioBrowserService.cs`
- Modify: `Baird/Models/MediaItemData.cs` (add `public bool IsRadio { get; init; }`, `public string? SonosUrl { get; init; }`), `Baird/ViewModels/MediaItemViewModel.cs` (expose both like `ChannelNumber`), `Baird/NewUi/Adapters/LegacyServices.cs:36` (append `new RadioBrowserService()` to `providers`, last)
- Test: `Baird.Tests/Services/RadioBrowserServiceTests.cs`

**Interfaces:**
- Produces: `public sealed class RadioBrowserService : IMediaProvider` with `Name => "Radio"`, `public const string IdPrefix = "radio:"`, ctor `RadioBrowserService(HttpClient? http = null, IReadOnlyList<Uri>? servers = null)`; `static MediaItemData? ToItem(RadioBrowserStation s)`; `static bool SonosCanPlay(RadioBrowserStation s)`.
- Produces: `public sealed record RadioBrowserStation(string StationUuid, string Name, string UrlResolved, string Favicon, string CountryCode, string Codec, int Bitrate, int Hls, int LastCheckOk)` with `[JsonPropertyName]` snake/lowercase names (`stationuuid`, `url_resolved`, `favicon`, `countrycode`, `codec`, `bitrate`, `hls`, `lastcheckok`), source-generated JSON context like `TvHeadendJsonContext`.

- [ ] **Step 1: Write the failing tests** (fake `HttpMessageHandler` as in `Baird.Tests/Services/ItvxTests.cs:220`, answering by URL)

```csharp
[Fact] public async Task Search_asks_gb_first_then_worldwide_and_dedupes()
// handler: ...countrycode=GB... → [Kiss(uuid a, GB)], worldwide → [Kiss(uuid a), KissFM(uuid b, DE)]
// expect ids ["radio:a", "radio:b"] in that order; first request URL contains "countrycode=GB", "hidebroken=true", "order=clickcount", "reverse=true", "name=kiss"
[Fact] public async Task Station_maps_to_a_live_channel_item()
// expect Id "radio:a", Type Channel, IsLive true, IsRadio true, Source "Radio", StreamUrl = url_resolved, ImageUrl = favicon, ChannelNumber ""
[Fact] public async Task GetItemAsync_looks_up_by_uuid_and_ignores_other_ids()
// "radio:a" → requests ".../json/stations/byuuid/a"; "abc123" (a TVH id) → null with no request made
[Fact] public async Task Search_failure_returns_empty_not_throw()
// first server 500s, second answers → results from second; all fail → empty
[Fact] public void SonosCanPlay_only_for_non_hls_mp3_aac_ogg_flac()
// codec "MP3"→true, "AAC"→true, "AAC+"→true, "OGG"→true, "FLAC"→true; hls=1→false; codec "UNKNOWN"→false
[Fact] public void Sends_user_agent_Baird()
```

- [ ] **Step 2: Run, verify they fail** — `dotnet test Baird.Tests --filter RadioBrowserServiceTests` → compile errors / FAIL.

- [ ] **Step 3: Implement.** Endpoints: `GET {server}/json/stations/search?name=<q>&countrycode=GB&hidebroken=true&order=clickcount&reverse=true&limit=30`, then the same without `countrycode` (`limit=30`); `GET {server}/json/stations/byuuid/<uuid>`. Default servers (my call; radio-browser's DNS discovery is overkill here): `https://de1.api.radio-browser.info`, `https://fi1.api.radio-browser.info`, `https://nl1.api.radio-browser.info`; try in order per request. `SonosUrl = SonosCanPlay(s) ? s.UrlResolved : null`. `GetListingAsync` and `GetChildrenAsync` return empty. Honour the cancellation token. Register in `LegacyServices`.

- [ ] **Step 4: Run tests** → PASS. Also `dotnet build Baird` → 0 errors.

- [ ] **Step 5: Commit** — `git commit -m "Radio: stations from radio-browser.info, UK first"`

### Task 2: TvHeadend radio channels know they're radio, and their Sonos address

**Files:**
- Modify: `Baird/NewUi/Model/Records.cs:6` — `public sealed record Channel(string Id, string Number, string Name, string? LogoUrl, string StreamUrl, bool IsRadio = false, string? SonosUrl = null)` plus `public string Label => string.IsNullOrEmpty(Number) || Number == "0" ? Name : $"{Number}  {Name}";`
- Modify: `Baird/Services/TvHeadendService.cs` — `TvHeadendEntry` gains `[JsonPropertyName("tags")] public string[] Tags { get; set; } = Array.Empty<string>();`; listing reads `api/channeltag/list` once per refresh and marks entries tagged "Radio channels".
- Modify: every `new Channel(` built from a `MediaItemViewModel` (`HomeData.ChannelCardAsync`, `HomeData.ChannelsAsync`, `CatalogueSearch.Assemble`) to pass `m.IsRadio, m.SonosUrl`; replace the hand-built `$"{c.Number}  {c.Name}"` labels in `CatalogueSearch.ChannelCard`, `HomeData.OnNowAsync`, `HomeData.ChannelCardAsync`, `NewUiContext.PlayLive` with `c.Label`.
- Test: `Baird.Tests/Services/TvHeadendRadioTests.cs`, `Baird.Tests/NewUi/ChannelListTests.cs`

**Interfaces:**
- Produces: `internal static MediaItemData TvHeadendService.ToItem(TvHeadendEntry e, ISet<string> radioTagIds, string baseUrl, string streamUrl, string imageUrl)` (extracted from the listing lambda so it's testable).
- Produces: `public static string TvHeadendService.SonosUrlFor(string baseUrl, string channelUuid)` → `"{baseUrl-without-credentials}/stream/channel/{uuid}?profile=baird-radio-aac"` (no `auth=`; the Sonos is let in by the access entry from Task 8).

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void Entry_tagged_radio_is_radio_with_a_sonos_url()
// tags ["3b02…"] with radioTagIds {"3b02…"} → IsRadio true, SonosUrl "http://tvh:9981/stream/channel/u1?profile=baird-radio-aac"
[Fact] public void Tv_channel_has_no_sonos_url()   // IsRadio false, SonosUrl null
[Fact] public void SonosUrl_never_carries_credentials()
// baseUrl "http://user:pw@tvh:9981/" → no "user", "pw" or "auth=" in result
[Fact] public void Numberless_channel_label_is_its_name()
// new Channel("radio:a","", "Kiss", null, "u").Label == "Kiss"; Number "0" → "Kiss"; Number "702" → "702  Kiss"
```

- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement** as in Interfaces. Tag lookup failure → no channel is radio (log once), listing still returns.
- [ ] **Step 4: Run** `dotnet test Baird.Tests` → all PASS (existing label tests must still pass: numbered labels are unchanged).
- [ ] **Step 5: Commit** — `"Channels know if they're radio and where the Sonos can fetch them"`

### Task 3: Search lists stations, one tile per station

**Files:**
- Create: `Baird/Services/StationNames.cs`
- Modify: `Baird/NewUi/Adapters/CatalogueSearch.cs:322-340` (`Assemble` channel loop)
- Test: `Baird.Tests/Services/StationNamesTests.cs`, `Baird.Tests/NewUi/RadioSearchTests.cs`

**Interfaces:**
- Produces: `public static class StationNames { public static string Normalize(string name); public static bool Same(string a, string b); }`

- [ ] **Step 1: Failing tests**

```csharp
[Theory]
[InlineData("UK - BBC R4", "BBC Radio 4")]
[InlineData("UK - BBC R4 Ex", "BBC Radio 4 Extra")]
[InlineData("UK - BBC R5L", "BBC Radio 5 Live")]
[InlineData("UK - BBC R6 Music", "BBC Radio 6 Music")]
[InlineData("UK - BBC R1X", "BBC Radio 1Xtra")]
[InlineData("UK - Classic FM", "Classic FM")]
[InlineData("UK - Capital", "Capital FM")]
[InlineData("UK - Heart 80s", "Heart 80s")]
public void Same_station(string tvh, string internet) => Assert.True(StationNames.Same(tvh, internet));

[Theory]
[InlineData("UK - BBC R4", "BBC Radio 4 Extra")]
[InlineData("UK - Heart", "Heart 80s")]
[InlineData("UK - BBC R1", "BBC Radio 1Xtra")]
public void Different_stations(string a, string b) => Assert.False(StationNames.Same(a, b));

// RadioSearchTests (CatalogueSearch.Assemble, no I/O):
[Fact] public void Internet_twin_of_a_freesat_channel_is_dropped()
// library: TVH channel "UK - Classic FM" (number "750", IsRadio) + radio:"Classic FM" → one channel hit, id of the TVH channel
[Fact] public void Numberless_radio_station_is_a_channel_hit()
// library: radio:"Kiss" (Number "") → channel hit, Card.Label "Kiss", Card.Kind Channel, Card.Channel.IsRadio
[Fact] public void Gb_order_from_the_provider_is_kept_among_equal_scores()
```

- Also: the channel card for a `radio:` station (`CatalogueSearch.ChannelCard` and Home's channel cards) uses `Badge = "radio"`, rendered by `Card.cs:303` as a grey `Radio` pill (`T.Pill` background, `T.Text` ink); search sub-line `Radio · <country name>` (from the station's `countrycode`; carry it as `MediaItemData.Details`, e.g. "UK", "Germany"; GB → "UK"); Home rows' sub-line `Radio`. Add tests `Station_card_has_a_radio_pill_and_country` (search) and `Station_tile_in_home_rows_says_radio` (HomeData).
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.** `Normalize`: lower-case; strip leading `"uk - "`; expand `r1x`→`radio 1xtra`, `r5l`→`radio 5 live`, `r5sx`→`radio 5 sports extra`, `r<n>`→`radio <n>`, `ex`→`extra` (as a whole word); drop the words `fm`, `uk`, `hd`, `the` and punctuation; collapse spaces. `Same` = normalised equality. In `Assemble`: skip the "number is empty or 0" rule for ids starting `RadioBrowserService.IdPrefix`; drop a `radio:` item when any TvHeadend channel in `channels` or `liveItems` is `Same` by name.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** — `"Search: radio stations, one tile per station"`

### Task 4: Channels and stations on the watchlist; stations in Continue watching

**Files:**
- Modify: `Baird/NewUi/Adapters/CardActions.cs:29-37` — channel branch adds `Watchlist` ("Add to watchlist"/"Remove from watchlist") when `inWatchlist` is non-null.
- Modify: `Baird/NewUi/Adapters/HomeData.cs:286` — `WatchlistOrThrowAsync` maps `IsLive || Type == Channel` items through `ChannelCardAsync` (as `ContinueWatching` does at `:161`), others through `ItemCard`.
- Modify: `HomeData.ChannelCardAsync` — don't ask the guide for `radio:` ids (no EPG; programme null).
- Verify (no change expected): the hold-OK menu's watchlist toggle (`PlaybackOverlays.cs:679` → `ShowData.ToggleWatchlistAsync(ShowData.FromCard(card))`) works for a channel card; if `FromCard` gives a channel no `Best`, give it a `TitleSource("TV"/"Radio", card.Id, PlayVia.Mpv, card.StreamUrl)`.
- Test: `Baird.Tests/NewUi/CardActionsTests.cs`, `Baird.Tests/NewUi/HomeDataTests.cs`

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void Channel_menu_offers_watchlist()   // CardActions.For(channelCard, inWatchlist:false, …) labels contain "Add to watchlist"; still first "Watch now"
[Fact] public void Channel_menu_without_watchlist_state_has_none()   // inWatchlist:null → no Watchlist action
[Fact] public async Task Watchlisted_station_is_a_channel_tile()
// data's watchlist has radio:a → WatchlistAsync()[0].Kind == Channel, Badge "live", Label "Kiss", Channel.IsRadio
[Fact] public async Task Station_in_history_is_in_continue_watching_without_asking_the_guide()
// history radio:a → continue-watching card Kind Channel; MockEpgService records no call for "radio:a"
[Fact] public async Task Toggling_a_channel_card_adds_its_id_to_the_watchlist()
```

- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** `dotnet test Baird.Tests` → PASS.
- [ ] **Step 5: Commit** — `"Channels and radio stations can go on the watchlist"`

### Task 5: The song that's playing on RadioCard

**Files:**
- Modify: `Baird/Playback/IPlaybackEngine.cs` — `event EventHandler<string?>? StreamTitleChanged { add { } remove { } }` (default no-op) and `string? StreamTitle => null;`
- Modify: `Baird/Mpv/MpvPlayer.cs:201-204` — observe `metadata/by-key/icy-title` (String); raise `StreamTitleChanged`; reset on load/stop.
- Modify: `Baird/NewUi/Playback/EngineRouter.cs` — forward from the active engine.
- Modify: `PlaybackController` — `public string? StreamTitle { get; private set; }`, set from the event (via `_post`), cleared in `PlayLive`/`PlayItem`/`Stop`; raises `Changed`.
- Modify: `Baird/NewUi/Screens/RadioCard.cs` — `Update(Channel? channel, Programme? now, DateTimeOffset at, string? song = null)`; channel line uses `channel.Label` with `  ·  ` (`"702  ·  BBC Radio 2"`, or `"Kiss"`); with no guide data the title is `song ?? channel.Name` and the times line is hidden for a `radio:` station instead of "No programme information". `NewShellView.cs:252` passes `playback.StreamTitle`.
- Test: `Baird.Tests/NewUi/RadioCardTests.cs`, `Baird.Tests/NewUi/PlaybackControllerTests.cs`

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaFact] public void Internet_station_shows_the_song()
// Channel("radio:a","","Kiss",null,"u",IsRadio:true); Update(ch, null, Noon, "Dua Lipa - Houdini") → texts contain "Kiss", "Dua Lipa - Houdini"; not "No programme information"
[AvaloniaFact] public void Internet_station_without_song_shows_its_name()
[Fact] public void StreamTitle_follows_the_engine_and_clears_on_a_new_play()   // fake engine raises "A - B" → StreamTitle "A - B"; PlayLive(other) → null
```
(Existing `Shows_the_channel_and_what_is_on_with_its_progress` must still pass.)

- [ ] **Step 2–4:** run → FAIL; implement; run → PASS.
- [ ] **Step 5: Commit** — `"Radio: show the song that's playing"`

### Task 6: Part 1 on the TV

- [ ] Deploy to the Pi (`update_baird.sh` path per `docs`/memory; coordinate a Baird restart with the owner).
- [ ] With the owner: Search "kiss" → a Kiss tile first among UK stations; OK plays it, RadioCard shows song; "radio 4" → one Radio 4 tile (Freesat). Hold OK → Add to watchlist → it's in Watchlist. After 60 s listening, Home's Continue watching shows the station. Ask the owner to confirm on screen (don't trust logs alone).
- [ ] Commit any fixes; push branch.

---

## Part 2 — Sonos

### Task 7: Sonos speaker client and discovery

**Files:**
- Create: `Baird/Services/Sonos/SonosSpeaker.cs`, `Baird/Services/Sonos/SonosDiscovery.cs`
- Test: `Baird.Tests/Services/SonosSpeakerTests.cs`

**Interfaces:**
- Produces:
```csharp
public enum SonosState { Playing, Paused, Stopped, Transitioning, Unknown }
public interface ISonosSpeaker
{
    string Room { get; }
    Task<bool> PlayAsync(string url, string title, CancellationToken ct = default);   // SetAVTransportURI + Play; false on any failure
    Task<bool> PauseAsync(CancellationToken ct = default);
    Task<bool> ResumeAsync(CancellationToken ct = default);
    Task<bool> StopAsync(CancellationToken ct = default);
    Task<(SonosState State, string? Uri)> GetStateAsync(CancellationToken ct = default);   // GetTransportInfo + GetMediaInfo CurrentURI
    Task<bool> ChangeVolumeAsync(int delta, CancellationToken ct = default);   // GetVolume/SetVolume, clamped 0..100
    Task<bool> ToggleMuteAsync(CancellationToken ct = default);
}
public sealed class SonosSpeaker : ISonosSpeaker { public SonosSpeaker(string host, string room, HttpClient? http = null); public static string ToSonosUri(string httpUrl, string localHost); }
public static class SonosDiscovery
{
    public static Task<SonosSpeaker?> FindAsync(string? configuredHost, TimeSpan timeout, CancellationToken ct = default);
    internal static string? LocationFrom(string ssdpResponse);
    internal static string? RoomFrom(string deviceDescriptionXml);
}
```
- Calls 3 s timeout each; every method catches and returns false/Unknown (logs `[Sonos] …`), never throws.

- [ ] **Step 1: Failing tests** (fake handler records SOAPACTION header and body)

```csharp
[Fact] public async Task Play_sets_uri_as_radio_then_plays()
// PlayAsync("http://192.168.50.203:9981/stream/channel/u?profile=baird-radio-aac","BBC Radio 4")
// → 1st POST /MediaRenderer/AVTransport/Control, SOAPACTION "urn:schemas-upnp-org:service:AVTransport:1#SetAVTransportURI",
//   body contains "x-rincon-mp3radio://192.168.50.203:9981/stream/channel/u?profile=baird-radio-aac" (XML-escaped) and "BBC Radio 4" and "object.item.audioItem.audioBroadcast"
// → 2nd SOAPACTION "...#Play"; returns true
[Fact] public void ToSonosUri_replaces_loopback_with_the_lan_address()
// ("http://127.0.0.1:9981/x","192.168.50.203") → "x-rincon-mp3radio://192.168.50.203:9981/x"; "localhost" too; a LAN host unchanged
[Fact] public async Task Volume_change_is_clamped()   // GetVolume 98 → +5 → SetVolume DesiredVolume 100
[Fact] public async Task Unreachable_speaker_returns_false_not_throw()
[Fact] public void Room_and_location_parse()
// "HTTP/1.1 200 OK\r\nLOCATION: http://192.168.50.148:1400/xml/device_description.xml\r\n…" → location; "<roomName>Living Room</roomName>" → "Living Room"
```

- [ ] **Step 2–4:** FAIL → implement (SSDP: UDP M-SEARCH to 239.255.255.250:1900, `ST: urn:schemas-upnp-org:device:ZonePlayer:1`, `MX: 2`; first ZonePlayer wins; `configuredHost` from config `SONOS_HOST` skips SSDP and only fetches the description; local address = source address of a UDP socket connected to the speaker) → PASS.
- [ ] **Step 5: Commit** — `"Sonos: control one speaker over the network"`

### Task 8: TvHeadend provisioning

**Files:**
- Modify: `configure_pi.sh` — new numbered section after "9." (follow its style; idempotent).

- [ ] **Step 1: Write the section.** With TvHeadend **stopped**: write `/var/lib/tvheadend/codec/<fixed uuid, e.g. 5ec0a1b9a1c64d2e9b7f0c3d2a1b0c01>` = `{"name":"baird-aac-lc","description":"Baird: AAC-LC for Sonos","codec_name":"aac","profile":1,"tracks":1,"sample_fmt":-1,"sample_rate":48000,"channel_layout":3,"bit_rate":192,"qscale":0}` **first**, then `/var/lib/tvheadend/profile/e72aa1b9529f4c46a60eb4a9a33267e9` with the profile JSON from the spec (`container: 10`, `pro_vcodec: ""`, `pro_acodec: "baird-aac-lc"`, `class: profile-transcode`, `name: baird-radio-aac`, `shield: false`); add an access entry file (fixed uuid) `{"enabled":true,"username":"*","prefix":"<SONOS_HOST>/32","streaming":["basic"],"profile":["e72aa1b9529f4c46a60eb4a9a33267e9"],"webui":false,"admin":false,"dvr":[],"comment":"Baird: the Sonos may stream radio"}` when `SONOS_HOST` is set in `~/.baird/config.ini`, else append the profile uuid to the `*` entry's `profile` list (python3 json edit); restore `webtv-aac` `"profile": 0` (the spike changed it). Owner/mode as the existing files (`stat`). Then start TvHeadend.
- [ ] **Step 2: Verify on the Pi** (TV idle; check `api/status/subscriptions` is empty first): run the section; `systemctl is-active tvheadend` → active; `curl` (no credentials) `…/stream/channel/b74c24519e1f6569b27c57ebc23223e4?profile=baird-radio-aac --max-time 8 | ffprobe -` → `codec_name=aac|profile=LC`. Run the section a second time → same result, no duplicate files. If the speaker-only access entry doesn't let anonymous streaming use the profile (TvHeadend falls back to `mpegts`), use the `*` entry path and note it in the spec.
- [ ] **Step 3: Commit** — `"Pi setup: TvHeadend converts radio to AAC for the Sonos"`

### Task 9: Output mode in PlaybackController

**Files:**
- Modify: `Baird/NewUi/Playback/PlaybackController.cs`
- Test: `Baird.Tests/NewUi/PlaybackControllerSonosTests.cs` (fake `ISonosSpeaker` recording calls; existing fake engine/timers from `PlaybackControllerTests`)

**Interfaces:**
- Consumes: `ISonosSpeaker` (Task 7), `Channel.IsRadio/SonosUrl` (Task 2).
- Produces:
```csharp
public enum AudioOutput { Tv, Sonos }
public ISonosSpeaker? Speaker { get; set; }
public AudioOutput Output { get; }
public bool CanListenOnSonos { get; }   // Speaker != null && Current is live with Channel.SonosUrl != null && (Channel.IsRadio || IsAudioOnly) && Output == Tv
public Task ListenOnSonosAsync();       // speaker.PlayAsync(SonosUrl, Channel.Name); on true: engine.Stop(), Output=Sonos, IsAudioOnly=true, IsLoading=false; on false: Output stays Tv, Failure-free, raises Notice("Living Room isn't answering")
public void ListenOnTv();               // speaker.StopAsync(); Output=Tv; Start(Current.Url, null)
public event Action<string>? Notice;    // UI shows as a toast
```
- Rules while `Output == Sonos`: `PlayLive(ch)` with `ch.SonosUrl != null && ch.IsRadio` → speaker plays it (no engine); otherwise (picture, or no SonosUrl) and `PlayItem` → `speaker.StopAsync()`, `Output = Tv`, normal engine play, `Notice("Playing on the TV")`. `Park()`/`Release` do nothing. `TogglePause()` → `PauseAsync`/`ResumeAsync`, `IsPaused` follows. `Stop()` → `StopAsync()`, `Output = Tv`. History: the watched-minute timer starts when the speaker accepts (no `FileLoaded` comes).
- `public void SpeakerStoppedElsewhere()` → `Output = Tv`, `Current = null`, `Changed` (called by Task 10's poll).

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public async Task Listen_on_sonos_hands_the_stream_to_the_speaker_and_stops_mpv()
[Fact] public async Task Speaker_failure_stays_on_tv_with_a_notice()
[Fact] public async Task Next_radio_station_stays_on_sonos()
[Fact] public async Task Picture_while_on_sonos_falls_back_to_tv()   // PlayLive(tvChannel) → speaker.Stop, engine.Play, Notice "Playing on the TV", Output Tv
[Fact] public async Task Park_is_ignored_on_sonos()                  // Park(); advance ParkGrace → no speaker/engine stop; Released false
[Fact] public async Task Pause_pauses_the_speaker()
[Fact] public async Task Stop_stops_the_speaker()
[Fact] public async Task Sixty_seconds_on_sonos_saves_history()
[Fact] public void Cannot_listen_on_sonos_without_a_sonos_url_or_speaker()
```

- [ ] **Step 2–4:** FAIL → implement → `dotnet test Baird.Tests` all PASS.
- [ ] **Step 5: Commit** — `"Playback: listen on the Sonos, and stay there across stations"`

### Task 10: The TV side — volume, standby, idle, polling

**Files:**
- Modify: `Baird/NewUi/Lifecycle/TvLifecycle.cs` — ctor gains `Func<ISonosSpeaker?>? sonosVolume = null` (returns the speaker only while `Output == Sonos`). Volume/mute keys: if it returns a speaker, `ChangeVolumeAsync(+2/-2)` / `ToggleMuteAsync()`; if that returns false, send the CEC command instead. `OnStandby`, the stream-idle prompt and its screensaver: skip pausing when a speaker is returned. A play/pause key while on the Sonos does not assert the TV (no `PowerOnAsync`/`ChangeInputToThisDeviceAsync`).
- Modify: `Baird/NewUi/NewShellView.cs` — a 5 s `DispatcherTimer` while `Output == Sonos` calls `GetStateAsync`; `Stopped` or a URI not the one Baird gave → `playback.SpeakerStoppedElsewhere()`; `Unknown` three times running → same.
- Test: `Baird.Tests/NewUi/TvLifecycleTests.cs`, `Baird.Tests/NewUi/PlaybackControllerSonosTests.cs`

- [ ] **Step 1: Failing tests**

```csharp
[Fact] public void Volume_keys_go_to_the_sonos_while_listening_there()
[Fact] public void Volume_falls_back_to_cec_when_speaker_fails()
[Fact] public void Standby_does_not_pause_sonos()
[Fact] public void Idle_prompt_is_not_shown_while_on_sonos()
[Fact] public void Play_pause_on_sonos_does_not_wake_the_tv()
[Fact] public void Speaker_stopped_elsewhere_clears_sonos_output()   // poll logic extracted as static SonosWatch.Decide(state, uri, expectedUri, unknownStreak) → bool stop
```

- [ ] **Step 2–4:** FAIL → implement → PASS.
- [ ] **Step 5: Commit** — `"Sonos: volume keys, standby and idle leave it playing; notice when it's stopped elsewhere"`

### Task 11: Menu, RadioCard line, wiring

**Files:**
- Modify: `Baird/NewUi/Screens/PlaybackOverlays.cs:319-326` (`ActionsPanel.Build`) — when `p.CanListenOnSonos`: `($"Listen on {p.Speaker!.Room}", () => _ = p.ListenOnSonosAsync())` first; when `p.Output == Sonos`: `("Listen on the TV", p.ListenOnTv)` first and omit "Subtitles"/"Next audio track".
- Modify: `RadioCard.cs` — `Update(…, string? song = null, string? playingOn = null, string? hint = null)`; non-null `playingOn` shows a pill `● Playing on {playingOn}` (green `T.Ready` dot, `T.Pill` background) under the channel line; non-null `hint` shows bottom-left a key-cap `Hold OK` (1 px Text3 outline, radius 6) followed by the hint text in `T.Text2`. NewShellView passes hint `$"Listen on {room}"` when `CanListenOnSonos`, `"Listen on the TV"` when on the Sonos, else null. `NewShellView.cs:252` passes `playback.Output == Sonos ? playback.Speaker!.Room : null`, and keeps the card visible while on the Sonos (the condition on `IsAudioOnly && !IsLoading` already holds because Task 9 sets them).
- Modify: `NewShellView.cs` — `playback.Notice += m => _ctx.Toast(m)`; discover the speaker at startup in the background (`SonosDiscovery.FindAsync(config["SONOS_HOST"], 3 s)`) and set `playback.Speaker`; pass `() => playback.Output == AudioOutput.Sonos ? playback.Speaker : null` to `TvLifecycle`.
- Test: `Baird.Tests/NewUi/RadioCardTests.cs`, `Baird.Tests/NewUi/ItemActionsTests.cs` (or a new `ActionsPanelSonosTests.cs`)

- [ ] **Step 1: Failing tests**

```csharp
[AvaloniaFact] public void Actions_offer_listen_on_living_room_for_radio()       // Items[0] == "Listen on Living Room"
[AvaloniaFact] public void Actions_offer_listen_on_the_tv_while_on_sonos()      // Items[0] == "Listen on the TV"; no "Subtitles on/off"
[AvaloniaFact] public void Actions_offer_no_sonos_for_tv_channels()
[AvaloniaFact] public void Radio_card_says_where_it_is_playing()               // contains "● Playing on Living Room"
[AvaloniaFact] public void Radio_card_hints_hold_ok()                          // contains "Hold OK" and "Listen on Living Room"; hint null → neither
[AvaloniaFact] public void Home_now_playing_tile_stays_while_on_sonos()        // NewUiContext.NowPlaying non-null after leaving the player
[AvaloniaFact] public void Now_playing_tile_shows_living_room_badge()           // HomeCard gains `string? PlayingOn`; Card draws dark badge: green dot + "Living Room"
[Fact] public void Phone_now_playing_offers_listen_on_living_room()           // NowPlayingSnapshot gains `string? ListenOn` ("Listen on Living Room"/"Listen on the TV", null when not offered); NowPlayingControls gains `Action SwitchOutput`; PhoneRemote command "output" calls it
```
- Also modify: `Baird/NewUi/Remote/INowPlayingSource.cs` (`NowPlayingSnapshot` + `string? ListenOn = null` last), `ShellNowPlaying.cs` (fill it and `SwitchOutput`), `PhoneRemote.cs:15,83` (`SwitchOutput` + command `"output"`), `Baird/Resources/phone-app.js:1155` area (a Now playing button labelled from `ListenOn`, sending `{ t: "output" }`), `Card.cs` (the badge), `NewUiContext.NowPlaying` (sets `PlayingOn` from `Playback.Output`).

- [ ] **Step 2–4:** FAIL → implement → `dotnet test Baird.Tests` all PASS; `dotnet build Baird` 0 warnings added.
- [ ] **Step 5: Commit** — `"Sonos: Listen on Living Room from the player's menu"`

### Task 12: Part 2 on the TV

- [ ] Run `configure_pi.sh`'s new section on the Pi (Task 8), deploy Baird, restart with the owner's OK.
- [ ] **Tell the owner before any sound goes to the Sonos.** With them: play Radio 4 → hold OK → "Listen on Living Room" → sound from the Sonos, RadioCard says "Playing on Living Room"; volume keys change the Sonos; Home and back, TV off → still playing; channel to Kiss (internet) → Sonos; channel to BBC One → TV with "Playing on the TV"; stop on the speaker → Baird notices within ~10 s.
- [ ] Update `docs/superpowers/specs/2026-12-08-radio-and-sonos-design.md` with anything that changed; push; merge to main (local and origin) when the owner is happy.
