using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MonoTorrent;
using MonoTorrent.Trackers;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download.MagnetMetadata;
using ReusableTasks;

namespace NzbDrone.Core.Test.Download.MagnetMetadata
{
    [TestFixture]
    public class MagnetMetadataDiscoveryFixture
    {
        [Test]
        public async Task overflow_trackers_should_share_shutdown_deadline_without_expanding_diagnostics()
        {
            var cache = Path.Combine(Path.GetTempPath(), "sonarr-deadline-overflow-" + Guid.NewGuid().ToString("N"));
            var diagnostics = new MagnetMetadataDiagnostics();
            using var nativeStop = new CancellationTokenSource();
            var native = new Mock<ITracker>();
            async ReusableTask<AnnounceResponse> Block(AnnounceRequest request, CancellationToken token)
            {
                await Task.Delay(Timeout.Infinite, token);
                return null;
            }

            native.Setup(t => t.AnnounceAsync(It.IsAny<AnnounceRequest>(), It.IsAny<CancellationToken>()))
                .Returns((AnnounceRequest request, CancellationToken token) => Block(request, token));
            try
            {
                using var observer = new MagnetMetadataDiscoveryObserver(MagnetMetadataResolver.CreateEngineSettings(cache), diagnostics);
                for (var i = 0; i < 16; i++)
                {
                    observer.CreateTracker(new Uri("http://synthetic.invalid/" + i), Factories.Default);
                }

                var factories = Factories.Default.WithTrackerCreator("http", _ => native.Object);
                var request = new AnnounceRequest(InfoHashes.FromV1(new InfoHash(new byte[20]))).WithClientEvent(TorrentEvent.Stopped);
                async Task Announce(ITracker tracker)
                {
                    await tracker.AnnounceAsync(request, nativeStop.Token);
                }

                var pending = Announce(observer.CreateTracker(new Uri("http://private-test-marker.example/17"), factories));
                Task later = null;
                var clock = Stopwatch.StartNew();
                try
                {
                    try
                    {
                        await pending.WaitAsync(TimeSpan.FromSeconds(7));
                        Assert.Fail("Overflow tracker did not cancel");
                    }
                    catch (OperationCanceledException)
                    {
                        nativeStop.IsCancellationRequested.Should().BeFalse();
                    }

                    clock.Elapsed.Should().BeGreaterThan(TimeSpan.FromSeconds(4.5)).And.BeLessThan(TimeSpan.FromSeconds(6.5));
                    later = Announce(observer.CreateTracker(new Uri("http://private-test-marker.example/18"), factories));
                    try
                    {
                        await later.WaitAsync(TimeSpan.FromSeconds(1));
                        Assert.Fail("Later overflow tracker reset the shared deadline");
                    }
                    catch (OperationCanceledException)
                    {
                        nativeStop.IsCancellationRequested.Should().BeFalse();
                    }
                }
                finally
                {
                    await nativeStop.CancelAsync();
                    try
                    {
                        await pending;
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    if (later != null)
                    {
                        try
                        {
                            await later;
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
            }
            finally
            {
                if (Directory.Exists(cache))
                {
                    Directory.Delete(cache, true);
                }
            }

            diagnostics.TrackerStats.Should().Contain("TrackerSlotsOmitted=2");
            diagnostics.TrackerHosts.Should().NotContain("T17").And.NotContain("private-test-marker");
        }

        [TestCase("https://tracker.opentrackr.org/announce", "tracker.opentrackr.org")]
        [TestCase("http://TRACKER.OPENBITTORRENT.COM/announce", "tracker.openbittorrent.com")]
        [TestCase("https://tracker.zhuqiy.com/announce", "tracker.zhuqiy.com")]
        [TestCase("https://private-test-marker.example/announce", "Redacted")]
        [TestCase("https://tracker.opentrackr.org.private-test-marker.example/announce", "Redacted")]
        [TestCase("https://private-test-marker@tracker.opentrackr.org/announce", "Redacted")]
        [TestCase("https://tracker.opentrackr.org/announce?passkey=private-test-marker", "Redacted")]
        [TestCase("https://127.0.0.1/announce", "Redacted")]
        public void should_only_identify_exact_public_tracker_hosts(string value, string expected)
        {
            MagnetMetadataDiscoveryObserver.DiagnosticTrackerHost(new Uri(value)).Should().Be(expected);
        }

        [Test]
        public async Task stopped_announces_should_share_one_deadline_across_families_and_later_calls()
        {
            using var owner = new MagnetMetadataAnnounceCancellation(TimeSpan.FromMilliseconds(100));
            using var ipv4 = owner.Link(true, CancellationToken.None);
            using var ipv6 = owner.Link(true, CancellationToken.None);
            var clock = Stopwatch.StartNew();
            await Task.Delay(Timeout.Infinite, ipv4.Token).ContinueWith(_ => { });
            ipv6.IsCancellationRequested.Should().BeTrue();
            owner.ShutdownDeadlineExpired.Should().BeTrue();
            using var later = owner.Link(true, CancellationToken.None);
            later.IsCancellationRequested.Should().BeTrue("later announces must not reset the shared deadline");
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        }

        [Test]
        public void discovery_cancellation_should_not_skip_internal_cleanup_announces()
        {
            using var caller = new CancellationTokenSource();
            using var owner = new MagnetMetadataAnnounceCancellation();
            owner.SetDiscoveryToken(caller.Token);
            using var discovery = owner.Link(false, CancellationToken.None);
            caller.Cancel();
            discovery.IsCancellationRequested.Should().BeTrue();
            using var shutdown = owner.Link(true, CancellationToken.None);
            shutdown.IsCancellationRequested.Should().BeFalse("shutdown has its own bounded cleanup opportunity");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void should_preserve_native_tracker_cancellation(bool stopped)
        {
            using var native = new CancellationTokenSource();
            using var owner = new MagnetMetadataAnnounceCancellation();
            using var linked = owner.Link(stopped, native.Token);
            native.Cancel();
            linked.IsCancellationRequested.Should().BeTrue();
        }

        [Test]
        public async Task stopped_deadline_should_reach_forwarded_http_and_dispose_after_completion()
        {
            var handler = new RecordingHandler { WaitForCancellation = true };
            var events = new List<string>();
            using var owner = new MagnetMetadataAnnounceCancellation(TimeSpan.FromMilliseconds(100));
            using var shutdown = owner.Link(true, CancellationToken.None);
            using (var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(handler), events.Add, AddressFamily.InterNetwork))
            {
                try
                {
                    await observed.GetAsync("https://synthetic.invalid/secret", shutdown.Token);
                    Assert.Fail("The blocked HTTP request must be cancelled");
                }
                catch (OperationCanceledException)
                {
                    events.Should().Contain("IPv4.HttpCanceled");
                }
            }

            handler.WasDisposed.Should().BeTrue();
            owner.ShutdownDeadlineExpired.Should().BeTrue();
        }

        [TestCase(AddressFamily.InterNetwork, SocketError.TryAgain)]
        [TestCase(AddressFamily.InterNetworkV6, SocketError.HostNotFound)]
        public void should_classify_dns_failures_without_exposing_exception_details(AddressFamily family, SocketError error)
        {
            var events = new List<string>();
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(new DnsFailureHandler(error)), events.Add, family);
            Assert.ThrowsAsync<HttpRequestException>(() => observed.GetAsync("https://synthetic.invalid/secret?passkey=private-test-marker"));
            var prefix = family == AddressFamily.InterNetwork ? "IPv4." : "IPv6.";
            events.Should().Contain(prefix + "HttpFailure_NameResolutionError").And.Contain(prefix + "Socket_" + error);
            string.Join(",", events).Should().NotContain("private-test-marker").And.NotContain("synthetic.invalid");
        }

        [Test]
        public void should_report_tracker_hostname_observation_availability()
        {
            new MagnetMetadataDiagnostics().ToString().Should().Contain("TrackerHosts=Unavailable");
        }

        [Test]
        public void independent_resolutions_should_have_distinguishable_sanitized_summaries()
        {
            var first = new MagnetMetadataDiagnostics();
            var second = new MagnetMetadataDiagnostics();

            first.ToString().Should().NotBe(second.ToString(), "concurrent failures must be attributable to their own resolution");
        }

        [Test]
        public async Task should_preserve_http_defaults_explicit_headers_options_and_response_ownership()
        {
            var handler = new RecordingHandler();
            using var original = new HttpClient(handler)
            {
                BaseAddress = new Uri("https://synthetic.invalid/"),
                Timeout = TimeSpan.FromSeconds(7),
                MaxResponseContentBufferSize = 1024,
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
            };
            original.DefaultRequestHeaders.Add("Authorization", "Bearer private-test-marker");
            original.DefaultRequestHeaders.Add("X-Default", "default-value");
            var observations = new List<string>();
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(original, observations.Add, AddressFamily.InterNetwork);
            using var request = new HttpRequestMessage(HttpMethod.Get, "announce?passkey=private-test-marker")
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact
            };
            request.Headers.Add("X-Default", "explicit-value");
            request.Options.Set(new HttpRequestOptionsKey<int>("test-option"), 42);
            using var response = await observed.SendAsync(request);

            handler.Authorization.Should().Be("Bearer private-test-marker");
            handler.DefaultHeader.Should().Be("explicit-value");
            handler.Option.Should().Be(42);
            handler.Version.Should().Be(HttpVersion.Version11);
            handler.VersionPolicy.Should().Be(HttpVersionPolicy.RequestVersionExact);
            response.RequestMessage.Should().BeSameAs(request);
            (await response.Content.ReadAsStringAsync()).Should().Be("safe synthetic response");
            observations.Should().Equal("IPv4.HttpSendStarted", "IPv4.HttpStatus_200");
            string.Join(",", observations).Should().NotContain("private-test-marker").And.NotContain("synthetic.invalid");
            observed.Timeout.Should().Be(TimeSpan.FromSeconds(7));
            observed.MaxResponseContentBufferSize.Should().Be(1024);
            observed.DefaultRequestVersion.Should().Be(HttpVersion.Version20);
            observed.DefaultVersionPolicy.Should().Be(HttpVersionPolicy.RequestVersionOrLower);
        }

        [Test]
        public async Task observer_failure_should_not_change_http_result()
        {
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(new RecordingHandler()), _ => throw new InvalidOperationException("secret"), AddressFamily.InterNetworkV6);
            using var response = await observed.GetAsync("https://synthetic.invalid/announce");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        [Test]
        public void should_preserve_http_buffer_limit()
        {
            var original = new HttpClient(new RecordingHandler()) { MaxResponseContentBufferSize = 4 };
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(original, _ => { }, AddressFamily.InterNetwork);
            Assert.ThrowsAsync<HttpRequestException>(() => observed.GetAsync("https://synthetic.invalid/announce"));
        }

        [Test]
        public void should_propagate_cancellation_and_sanitize_transport_failure()
        {
            var events = new List<string>();
            var handler = new RecordingHandler { WaitForCancellation = true };
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(handler), events.Add, AddressFamily.InterNetwork);
            using var stop = new CancellationTokenSource(20);
            Assert.ThrowsAsync<TaskCanceledException>(() => observed.GetAsync("https://synthetic.invalid/secret", stop.Token));
            events.Should().Contain("IPv4.HttpCanceled");
            string.Join(",", events).Should().NotContain("secret");
        }

        [Test]
        public void should_dispose_owned_native_http_client_and_handler()
        {
            var handler = new RecordingHandler();
            var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(handler), _ => { }, AddressFamily.InterNetwork);
            observed.Dispose();
            handler.WasDisposed.Should().BeTrue();
        }

