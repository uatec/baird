using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Microsoft.Extensions.Configuration;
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

        /// <summary>Answers each path from a table (404 for anything else) and records what was asked.</summary>
        private sealed class Stub : HttpMessageHandler
        {
            public readonly Dictionary<string, string> Answers = new();
            public readonly List<string> Asked = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var path = request.RequestUri!.PathAndQuery;
                Asked.Add(path);
                return Task.FromResult(Answers.TryGetValue(path, out var json)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }

        private static JellyseerrService Service(Stub stub) =>
            new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["JELLYSEERR_URL"] = "http://seerr" }).Build(), stub);

        private const string Similar = @"{""results"":[{""id"":679,""title"":""Aliens"",""releaseDate"":""1986-07-18""}]}";

        [Fact]
        public async Task Recommendations_fall_back_to_similar_when_tmdb_has_none()
        {
            var stub = new Stub();
            stub.Answers["/api/v1/movie/348/recommendations?page=1"] = @"{""results"":[]}";
            stub.Answers["/api/v1/movie/348/similar?page=1"] = Similar;
            var r = await Service(stub).GetRecommendationsAsync(348, "movie");
            Assert.Equal(new[] { "Aliens" }, r.Select(x => x.Title));
            Assert.Equal("movie", r[0].MediaType);
            Assert.Equal(new[] { "/api/v1/movie/348/recommendations?page=1", "/api/v1/movie/348/similar?page=1" }, stub.Asked);
        }

        [Fact]
        public async Task Recommendations_fall_back_to_similar_when_recommendations_fail()
        {
            var stub = new Stub();
            stub.Answers["/api/v1/tv/95396/similar?page=1"] = @"{""results"":[{""id"":1,""name"":""Mr. Robot"",""firstAirDate"":""2015-06-24""}]}";
            var r = await Service(stub).GetRecommendationsAsync(95396, "tv");
            Assert.Equal(new[] { "Mr. Robot" }, r.Select(x => x.Title));
            Assert.Equal("tv", r[0].MediaType);
        }

        [Fact]
        public async Task Similar_is_not_asked_when_there_are_recommendations()
        {
            var stub = new Stub();
            stub.Answers["/api/v1/movie/348/recommendations?page=1"] = Similar;
            Assert.Single(await Service(stub).GetRecommendationsAsync(348, "movie"));
            Assert.Single(stub.Asked);
        }
    }
}
