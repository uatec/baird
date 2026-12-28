using System;
using System.Text.Json;
using Baird.NewUi.Playback;
using Baird.Services.Remote;
using Xunit;

namespace Baird.Tests.Services
{
    public class RemoteProtocolTests
    {
        [Fact]
        public void Netflix_codes_require_six_ascii_digits_and_are_redacted()
        {
            RemoteCommand? Parse(string code) => RemoteProtocol.Parse($$"""{"t":"signIn","provider":"Netflix","id":1,"op":"verify","code":"{{code}}"}""");
            var request = Assert.IsType<SignInRequest>(Parse("012345"));
            Assert.True(RemoteProtocol.IsAppRequest(request));
            Assert.Equal("012345", request.Code);
            Assert.DoesNotContain("012345", request.ToString());
            Assert.Null(Parse("12345"));
            Assert.Null(Parse("1234567"));
            Assert.Null(Parse("12345a"));
            Assert.Null(Parse("１２３４５６"));
        }

        [Theory]
        [InlineData("up", RemoteKey.Up)]
        [InlineData("down", RemoteKey.Down)]
        [InlineData("left", RemoteKey.Left)]
        [InlineData("right", RemoteKey.Right)]
        [InlineData("ok", RemoteKey.Ok)]
        [InlineData("back", RemoteKey.Back)]
        [InlineData("home", RemoteKey.Home)]
        [InlineData("guide", RemoteKey.Guide)]
        [InlineData("playpause", RemoteKey.PlayPause)]
        [InlineData("chup", RemoteKey.ChannelUp)]
        [InlineData("chdown", RemoteKey.ChannelDown)]
        [InlineData("volup", RemoteKey.VolumeUp)]
        [InlineData("voldown", RemoteKey.VolumeDown)]
        [InlineData("mute", RemoteKey.Mute)]
        [InlineData("power", RemoteKey.Power)]
        [InlineData("0", RemoteKey.D0)]
        [InlineData("1", RemoteKey.D1)]
        [InlineData("2", RemoteKey.D2)]
        [InlineData("3", RemoteKey.D3)]
        [InlineData("4", RemoteKey.D4)]
        [InlineData("5", RemoteKey.D5)]
        [InlineData("6", RemoteKey.D6)]
        [InlineData("7", RemoteKey.D7)]
        [InlineData("8", RemoteKey.D8)]
        [InlineData("9", RemoteKey.D9)]
        public void Parses_each_key_name(string name, RemoteKey expected)
        {
            Assert.Equal(new KeyCommand(expected, true), RemoteProtocol.Parse($"{{\"t\":\"key\",\"key\":\"{name}\",\"down\":true}}"));
            Assert.Equal(new KeyCommand(expected, false), RemoteProtocol.Parse($"{{\"t\":\"key\",\"key\":\"{name}\",\"down\":false}}"));
        }

