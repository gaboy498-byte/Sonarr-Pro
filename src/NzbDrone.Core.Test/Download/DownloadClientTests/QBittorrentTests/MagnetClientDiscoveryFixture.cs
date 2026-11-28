using System;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.QBittorrentTests
{
    public partial class QBittorrentFixture
    {
        private void GivenTransportResponse(HttpStatusCode status, string location = null, byte[] body = null, string contentType = null, string disposition = null)
        {
            var header = new HttpHeader();
            if (location != null)
            {
                header["Location"] = location;
            }

            if (contentType != null)
            {
                header["Content-Type"] = contentType;
            }

            if (disposition != null)
            {
                header["Content-Disposition"] = disposition;
            }

            Mocker.GetMock<IHttpClient>().Setup(s => s.GetAsync(It.IsAny<HttpRequest>()))
                .ReturnsAsync((HttpRequest request, System.Threading.CancellationToken _) => new HttpResponse(request, header, body ?? Array.Empty<byte>(), status));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Download_should_delegate_magnet_metadata_and_preserve_category_and_hash(bool redirect)
        {
            GivenFakeReleaseProtection(true);
            var settings = (QBittorrentSettings)Subject.Definition.Settings;
            settings.TvCategory = "tv-sonarr";
            var remote = CreateTorrentRemoteEpisode(includeTorrentUrl: redirect, includeHttpTracker: true);
            var magnet = ((TorrentInfo)remote.Release).MagnetUrl;
            if (redirect)
            {
                GivenTransportResponse(HttpStatusCode.Found, magnet);
            }

            var events = await CaptureGrabEvents(async () => (await Subject.Download(remote, CreateIndexer())).Should().NotBeNullOrWhiteSpace());
            events.Should().ContainSingle();
            events[0].Should().Contain("Inspection=DelegatedToDownloadClient").And.Contain("Submission=Succeeded").And.Contain("ResolutionId=None");
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromUrl(magnet, It.IsAny<TorrentSeedConfiguration>(), It.Is<QBittorrentSettings>(v => v.TvCategory == "tv-sonarr")), Times.Once());
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromFile(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Never());
            if (!redirect)
            {
                ExceptionVerification.ExpectedWarns(1);
            }
        }

        [TestCase("magnet:?xt=invalid")]
        [TestCase("magnet:")]
        public void Download_should_reject_invalid_magnets_without_submission(string magnet)
        {
            var remote = CreateTorrentRemoteEpisode(includeTorrentUrl: false, includeMagnetUrl: false);
            remote.Release.DownloadUrl = magnet;
            Assert.CatchAsync<ReleaseDownloadException>(() => Subject.Download(remote, CreateIndexer()));
            VerifyNoClientSubmission();
        }

        [TestCase("https://fixture.invalid/episode.mkv.exe")]
        [TestCase("https://fixture.invalid/episode%2Eexe")]
        [TestCase("file:///tmp/episode.torrent")]
        [TestCase("javascript:alert(1)")]
        public void Download_should_reject_unsafe_redirect_without_falling_back(string location)
        {
            GivenFakeReleaseProtection(true);
            GivenTransportResponse(HttpStatusCode.Found, location);
            Assert.CatchAsync<ReleaseDownloadException>(() => Subject.Download(CreateTorrentRemoteEpisode(), CreateIndexer()));
            VerifyNoClientSubmission();
            Mocker.GetMock<IHttpClient>().Verify(s => s.GetAsync(It.IsAny<HttpRequest>()), Times.Once());
        }

        [TestCase("mz")]
        [TestCase("elf")]
        [TestCase("script")]
        [TestCase("mime")]
        [TestCase("filename")]
        public void Download_should_reject_executable_transport_even_with_a_fallback_magnet(string kind)
        {
            GivenFakeReleaseProtection(true);
            var body = kind switch
            {
                "mz" => new byte[] { 0x4d, 0x5a, 0x90, 0 },
                "elf" => new byte[] { 0x7f, 0x45, 0x4c, 0x46 },
                "script" => new byte[] { 0x23, 0x21, 0x2f, 0x62 },
                _ => new byte[] { 1 }
            };
            GivenTransportResponse(
                HttpStatusCode.OK,
                body: body,
                contentType: kind == "mime" ? "application/x-msdownload" : "application/x-bittorrent",
                disposition: kind == "filename" ? "attachment; filename=episode.mkv.exe" : null);
            Assert.CatchAsync<ReleaseDownloadException>(() => Subject.Download(CreateTorrentRemoteEpisode(), CreateIndexer()));
            VerifyNoClientSubmission();
        }

        [Test]
        public void Download_should_bound_manual_redirects_and_never_enable_automatic_redirects()
        {
            GivenFakeReleaseProtection(true);
            GivenTransportResponse(HttpStatusCode.Found, "https://fixture.invalid/loop.torrent");
            Assert.CatchAsync<ReleaseDownloadException>(() => Subject.Download(CreateTorrentRemoteEpisode(), CreateIndexer()));
            VerifyNoClientSubmission();
            Mocker.GetMock<IHttpClient>().Verify(s => s.GetAsync(It.Is<HttpRequest>(r => r.AllowAutoRedirect)), Times.Never());
            Mocker.GetMock<IHttpClient>().Verify(s => s.GetAsync(It.IsAny<HttpRequest>()), Times.AtMost(6));
        }

        [Test]
        public async Task Download_should_not_retry_or_fallback_after_ambiguous_magnet_submission_failure()
        {
            GivenTransportResponse(HttpStatusCode.Found, ((TorrentInfo)CreateTorrentRemoteEpisode().Release).MagnetUrl);
            Mocker.GetMock<IQBittorrentProxy>().Setup(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()))
                .Throws(new DownloadClientException("synthetic add failed"));
            var events = await CaptureGrabEvents(() =>
            {
                Assert.ThrowsAsync<MagnetSubmissionUncertainException>(() => Subject.Download(CreateTorrentRemoteEpisode(), CreateIndexer()));
                return Task.CompletedTask;
            });
            events.Should().ContainSingle();
            events[0].Should().Contain("Submission=Failed").And.Contain("Result=Failed").And.NotContain("synthetic");
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Once());
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromFile(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Never());
        }

        [Test]
        public void Download_should_stop_cross_client_fallback_after_ambiguous_magnet_add()
        {
            GivenFakeReleaseProtection(true);
            var remote = CreateTorrentRemoteEpisode(includeTorrentUrl: false, includeHttpTracker: true);
            remote.Episodes.Add(new Episode { Id = 1 });
            Subject.Definition.Id = 101;
            var second = new Mock<IDownloadClient>();
            second.SetupGet(s => s.Definition).Returns(new DownloadClientDefinition { Id = 102 });
            second.Setup(s => s.Download(It.IsAny<RemoteEpisode>(), It.IsAny<IIndexer>())).ReturnsAsync("synthetic-other-client-id");
            Mocker.GetMock<IProvideDownloadClient>()
                .Setup(s => s.GetDownloadClients(It.IsAny<DownloadProtocol>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<System.Collections.Generic.HashSet<int>>()))
                .Returns(new[] { Subject, second.Object });
            Mocker.GetMock<IQBittorrentProxy>().Setup(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()))
                .Throws(new WebException("synthetic lost acknowledgement"));

            var error = Assert.ThrowsAsync<MagnetSubmissionUncertainException>(() => Mocker.Resolve<DownloadService>().DownloadReport(remote, null));

            error.Message.Should().Contain("acceptance is unknown");
            second.Verify(s => s.Download(It.IsAny<RemoteEpisode>(), It.IsAny<IIndexer>()), Times.Never());
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Once());
            Mocker.GetMock<IEventAggregator>().Verify(s => s.PublishEvent(It.IsAny<EpisodeGrabbedEvent>()), Times.Never());
            Mocker.GetMock<IIndexerStatusService>().Verify(s => s.RecordFailure(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Never());
            ExceptionVerification.ExpectedWarns(1);
        }

        [TestCase(302)]
        [TestCase(307)]
        [TestCase(308)]
        public async Task Download_should_validate_relative_redirects_before_delegating(int redirectStatus)
        {
            GivenFakeReleaseProtection(true);
            var remote = CreateTorrentRemoteEpisode();
            var count = 0;
            Mocker.GetMock<IHttpClient>().Setup(s => s.GetAsync(It.IsAny<HttpRequest>()))
                .ReturnsAsync((HttpRequest request, System.Threading.CancellationToken _) =>
                {
                    request.AllowAutoRedirect.Should().BeFalse();
                    var header = new HttpHeader();
                    header["Location"] = count++ == 0 ? "/second.torrent" : ((TorrentInfo)remote.Release).MagnetUrl;
                    return new HttpResponse(request, header, Array.Empty<byte>(), (HttpStatusCode)redirectStatus);
                });

            await Subject.Download(remote, CreateIndexer());

            Mocker.GetMock<IHttpClient>().Verify(s => s.GetAsync(It.IsAny<HttpRequest>()), Times.Exactly(2));
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Once());
        }

        [Test]
        public void Download_should_reject_executable_http_error_without_fallback()
        {
            GivenFakeReleaseProtection(true);
            var request = new HttpRequest("https://fixture.invalid/episode.torrent");
            var response = new HttpResponse(request, new HttpHeader(), new byte[] { 0x4d, 0x5a }, HttpStatusCode.NotFound);
            Mocker.GetMock<IHttpClient>().Setup(s => s.GetAsync(It.IsAny<HttpRequest>())).ThrowsAsync(new HttpException(request, response));

            Assert.CatchAsync<ReleaseDownloadException>(() => Subject.Download(CreateTorrentRemoteEpisode(), CreateIndexer()));

            VerifyNoClientSubmission();
        }

        [Test]
        public void Download_should_reject_extended_executable_filename()
        {
            GivenFakeReleaseProtection(true);
            GivenTransportResponse(HttpStatusCode.OK, disposition: "attachment; filename*=UTF-8''episode%2Eexe");
            Assert.CatchAsync<ReleaseDownloadException>(() => Subject.Download(CreateTorrentRemoteEpisode(), CreateIndexer()));
            VerifyNoClientSubmission();
        }

        private void VerifyNoClientSubmission()
        {
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromUrl(It.IsAny<string>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Never());
            Mocker.GetMock<IQBittorrentProxy>().Verify(s => s.AddTorrentFromFile(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<TorrentSeedConfiguration>(), It.IsAny<QBittorrentSettings>()), Times.Never());
        }
    }
}
