using System;
using System.Threading;
using MonoTorrent.Trackers;
using ReusableTasks;

namespace NzbDrone.Core.Download.MagnetMetadata
{
    // Per-resolution policy, separate from observation. Native tiers retry exceptions,
    // but otherwise treat even an Offline response as a completed announce.
    internal sealed class MagnetMetadataTrackerFailover : ITracker
    {
        internal static readonly TimeSpan DiscoveryAttemptTimeout = TimeSpan.FromSeconds(5);
        private readonly ITracker _native;
        private readonly Action<string> _observe;

        internal MagnetMetadataTrackerFailover(ITracker native, Action<string> observe)
        {
            _native = native;
            _observe = observe;
        }

        public bool CanScrape => _native.CanScrape;
        public TimeSpan MinUpdateInterval => _native.MinUpdateInterval;
        public TimeSpan UpdateInterval => _native.UpdateInterval;
        public TimeSpan TimeSinceLastAnnounce => _native.TimeSinceLastAnnounce;
        public TrackerState Status => _native.Status;
        public Uri Uri => _native.Uri;
        public string WarningMessage => _native.WarningMessage;
        public string FailureMessage => _native.FailureMessage;

        public ReusableTask<ScrapeResponse> ScrapeAsync(ScrapeRequest request, CancellationToken token) => _native.ScrapeAsync(request, token);

        public async ReusableTask<AnnounceResponse> AnnounceAsync(AnnounceRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            // Native shutdown/removal and the outer shared deadline remain authoritative.
            if (request.ClientEvent == MonoTorrent.TorrentEvent.Stopped)
            {
                return await _native.AnnounceAsync(request, token);
            }

            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            attempt.CancelAfter(DiscoveryAttemptTimeout);
            AnnounceResponse response;
            try
            {
                // Await native completion even on cancellation; never abandon network work.
                response = await _native.AnnounceAsync(request, attempt.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && attempt.IsCancellationRequested)
            {
                _observe("Discovery.AttemptDeadlineExpired");
                throw new InvalidOperationException("Tracker discovery attempt deadline expired.");
            }

            token.ThrowIfCancellationRequested();

            // One address family can succeed while the other is cancelled by our deadline.
            // Keep that valid native response; never discard usable IPv4/IPv6 results.
            if (response?.State == TrackerState.Ok)
            {
                return response;
            }

            if (attempt.IsCancellationRequested)
            {
                _observe("Discovery.AttemptDeadlineExpired");
                throw new InvalidOperationException("Tracker discovery attempt deadline expired.");
            }

            _observe("Discovery.FailedResponse");
            throw new InvalidOperationException("Tracker discovery announce failed.");
        }
    }
}