        [Test]
        public async Task should_preserve_redirect_response_without_following_it_in_observer()
        {
            var handler = new RecordingHandler { Status = HttpStatusCode.Redirect };
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(handler), _ => { }, AddressFamily.InterNetwork);
            using var response = await observed.GetAsync("https://synthetic.invalid/announce");
            response.StatusCode.Should().Be(HttpStatusCode.Redirect);
            handler.Calls.Should().Be(1);
        }

        [Test]
        public async Task should_preserve_native_final_redirect_request()
        {
            var handler = new RecordingHandler { FinalRedirect = true };
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(new HttpClient(handler), _ => { }, AddressFamily.InterNetwork);
            using var response = await observed.GetAsync("https://synthetic.invalid/announce");
            response.RequestMessage.RequestUri.AbsolutePath.Should().Be("/final");
        }

        [Test]
        public void unknown_library_should_not_enable_private_manager_bridge()
        {
            MagnetMetadataDiscoveryObserver.SupportsManagerBridge(Guid.Empty).Should().BeFalse();
            MagnetMetadataDiscoveryObserver.SupportsManagerBridge(MagnetMetadataDiscoveryObserver.SupportedClientModule).Should().BeTrue();
        }

        [Test]
        public async Task native_redirect_handler_should_still_strip_authorization_on_real_redirect()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var headers = new List<string>();
            var server = Task.Run(async () =>
            {
                for (var i = 0; i < 2; i++)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    string line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(stop.Token)))
                    {
                        if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                        {
                            headers.Add(i + ":" + line);
                        }
                    }

