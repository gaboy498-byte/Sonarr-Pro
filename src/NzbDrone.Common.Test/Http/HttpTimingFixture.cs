using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Dispatchers;
using NzbDrone.Common.TPL;
using HttpClient = NzbDrone.Common.Http.HttpClient;

namespace NzbDrone.Common.Test.Http
{
    [TestFixture]
    public class HttpTimingFixture
    {
        [TestCase(false)]
        [TestCase(true)]
        public async Task observes_actual_rate_wait_and_http_separately_preserving_the_response_or_error(bool fail)
        {
            var measurements = new List<(HttpTimingPhase Phase, double Ms, int? Code)>();
            var limiter = new Mock<IRateLimitService>(MockBehavior.Strict);
            limiter.Setup(l => l.WaitAndPulseAsync("synthetic.invalid", "1", TimeSpan.FromSeconds(2))).Returns(() => Task.Delay(25));
            var dispatcher = new Mock<IHttpDispatcher>(MockBehavior.Strict);
            var request = new HttpRequest("https://synthetic.invalid/?apikey=synthetic-secret")
            {
                RateLimit = TimeSpan.FromSeconds(2),
                RateLimitKey = "1"
            };
            var response = new HttpResponse(request, new HttpHeader(), Array.Empty<byte>(), HttpStatusCode.OK);
            var error = new WebException("synthetic-secret", WebExceptionStatus.Timeout);
            dispatcher.Setup(d => d.GetResponseAsync(request, It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>())).Returns(async () =>
            {
                await Task.Delay(60);
                if (fail)
                {
                    throw error;
                }

                return response;
            });
            var client = new HttpClient(Array.Empty<IHttpRequestInterceptor>(), new CacheManager(), limiter.Object, dispatcher.Object, LogManager.GetLogger("SyntheticHttp"));
            using (HttpTimingContext.Push((phase, ticks, code) => measurements.Add((phase, ticks * 1000.0 / Stopwatch.Frequency, code))))
            {
                if (fail)
                {
                    Func<Task> run = () => client.ExecuteAsync(request);
                    (await run.Should().ThrowAsync<WebException>()).Which.Should().BeSameAs(error);
                }
                else
                {
                    (await client.ExecuteAsync(request)).Should().BeSameAs(response);
                }
            }

            measurements.Should().HaveCount(2);
            measurements[0].Phase.Should().Be(HttpTimingPhase.RateLimit);
            measurements[0].Ms.Should().BeGreaterThanOrEqualTo(20);
            measurements[1].Phase.Should().Be(HttpTimingPhase.Response);
            measurements[1].Ms.Should().BeGreaterThanOrEqualTo(50);
            measurements[1].Code.Should().Be(fail ? null : 200);
            limiter.VerifyAll();
            dispatcher.VerifyAll();
        }

        [Test]
        public void observer_failure_does_not_escape_and_scope_restores()
        {
            using (HttpTimingContext.Push((_, _, _) => throw new InvalidOperationException("synthetic")))
            {
                Action measure = () => HttpTimingContext.Measure(HttpTimingPhase.Response).Dispose();
                measure.Should().NotThrow();
            }

            HttpTimingContext.Measure(HttpTimingPhase.Response).Should().BeNull();
        }

        [Test]
        public async Task failed_limiter_wait_is_measured_without_dispatch_or_exception_replacement()
        {
            var observed = new List<HttpTimingPhase>();
            var expected = new InvalidOperationException("synthetic limiter failure");
            var limiter = new Mock<IRateLimitService>(MockBehavior.Strict);
            limiter.Setup(l => l.WaitAndPulseAsync("synthetic.invalid", "1", TimeSpan.FromSeconds(2))).ThrowsAsync(expected);
            var dispatcher = new Mock<IHttpDispatcher>(MockBehavior.Strict);
            var client = new HttpClient(Array.Empty<IHttpRequestInterceptor>(), new CacheManager(), limiter.Object, dispatcher.Object, LogManager.GetLogger("SyntheticHttp"));
            var request = new HttpRequest("https://synthetic.invalid/") { RateLimit = TimeSpan.FromSeconds(2), RateLimitKey = "1" };
            using (HttpTimingContext.Push((phase, _, _) => observed.Add(phase)))
            {
                Func<Task> run = () => client.ExecuteAsync(request);
                (await run.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(expected);
            }

            observed.Should().Equal(HttpTimingPhase.RateLimit);
            dispatcher.Invocations.Should().BeEmpty();
        }

        [Test]
        public async Task redirects_record_each_actual_http_attempt_and_rate_wait()
        {
            var observed = new List<(HttpTimingPhase Phase, int? Code)>();
            var request = new HttpRequest("https://synthetic.invalid/first") { RateLimit = TimeSpan.FromSeconds(2), RateLimitKey = "1", AllowAutoRedirect = true };
            var headers = new HttpHeader { { "Location", "https://synthetic.invalid/second" } };
            var dispatcher = new Mock<IHttpDispatcher>(MockBehavior.Strict);
            dispatcher.SetupSequence(d => d.GetResponseAsync(request, It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new HttpResponse(request, headers, Array.Empty<byte>(), HttpStatusCode.Found))
                .ReturnsAsync(new HttpResponse(request, new HttpHeader(), Array.Empty<byte>(), HttpStatusCode.OK));
            var client = new HttpClient(Array.Empty<IHttpRequestInterceptor>(), new CacheManager(), new Mock<IRateLimitService>().Object, dispatcher.Object, LogManager.GetLogger("SyntheticHttp"));
            using (HttpTimingContext.Push((phase, _, code) => observed.Add((phase, code))))
            {
                (await client.ExecuteAsync(request)).StatusCode.Should().Be(HttpStatusCode.OK);
            }

            observed.Should().Equal((HttpTimingPhase.RateLimit, null), (HttpTimingPhase.Response, 302), (HttpTimingPhase.RateLimit, null), (HttpTimingPhase.Response, 200));
            dispatcher.Invocations.Should().HaveCount(2);
        }
    }
}
