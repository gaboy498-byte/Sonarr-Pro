using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.DataAugmentation.Xem;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Providers
{
    [TestFixture]
    public class XemProxyFixture : HttpFixtureTest<XemProxy>
    {
        [SetUp]
        public void Setup()
        {
            Response = request =>
            {
                request.Url.Host.Should().Be("thexem.info");
                if (request.Url.Path.EndsWith("/havemap"))
                {
                    return JsonResponse(request, ReadAllText("Files/Xem/Ids.txt"));
                }

                request.Url.Path.Should().EndWith("/all");
                if (request.Url.Query.Contains("id=12345") || request.Url.Query.Contains("id=279042"))
                {
                    return JsonResponse(request, ReadAllText("Files/Xem/Failure.txt"));
                }

                var mapping = Newtonsoft.Json.Linq.JObject.Parse(ReadAllText("Files/Xem/Mappings.txt"));
                ((Newtonsoft.Json.Linq.JArray)mapping["data"]).Add(Newtonsoft.Json.Linq.JObject.Parse("{\"tvdb\":{\"season\":1,\"episode\":3},\"scene\":null}"));
                return JsonResponse(request, mapping.ToString());
            };
        }

        [Test]
        public void get_series_ids()
        {
            var ids = Subject.GetXemSeriesIds();

            ids.Should().NotBeEmpty();
            ids.Should().Contain(i => i == 73141);
        }

        [TestCase(12345, Description = "invalid id")]
        [TestCase(279042, Description = "no single connection")]
        public void should_return_empty_when_known_error(int id)
        {
            Subject.GetSceneTvdbMappings(id).Should().BeEmpty();
        }

        [TestCase(82807)]
        [TestCase(73141, Description = "American Dad!")]
        public void should_get_mapping(int seriesId)
        {
            var result = Subject.GetSceneTvdbMappings(seriesId);

            result.Should().NotBeEmpty();
            result.Should().OnlyContain(c => c.Scene != null);
            result.Should().OnlyContain(c => c.Tvdb != null);
        }

        [TestCase(78916)]
        public void should_filter_out_episodes_without_scene_mapping(int seriesId)
        {
            var result = Subject.GetSceneTvdbMappings(seriesId);

            result.Should().NotContain(c => c.Tvdb == null);
        }
    }
}
