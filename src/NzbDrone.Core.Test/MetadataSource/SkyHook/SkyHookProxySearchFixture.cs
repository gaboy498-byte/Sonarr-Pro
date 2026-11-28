using System.Net;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.MetadataSource.SkyHook;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.MetadataSource.SkyHook
{
    [TestFixture]
    public class SkyHookProxySearchFixture : SkyHookFixtureTest
    {
        [TestCase("  Franklin & Bash  ", "term=franklin%20%26%20bash")]
        [TestCase("M*A*S*H", "term=m%2Aa%2As%2Ah")]
        public void should_normalize_and_encode_search_query(string term, string query)
        {
            Subject.SearchForNewSeries(term).Should().ContainSingle();
            Requests.Should().ContainSingle().Which.Url.Query.Should().Be(query);
        }

        [Test]
        public void should_normalize_imdb_and_map_provider_identity()
        {
            var series = Subject.SearchForNewSeriesByImdbId("0496424").Should().ContainSingle().Subject;

            Requests.Should().ContainSingle().Which.Url.Query.Should().Be("term=imdb%3Att0496424");
            series.TvdbId.Should().Be(79488);
            series.ForeignId.Should().Be("79488");
            series.MetadataSource.Should().Be(NzbDrone.Core.MetadataSource.MetadataSourceType.Tvdb);
            series.ImdbId.Should().Be("tt0496424");
        }

        [TestCase(HttpStatusCode.InternalServerError)]
        [TestCase(HttpStatusCode.BadGateway)]
        [TestCase(HttpStatusCode.TooManyRequests)]
        public void should_report_http_failure_without_retrying(HttpStatusCode status)
        {
            Response = request => JsonResponse(request, "{}", status);

            var error = Assert.Throws<SkyHookException>(() => Subject.SearchForNewSeries("Franklin & Bash"));

            error.InnerException.Should().BeAssignableTo<HttpException>().Which.Response.StatusCode.Should().Be(status);
            Requests.Should().ContainSingle();
            ExceptionVerification.ExpectedWarns(2);
        }

        [Test]
        public void should_report_transport_failure()
        {
            Response = _ => throw new WebException("Fixture DNS failure", WebExceptionStatus.NameResolutionFailure);

            Assert.Throws<SkyHookException>(() => Subject.SearchForNewSeriesByImdbId("tt0496424"))
                  .InnerException.Should().BeOfType<WebException>();
            Requests.Should().ContainSingle();
            ExceptionVerification.ExpectedWarns(1);
        }

        [TestCase("not-json")]
        [TestCase("{}")]
        [TestCase("null")]
        public void should_report_invalid_search_response(string json)
        {
            Response = request => JsonResponse(request, json);

            Assert.Throws<SkyHookException>(() => Subject.SearchForNewSeries("House"))
                  .Message.Should().Contain("Invalid response");
            ExceptionVerification.ExpectedWarns(1);
        }

        [TestCase("The Simpsons", "The Simpsons")]
        [TestCase("South Park", "South Park")]
        [TestCase("Franklin & Bash", "Franklin & Bash")]
        [TestCase("House", "House")]
        [TestCase("Mr. D", "Mr. D")]
        [TestCase("Rob & Big", "Rob & Big")]
        [TestCase("M*A*S*H", "M*A*S*H")]

        // [TestCase("imdb:tt0436992", "Doctor Who (2005)")]
        [TestCase("tvdb:78804", "Doctor Who (2005)")]
        [TestCase("tvdbid:78804", "Doctor Who (2005)")]
        [TestCase("tvdbid: 78804 ", "Doctor Who (2005)")]
        public void successful_search(string title, string expected)
        {
            var result = Subject.SearchForNewSeries(title);

            result.Should().NotBeEmpty();

            result[0].Title.Should().Be(expected);

            ExceptionVerification.IgnoreWarns();
        }

        [TestCase("tt0496424", "30 Rock")]
        public void should_search_by_imdb(string title, string expected)
        {
            var result = Subject.SearchForNewSeriesByImdbId(title);

            result.Should().NotBeEmpty();

            result[0].Title.Should().Be(expected);

            ExceptionVerification.IgnoreWarns();
        }

        [TestCase("4565se")]
        public void should_not_search_by_imdb_if_invalid(string title)
        {
            var result = Subject.SearchForNewSeriesByImdbId(title);
            result.Should().BeEmpty();

            Requests.Should().BeEmpty();

            ExceptionVerification.IgnoreWarns();
        }

        [TestCase("tvdbid:")]
        [TestCase("tvdbid: 99999999999999999999")]
        [TestCase("tvdbid: 0")]
        [TestCase("tvdbid: -12")]
        [TestCase("tvdbid:289578")]
        [TestCase("adjalkwdjkalwdjklawjdlKAJD")]
        public void no_search_result(string term)
        {
            var result = Subject.SearchForNewSeries(term);
            result.Should().BeEmpty();

            ExceptionVerification.IgnoreWarns();
        }

        [TestCase("tvdbid:78804")]
        [TestCase("Doctor Who")]
        public void should_return_existing_series_if_found(string term)
        {
            const int tvdbId = 78804;
            var existingSeries = new Series
            {
                TvdbId = tvdbId
            };

            Mocker.GetMock<ISeriesService>().Setup(c => c.FindByTvdbId(tvdbId)).Returns(existingSeries);

            var result = Subject.SearchForNewSeries(term);

            result.Should().Contain(existingSeries);
            result.Should().ContainSingle(c => c.TvdbId == tvdbId);
        }
    }
}
