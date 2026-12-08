using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class SeerrAboutTests
    {
        private const string MovieJson = @"{
          ""genres"":[{""id"":1,""name"":""Science Fiction""},{""id"":2,""name"":""Drama""}],
          ""runtime"":116, ""voteAverage"":7.6, ""voteCount"":18000,
          ""releases"":{""results"":[
            {""iso_3166_1"":""US"",""release_dates"":[{""certification"":""PG-13""}]},
            {""iso_3166_1"":""GB"",""release_dates"":[{""certification"":""""},{""certification"":""12A""}]}]},
          ""credits"":{
            ""crew"":[{""name"":""Denis V"",""job"":""Director""},{""name"":""Pat P"",""job"":""Producer""}],
            ""cast"":[{""name"":""E"",""order"":4},{""name"":""B"",""order"":1},{""name"":""A"",""order"":0},{""name"":""D"",""order"":3},{""name"":""C"",""order"":2}]},
          ""relatedVideos"":[
            {""site"":""YouTube"",""type"":""Teaser"",""key"":""tease""},
            {""site"":""YouTube"",""type"":""Trailer"",""key"":""trail""},
            {""site"":""Vimeo"",""type"":""Trailer"",""key"":""vim""}]
        }";

        [Fact]
        public void Movie_details_give_genres_runtime_score_gb_rating_director_cast_and_trailer()
        {
            var a = JellyseerrService.ParseAbout(MovieJson, "movie");
            Assert.Equal(new[] { "Science Fiction", "Drama" }, a.Genres);
            Assert.Equal(116, a.RuntimeMinutes);
            Assert.Equal(7.6, a.VoteAverage);
            Assert.Equal(18000, a.VoteCount);
            Assert.Equal("12A", a.Certification);
            Assert.Equal(new[] { "Denis V" }, a.Directors);
            Assert.Equal(new[] { "A", "B", "C" }, a.Cast);
            Assert.Equal("trail", a.TrailerKey);
        }

        [Fact]
        public void Tv_details_use_created_by_episode_runtime_and_content_rating()
        {
            var a = JellyseerrService.ParseAbout(@"{""createdBy"":[{""name"":""Vince G""}],""episodeRunTime"":[45],
                ""contentRatings"":{""results"":[{""iso_3166_1"":""US"",""rating"":""TV-MA""},{""iso_3166_1"":""GB"",""rating"":""15""}]}}", "tv");
            Assert.Equal(new[] { "Vince G" }, a.Directors);
            Assert.Equal(45, a.RuntimeMinutes);
            Assert.Equal("15", a.Certification);
        }

        [Fact]
        public void Only_a_teaser_is_used_when_there_is_no_trailer()
        {
            var a = JellyseerrService.ParseAbout(@"{""relatedVideos"":[{""site"":""YouTube"",""type"":""Clip"",""key"":""clip""},{""site"":""YouTube"",""type"":""Teaser"",""key"":""tease""}]}", "movie");
            Assert.Equal("tease", a.TrailerKey);
        }

        [Fact]
        public void Missing_fields_give_empty_lists_and_nulls()
        {
            var a = JellyseerrService.ParseAbout("{}", "movie");
            Assert.Empty(a.Genres);
            Assert.Null(a.RuntimeMinutes);
            Assert.Null(a.VoteAverage);
            Assert.Equal(0, a.VoteCount);
            Assert.Null(a.Certification);
            Assert.Empty(a.Directors);
            Assert.Empty(a.Cast);
            Assert.Null(a.TrailerKey);
        }
    }
}
