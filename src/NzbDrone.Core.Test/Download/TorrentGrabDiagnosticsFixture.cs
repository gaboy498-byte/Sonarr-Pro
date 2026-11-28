using System;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Test.Download
{
    [TestFixture]
    public class TorrentGrabDiagnosticsFixture
    {
        [Test]
        public void should_only_emit_closed_categories_numeric_indexer_and_generated_identifiers()
        {
            var remote = new RemoteEpisode
            {
                ReleaseSource = ReleaseSourceType.Rss,
                Release = new TorrentInfo
                {
                    Title = "private-title-marker",
                    Indexer = "private-host-marker",
                    IndexerId = 11,
                    DownloadUrl = "https://secret-marker.invalid/private?token=secret-marker",
                    MagnetUrl = "magnet:?secret-marker"
                }
            };
            var diagnostics = new TorrentGrabDiagnostics(remote);
            diagnostics.SetResolutionId("https://secret-marker.invalid");
            var text = diagnostics.ToString();
            text.Should().Contain("Origin=Rss").And.Contain("IndexerId=11").And.Contain("ResolutionId=None")
                .And.NotContain("marker").And.NotContain("magnet:").And.NotContain("https:");
            var id = Guid.NewGuid().ToString("N");
            diagnostics.SetResolutionId(id);
            diagnostics.ToString().Should().Contain("ResolutionId=" + id);
        }

        [Test]
        public void incomplete_inspection_and_submission_should_not_be_reported_as_success()
        {
            var diagnostics = new TorrentGrabDiagnostics(new RemoteEpisode())
            {
                Inspection = TorrentGrabInspection.InProgress,
                Submission = TorrentGrabSubmission.Started
            };
            diagnostics.ToString().Should().Contain("Inspection=Failed").And.Contain("Submission=Failed").And.Contain("Result=Failed");
        }
    }
}
