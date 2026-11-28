using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.DataAugmentation.DailySeries;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DataAugmentation.DailySeries
{
    [TestFixture]
    public class DailySeriesDataProxyFixture : HttpFixtureTest<DailySeriesDataProxy>
    {
        [SetUp]
        public void Setup()
        {
            Response = request =>
            {
                request.Url.FullUri.Should().Be("https://services.sonarr.tv/v1/dailyseries");
                return JsonResponse(request, "[{\"tvdbId\":76104},{\"tvdbId\":75978}]");
            };
        }

        [Test]
        public void should_get_list_of_daily_series()
        {
            var list = Subject.GetDailySeriesIds();
            list.Should().NotBeEmpty();
            list.Should().OnlyHaveUniqueItems();
        }
    }
}
