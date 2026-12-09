using System.Collections.Generic;
using Baird.NewUi.Model;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class TvHeadendRadioTests
    {
        private const string RadioTag = "3b02aaaa";

        private static TvHeadendEntry Entry(params string[] tags) =>
            new() { Uuid = "u1", Name = "BBC Radio 2", Number = 702, Icon = "", IconPublicUrl = "", Tags = tags };

        private static Baird.Models.MediaItemData ToItem(TvHeadendEntry e, string baseUrl = "http://tvh:9981") =>
            TvHeadendService.ToItem(e, new HashSet<string> { RadioTag }, baseUrl, "http://tvh:9981/stream/channel/u1?profile=pass", "http://img");

        [Fact]
        public void Entry_tagged_radio_is_radio_with_a_sonos_url()
        {
            var item = ToItem(Entry(RadioTag));
            Assert.True(item.IsRadio);
            Assert.Equal("http://tvh:9981/stream/channel/u1?profile=baird-radio-aac", item.SonosUrl);
            Assert.Equal("702", item.ChannelNumber);
        }

        [Fact]
        public void Tv_channel_has_no_sonos_url()
        {
            var item = ToItem(Entry("some-other-tag"));
            Assert.False(item.IsRadio);
            Assert.Null(item.SonosUrl);
        }

        [Fact]
        public void Entry_with_no_tags_list_is_a_tv_channel()
        {
            var e = Entry(); e.Tags = null!; // TvHeadend sent "tags": null
            var item = ToItem(e);
            Assert.False(item.IsRadio);
            Assert.Equal("702", item.ChannelNumber);
        }

        [Fact]
        public void SonosUrl_never_carries_credentials()
        {
            var url = TvHeadendService.SonosUrlFor("http://user:pw@tvh:9981/", "u1");
            Assert.DoesNotContain("user", url);
            Assert.DoesNotContain("pw", url);
            Assert.DoesNotContain("auth=", url);
            Assert.Equal("http://tvh:9981/stream/channel/u1?profile=baird-radio-aac", url);
        }

        [Fact]
        public void Numberless_channel_label_is_its_name()
        {
            Assert.Equal("Kiss", new Channel("radio:a", "", "Kiss", null, "u").Label);
            Assert.Equal("Kiss", new Channel("radio:a", "0", "Kiss", null, "u").Label);
            Assert.Equal("702  Kiss", new Channel("radio:a", "702", "Kiss", null, "u").Label);
        }
    }
}