                    var response = i == 0
                        ? $"HTTP/1.1 302 Found\r\nLocation: http://localhost:{port}/final\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                        : "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), stop.Token);
                }
            });
            var original = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 1, UseProxy = false });
            original.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "synthetic-private-token");
            using var observed = MagnetMetadataDiscoveryObserver.CreateObservedHttpClient(original, _ => { }, AddressFamily.InterNetwork);
            using var result = await observed.GetAsync($"http://127.0.0.1:{port}/announce", stop.Token);
            await server;
            result.StatusCode.Should().Be(HttpStatusCode.OK);
            result.RequestMessage.RequestUri.AbsolutePath.Should().Be("/final");
            headers.Should().ContainSingle().Which.Should().StartWith("0:");
        }

        private sealed class DnsFailureHandler : HttpMessageHandler
        {
            private readonly SocketError _error;

            public DnsFailureHandler(SocketError error)
            {
                _error = error;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                return Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.NameResolutionError, "private-test-marker", new SocketException((int)_error)));
            }
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            public string Authorization { get; private set; }
            public string DefaultHeader { get; private set; }
            public int Option { get; private set; }
            public Version Version { get; private set; }
            public HttpVersionPolicy VersionPolicy { get; private set; }
            public bool WasDisposed { get; private set; }
            public bool WaitForCancellation { get; set; }
            public bool FinalRedirect { get; set; }
            public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
            public int Calls { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Calls++;
                Authorization = request.Headers.Authorization?.ToString();
                DefaultHeader = request.Headers.TryGetValues("X-Default", out var values) ? string.Join(",", values) : null;
                request.Options.TryGetValue(new HttpRequestOptionsKey<int>("test-option"), out var option);
                Option = option;
                Version = request.Version;
                VersionPolicy = request.VersionPolicy;
                if (WaitForCancellation)
                {
                    await Task.Delay(Timeout.Infinite, token);
                }

                return new HttpResponseMessage(Status)
                {
                    RequestMessage = FinalRedirect ? new HttpRequestMessage(HttpMethod.Get, "https://synthetic.invalid/final") : request,
                    Content = new StringContent("safe synthetic response")
                };
            }

            protected override void Dispose(bool disposing)
            {
                WasDisposed = true;
                base.Dispose(disposing);
            }
        }
    }
}
