using System;
using System.Net;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NzbDrone.Core.MetadataSource.SkyHook;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MetadataSource.SkyHook
{
    public abstract class SkyHookFixtureTest : HttpFixtureTest<SkyHookProxy>
    {
        [SetUp]
        public void SkyHookFixtureSetup()
        {
            var shows = JObject.Parse(ReadAllText("Files/Metadata/skyhook-shows.json"));
            var searches = JObject.Parse(ReadAllText("Files/Metadata/skyhook-search.json"));

            Response = request =>
            {
                request.Method.ToString().Should().Be("GET");
                request.Url.Host.Should().Be("skyhook.sonarr.tv");
                request.Url.Scheme.Should().Be("https");

                if (request.Url.Path.StartsWith("/v1/tvdb/shows/en/", StringComparison.Ordinal))
                {
                    var id = request.Url.Path.Substring("/v1/tvdb/shows/en/".Length);
                    var show = shows[id];
                    return JsonResponse(request, show?.ToString() ?? "{}", show == null ? HttpStatusCode.NotFound : HttpStatusCode.OK);
                }

                request.Url.Path.Should().Be("/v1/tvdb/search/en/");
                var query = Uri.UnescapeDataString(request.Url.Query);
                query.Should().StartWith("term=");
                var results = searches[query.Substring("term=".Length)];
                results.Should().NotBeNull("every requested search must have an explicit fixture");
                var response = new JArray();
                foreach (var id in results)
                {
                    response.Add(shows[id.ToString()].DeepClone());
                }

                return JsonResponse(request, response.ToString());
            };
        }
    }
}
