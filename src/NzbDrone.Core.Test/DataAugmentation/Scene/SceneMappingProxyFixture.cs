using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.DataAugmentation.Scene
{
    [TestFixture]
    public class SceneMappingProxyFixture : HttpFixtureTest<SceneMappingProxy>
    {
        [SetUp]
        public void Setup()
        {
            Response = request =>
            {
                request.Url.FullUri.Should().Be("https://services.sonarr.tv/v1/scenemapping");
                return JsonResponse(request, "[{\"title\":\"Fixture series\",\"searchTitle\":\"Fixture.Series\",\"season\":1,\"tvdbId\":123}]");
            };
        }

        [Test]
        public void fetch_should_return_list_of_mappings()
        {
            var mappings = Subject.Fetch();

            mappings.Should().NotBeEmpty();

            mappings.Should().NotContain(c => c.SearchTerm.IsNullOrWhiteSpace());
            mappings.Should().NotContain(c => c.Title.IsNullOrWhiteSpace());
            mappings.Should().Contain(c => c.SeasonNumber > 0);
        }
    }
}
