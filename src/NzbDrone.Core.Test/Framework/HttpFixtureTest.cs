using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Cloud;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Dispatchers;
using NzbDrone.Common.TPL;

namespace NzbDrone.Core.Test.Framework
{
    public abstract class HttpFixtureTest<TSubject> : CoreTest<TSubject>
        where TSubject : class
    {
        protected List<HttpRequest> Requests { get; private set; }
        protected Func<HttpRequest, HttpResponse> Response { get; set; }

        [SetUp]
        public void HttpFixtureSetup()
        {
            Requests = new List<HttpRequest>();
            Response = _ => throw new InvalidOperationException("No fixture response configured; external HTTP is disabled.");

            var dispatcher = new Mock<IHttpDispatcher>(MockBehavior.Strict);
            dispatcher.Setup(d => d.GetResponseAsync(It.IsAny<HttpRequest>(), It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>()))
                      .Returns((HttpRequest request, CookieContainer cookies, CancellationToken token) =>
                      {
                          Requests.Add(request);
                          return Task.FromResult(Response(request));
                      });

            Mocker.SetConstant<ISonarrCloudRequestBuilder>(new SonarrCloudRequestBuilder());
            Mocker.SetConstant<IHttpClient>(new HttpClient(Array.Empty<IHttpRequestInterceptor>(), new CacheManager(), Mock.Of<IRateLimitService>(), dispatcher.Object, TestLogger));
        }

        protected HttpResponse JsonResponse(HttpRequest request, string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            return new HttpResponse(request, new HttpHeader { ContentType = "application/json" }, json, status);
        }
    }
}
