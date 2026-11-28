using System;
using System.Globalization;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Download
{
    internal enum TorrentGrabRoute
    {
        Unknown,
        TorrentResponse,
        DirectMagnet,
        HttpRedirectToMagnet,
        HttpFallbackMagnet
    }

    internal enum TorrentGrabInspection
    {
        NotStarted,
        InProgress,
        Failed,
        Cancelled,
        ProtectionDisabled,
        VerifiedClean,
        Rejected,
        UninspectableRejected,
        UninspectableSubmitted,
        FailedOpenContents,
        DelegatedToDownloadClient
    }

    internal enum TorrentGrabSubmission
    {
        NotAttempted,
        Started,
        Succeeded,
        Failed
    }

    // One explicit context per Download call; no static/ambient or client-instance state.
    // The diagnostic surface contains only generated IDs, numbers and closed categories.
    internal sealed class TorrentGrabDiagnostics
    {
        private readonly string _id = Guid.NewGuid().ToString("N");
        private readonly string _origin;
        private readonly int _indexerId;
        private string _resolutionId = "None";

        internal TorrentGrabRoute Route { get; set; }
        internal TorrentGrabInspection Inspection { get; set; }
        internal TorrentGrabSubmission Submission { get; set; }
        internal bool Completed { get; set; }

        internal TorrentGrabDiagnostics(RemoteEpisode remote)
        {
            _indexerId = remote?.Release?.IndexerId ?? 0;
            _origin = remote?.ReleaseSource switch
            {
                ReleaseSourceType.Rss => "Rss",
                ReleaseSourceType.Search => "AutomaticSearch",
                ReleaseSourceType.UserInvokedSearch => "UserInvokedSearch",
                ReleaseSourceType.InteractiveSearch => "InteractiveSearch",
                ReleaseSourceType.ReleasePush => "ReleasePush",
                _ => "Unknown"
            };
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "TorrentGrab; GrabAttemptId={0}; Origin={1}; IndexerId={2}; Route={3}; Inspection={4}; Submission={5}; Result={6}; ResolutionId={7}",
                _id,
                _origin,
                _indexerId,
                Route,
                Inspection == TorrentGrabInspection.InProgress ? TorrentGrabInspection.Failed : Inspection,
                Submission == TorrentGrabSubmission.Started ? TorrentGrabSubmission.Failed : Submission,
                Completed ? "Completed" : "Failed",
                _resolutionId);
        }

        internal void SetResolutionId(string id)
        {
            // Accept only a generated correlation ID, never a request-derived identifier.
            _resolutionId = Guid.TryParseExact(id, "N", out var value) ? value.ToString("N") : "None";
        }
    }
}