        [Fact]
        public void Parses_text_backspace_seek()
        {
            Assert.Equal(new TextCommand("hi"), RemoteProtocol.Parse("{\"t\":\"text\",\"text\":\"hi\"}"));
            Assert.Equal(new TextCommand("ab"), RemoteProtocol.Parse("{\"t\":\"text\",\"text\":\"a\\u0000\\nb\"}"));
            Assert.Equal(new BackspaceCommand(), RemoteProtocol.Parse("{\"t\":\"backspace\"}"));
            Assert.Equal(new SeekCommand(0.5), RemoteProtocol.Parse("{\"t\":\"seek\",\"fraction\":0.5}"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{")]
        [InlineData("[]")]
        [InlineData("{\"t\":\"key\",\"key\":\"nuke\",\"down\":true}")]
        [InlineData("{\"t\":\"seek\",\"fraction\":\"x\"}")]
        [InlineData("{\"t\":\"zzz\"}")]
        public void Malformed_messages_parse_to_null(string json) => Assert.Null(RemoteProtocol.Parse(json));

        [Theory]
        [InlineData("")]
        [InlineData("\\n")]
        [InlineData("\\u0000\\t\\r\\n")]
        public void Text_with_nothing_left_to_type_parses_to_null(string text) =>
            Assert.Null(RemoteProtocol.Parse("{\"t\":\"text\",\"text\":\"" + text + "\"}"));

        [Fact]
        public void Text_over_200_chars_parses_to_null()
        {
            Assert.Null(RemoteProtocol.Parse("{\"t\":\"text\",\"text\":\"" + new string('a', 201) + "\"}"));
            Assert.NotNull(RemoteProtocol.Parse("{\"t\":\"text\",\"text\":\"" + new string('a', 200) + "\"}"));
        }

        [Fact]
        public void Parses_the_phone_apps_requests()
        {
            Assert.Equal(new SearchRequest(3, "gavin"), RemoteProtocol.Parse("""{"t":"search","id":3,"q":"gavin"}"""));
            Assert.Equal(new SearchRequest(4, ""), RemoteProtocol.Parse("""{"t":"search","id":4,"q":""}"""));
            Assert.Equal(new ShowRequest(5, "0123456789abcdef"), RemoteProtocol.Parse("""{"t":"show","id":5,"ref":"0123456789abcdef"}"""));
            Assert.Equal(new PlayRequest(6, "0123456789abcdef"), RemoteProtocol.Parse("""{"t":"play","id":6,"ref":"0123456789abcdef"}"""));
            var a = Assert.IsType<ActionRequest>(RemoteProtocol.Parse("""{"t":"action","id":7,"ref":"r","action":"request","confirmed":false,"seasons":[3,4]}"""));
            Assert.Equal((7, "r", "request", false), (a.Id, a.Ref, a.Action, a.Confirmed));
            Assert.Equal(new[] { 3, 4 }, a.Seasons);
            var d = Assert.IsType<ActionRequest>(RemoteProtocol.Parse("""{"t":"action","id":8,"ref":"r","action":"delete","confirmed":true,"seasons":null}"""));
            Assert.True(d.Confirmed);
            Assert.Null(d.Seasons);
            var bare = Assert.IsType<ActionRequest>(RemoteProtocol.Parse("""{"t":"action","id":9,"ref":"r","action":"watchlist"}"""));
            Assert.False(bare.Confirmed); // not confirmed unless it says so
            Assert.Null(bare.Seasons);
            Assert.Equal(new SeasonRequest(10, "r", 4), RemoteProtocol.Parse("""{"t":"season","id":10,"ref":"r","number":4}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"season","id":10,"ref":"r"}"""));            // no number
            Assert.Null(RemoteProtocol.Parse("""{"t":"season","id":10,"ref":"r","number":-1}""")); // not a season
            Assert.Null(RemoteProtocol.Parse("""{"t":"season","id":10,"ref":"r","number":"4"}""")); // not a number
        }

        [Theory]
        [InlineData("""{"t":"search","q":"x"}""")]                                 // no id
        [InlineData("""{"t":"search","id":"1","q":"x"}""")]                        // id not a number
        [InlineData("""{"t":"search","id":1.5,"q":"x"}""")]
        [InlineData("""{"t":"search","id":1}""")]                                  // no query
        [InlineData("""{"t":"search","id":1,"q":5}""")]
        [InlineData("""{"t":"show","id":1}""")]                                    // no ref
        [InlineData("""{"t":"show","id":1,"ref":""}""")]
        [InlineData("""{"t":"play","id":1,"ref":7}""")]
        [InlineData("""{"t":"action","id":1,"ref":"r"}""")]                        // no action
        [InlineData("""{"t":"action","id":1,"ref":"r","action":"delete","confirmed":"yes"}""")]
        [InlineData("""{"t":"action","id":1,"ref":"r","action":"request","seasons":["1"]}""")]
        [InlineData("""{"t":"action","id":1,"ref":"r","action":"request","seasons":5}""")]
        public void Malformed_requests_parse_to_null(string json) => Assert.Null(RemoteProtocol.Parse(json));

        [Fact]
        public void Search_over_200_chars_parses_to_null()
        {
            Assert.Null(RemoteProtocol.Parse("{\"t\":\"search\",\"id\":1,\"q\":\"" + new string('a', 201) + "\"}"));
            Assert.NotNull(RemoteProtocol.Parse("{\"t\":\"search\",\"id\":1,\"q\":\"" + new string('a', 200) + "\"}"));
        }

        [Fact]
        public void Seek_fraction_is_clamped()
        {
            Assert.Equal(new SeekCommand(1), RemoteProtocol.Parse("{\"t\":\"seek\",\"fraction\":1.7}"));
            Assert.Equal(new SeekCommand(0), RemoteProtocol.Parse("{\"t\":\"seek\",\"fraction\":-3}"));
        }

        [Fact]
        public void Serialize_input()
        {
            using var with = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState(null, null, false, null, new InputEcho("channel", "10", "No channel 10", true))));
            var i = with.RootElement.GetProperty("input");
            Assert.Equal("channel", i.GetProperty("kind").GetString());
            Assert.Equal("10", i.GetProperty("text").GetString());
            Assert.Equal("No channel 10", i.GetProperty("hint").GetString());
            Assert.True(i.GetProperty("error").GetBoolean());
            using var hintless = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState(null, null, false, null, new InputEcho("search", "gav", null))));
            Assert.Equal(JsonValueKind.Null, hintless.RootElement.GetProperty("input").GetProperty("hint").ValueKind);
            Assert.False(hintless.RootElement.GetProperty("input").GetProperty("error").GetBoolean());
            using var none = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState(null, null, false, null)));
            Assert.Equal(JsonValueKind.Null, none.RootElement.GetProperty("input").ValueKind);
        }

        [Fact]
        public void Serialize_vod_state()
        {
            var bar = new ScrubBar(false, 0.25, TimeSpan.FromMinutes(40), default, "10:00", "20:00", "40:00");
            using var doc = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState("Show", "S1E2", true, bar)));
            var root = doc.RootElement;
            Assert.Equal("state", root.GetProperty("t").GetString());
            Assert.Equal("Show", root.GetProperty("title").GetString());
            Assert.True(root.GetProperty("paused").GetBoolean());
            var b = root.GetProperty("bar");
            Assert.False(b.GetProperty("live").GetBoolean());
            Assert.Equal(JsonValueKind.Null, b.GetProperty("leftEdgeMs").ValueKind);
            Assert.Equal(0.25, b.GetProperty("fraction").GetDouble());
            Assert.Equal(2400, b.GetProperty("lengthS").GetDouble());
            Assert.Equal("20:00", b.GetProperty("mid").GetString());
        }

        [Fact]
        public void Serialize_live_state_has_unix_ms_left_edge()
        {
            var edge = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
            var bar = new ScrubBar(true, 1, TimeSpan.FromMinutes(30), edge, "a", "b", "c");
            using var doc = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState("BBC One", null, false, bar)));
            Assert.Equal(1_700_000_000_000, doc.RootElement.GetProperty("bar").GetProperty("leftEdgeMs").GetInt64());
        }

        [Fact]
        public void Parses_now_playing_controls_and_request()
        {
            Assert.Equal(new SubtitlesCommand(), RemoteProtocol.Parse("""{"t":"subtitles"}"""));
            Assert.Equal(new AudioCommand(), RemoteProtocol.Parse("""{"t":"audio"}"""));
            Assert.Equal(new StartOverCommand(), RemoteProtocol.Parse("""{"t":"startover"}"""));
            Assert.Equal(new StopCommand(), RemoteProtocol.Parse("""{"t":"stop"}"""));
            Assert.Equal(new JumpToLiveCommand(), RemoteProtocol.Parse("""{"t":"live"}"""));
            Assert.Equal(new OutputCommand(), RemoteProtocol.Parse("""{"t":"output"}"""));
            Assert.Equal(new NowPlayingRequest(4), RemoteProtocol.Parse("""{"t":"nowplaying","id":4}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"nowplaying"}"""));          // no id
            Assert.Null(RemoteProtocol.Parse("""{"t":"nowplaying","id":"4"}"""));
        }

        [Fact]
        public void Parses_a_skip_within_ten_minutes()
        {
            Assert.Equal(new SkipCommand(-10), RemoteProtocol.Parse("""{"t":"skip","seconds":-10}"""));
            Assert.Equal(new SkipCommand(30), RemoteProtocol.Parse("""{"t":"skip","seconds":30}"""));
            Assert.Equal(new SkipCommand(600), RemoteProtocol.Parse("""{"t":"skip","seconds":600}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"skip","seconds":601}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"skip","seconds":-601}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"skip","seconds":"30"}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"skip","seconds":1.5}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"skip"}"""));
        }

        [Fact]
        public void Serialize_now_playing()
        {
            var info = new NowPlayingInfo("live", "abc", "Channel 4 · 104", "21:15", false, null, false, true, "Channel 4");
            using var doc = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState("Bake Off", "Channel 4", false, null, NowPlaying: info)));
            var n = doc.RootElement.GetProperty("nowPlaying");
            Assert.Equal("live", n.GetProperty("kind").GetString());
            Assert.Equal("abc", n.GetProperty("ref").GetString());
            Assert.Equal("Channel 4 · 104", n.GetProperty("subtitle").GetString());
            Assert.Equal("21:15", n.GetProperty("endsAt").GetString());
            Assert.False(n.GetProperty("subtitlesOn").GetBoolean());
            Assert.Equal(JsonValueKind.Null, n.GetProperty("audio").ValueKind); // not offered
            Assert.False(n.GetProperty("canStartOver").GetBoolean());
            Assert.True(n.GetProperty("canJumpToLive").GetBoolean());
            Assert.Equal("Channel 4", n.GetProperty("channel").GetString());
            Assert.False(n.GetProperty("autoplay").GetBoolean());
            Assert.Equal(JsonValueKind.Null, n.GetProperty("listenOn").ValueKind); // not offered

            var radio = new NowPlayingInfo("live", "r", null, null, null, null, false, false, "BBC Radio 2", ListenOn: "Play on Sonos");
            using var r = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState("BBC Radio 2", null, false, null, NowPlaying: radio)));
            Assert.Equal("Play on Sonos", r.RootElement.GetProperty("nowPlaying").GetProperty("listenOn").GetString());

            var offered = new NowPlayingInfo("vod", null, null, null, null, "English", true, false, null, Autoplay: true);
            using var vod = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState("Loki", null, false, null, NowPlaying: offered)));
            var v = vod.RootElement.GetProperty("nowPlaying");
            Assert.Equal(JsonValueKind.Null, v.GetProperty("subtitlesOn").ValueKind); // not offered
            Assert.Equal("English", v.GetProperty("audio").GetString());
            Assert.True(v.GetProperty("autoplay").GetBoolean());

            using var none = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState(null, null, false, null)));
            Assert.Equal(JsonValueKind.Null, none.RootElement.GetProperty("nowPlaying").ValueKind);
        }

        [Fact]
        public void Toast_message()
        {
            using var doc = JsonDocument.Parse(RemoteProtocol.Toast("There's only one audio track"));
            Assert.Equal("toast", doc.RootElement.GetProperty("t").GetString());
            Assert.Equal("There's only one audio track", doc.RootElement.GetProperty("message").GetString());
        }

        [Fact]
        public void Serialize_nothing_playing()
        {
            using var doc = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState(null, null, false, null)));
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("bar").ValueKind);
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("title").ValueKind);
        }
    }
}
