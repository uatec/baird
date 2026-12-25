using System;
using System.Linq;

namespace Baird.NewUi.Model
{
    /// <summary>Plain records the new UI works with. The legacy service types never appear above the adapters.</summary>
    public sealed record Channel(string Id, string Number, string Name, string? LogoUrl, string StreamUrl, bool IsRadio = false, string? SonosUrl = null)
    {
        /// <summary>The words for a card: "702  BBC Radio 2", or just the name for a station with no channel number.</summary>
        public string Label => string.IsNullOrEmpty(Number) || Number == "0" ? Name : $"{Number}  {Name}";

        /// <summary>
        /// The channel showing this one an hour later ("Channel 4" → "Channel 4 +1", "More 4" → "More4 +1": spaces and case
        /// don't count); null when there isn't one, and for a +1 channel itself.
        /// </summary>
        public static Channel? PlusOneOf(Channel channel, System.Collections.Generic.IEnumerable<Channel> all)
        {
            static string Key(string n) => new string(n.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '+').ToArray());
            var key = Key(channel.Name);
            if (key.Length == 0 || key.EndsWith("+1", StringComparison.Ordinal) || channel.IsRadio) return null;
            return all.FirstOrDefault(c => c.Id != channel.Id && Key(c.Name) == key + "+1");
        }
    }

    /// <summary>A broadcast. <paramref name="NoInfo"/> marks a stretch the guide has nothing for (shown honestly, still watchable).</summary>
    public sealed record Programme(string Id, string ChannelId, string Title, string? Subtitle, string? Synopsis, DateTimeOffset Start, DateTimeOffset End, bool NoInfo = false,
        string? ImageUrl = null, int? Year = null)
    {
        public bool IsOnAt(DateTimeOffset t) => Start <= t && t < End;

        public double ProgressAt(DateTimeOffset now) =>
            End <= Start ? 0 : Math.Clamp((now - Start).TotalSeconds / (End - Start).TotalSeconds, 0, 1);
    }

    public enum CardKind { Episode, Film, Series, Channel, Provider, Brand, Category }

    /// <summary>Where an item plays: in mpv (TvHeadend, Jellyfin, iPlayer, YouTube) or in the browser (Netflix, Disney+).</summary>
    public enum PlayVia { Mpv, Browser, None }

    /// <summary>
    /// A card on Home. Payload carries what playing it needs: a <see cref="Channel"/> (with its current programme in
    /// <see cref="Programme"/>), or an item id + stream URL + resume point. <see cref="Title"/> is the title it belongs to,
    /// when known (search results), so OK can open its show page.
    /// </summary>
    public sealed record HomeCard(
        CardKind Kind, string Id, string Label, string? Sublabel, string? ImageUrl, double? Progress, string? Badge,
        string Source, PlayVia Via, string? StreamUrl = null, TimeSpan Resume = default, Channel? Channel = null, Programme? Programme = null,
        string? Synopsis = null, CatalogueTitle? Title = null, string? Show = null, CatalogueTitle? Series = null, string? Code = null,
        string? BackdropUrl = null, double? Rating = null, string? PlayingOn = null)
    {
        /// <summary>What to call it while it loads: an episode under its show's name ("The Simpsons"), else its own.</summary>
        public string Heading => Kind == CardKind.Episode && Show is { Length: > 0 } s ? s : Label;

        /// <summary>
        /// The card as Home shows an episode that is playing or was played: headed by its show, with "S1 E3 · Title" under it (the order
        /// Continue watching uses), where a show page's card is the episode's own "3. Title". A YouTube video (no season or number to
        /// speak of) has just its title under its channel. Other cards as they are.
        /// </summary>
        public HomeCard AsEpisodeOfItsShow()
        {
            if (Kind != CardKind.Episode || Show is not { Length: > 0 } show || Code is not { Length: > 0 } code) return this;
            var title = Source == Baird.Services.YouTubeService.SourceName
                ? Label
                : $"{code} \u00B7 {System.Text.RegularExpressions.Regex.Replace(Label, @"^\d+\.\s*", "")}";
            return this with { Label = show, Sublabel = title };
        }

        /// <summary>The line under <see cref="Heading"/>: the episode's own title, when the heading is the show's.</summary>
        public string? Subheading => Heading != Label ? Label : null;

        /// <summary>
        /// How far through it is at <paramref name="now"/>: a programme on a channel by the guide's times (so it moves on while shown,
        /// and none once it has ended or before it starts); anything else as it was given.
        /// </summary>
        public double? ProgressAt(DateTimeOffset now) =>
            Channel != null && Programme is { NoInfo: false } p ? (p.IsOnAt(now) ? p.ProgressAt(now) : null) : Progress;
    }
}
