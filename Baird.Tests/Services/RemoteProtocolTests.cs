using System;
using System.Text.Json;
using Baird.NewUi.Playback;
using Baird.Services.Remote;
using Xunit;

namespace Baird.Tests.Services
{
    public class RemoteProtocolTests
    {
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
        public void Serialize_nothing_playing()
        {
            using var doc = JsonDocument.Parse(RemoteProtocol.Serialize(new RemoteState(null, null, false, null)));
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("bar").ValueKind);
            Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("title").ValueKind);
        }
    }
}
