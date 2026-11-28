using System;
using System.Diagnostics;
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
    public class MagnetMetadataTrackerFailoverFixture
    {
        private static ITracker OverflowTracker(MagnetMetadataDiscoveryObserver observer, ITracker native)
        {
            for (var i = 0; i < 16; i++)
            {
                observer.CreateTracker(new Uri("http://synthetic.invalid/" + i), Factories.Default);
            }

            return observer.CreateTracker(new Uri("http://synthetic.invalid/overflow"), Factories.Default.WithTrackerCreator("http", _ => native));
        }

        [Test]
        public void failed_discovery_response_should_advance_native_tier_even_beyond_telemetry_limit()
        {
            var native = new Mock<ITracker>();
            async ReusableTask<AnnounceResponse> Offline()
            {
                await Task.Yield();
                return new AnnounceResponse(TrackerState.Offline);
            }

            native.Setup(t => t.AnnounceAsync(It.IsAny<AnnounceRequest>(), It.IsAny<CancellationToken>())).Returns(() => Offline());
            using var observer = new MagnetMetadataDiscoveryObserver(MagnetMetadataResolver.CreateEngineSettings(System.IO.Path.GetTempPath()), new MagnetMetadataDiagnostics());
            var tracker = OverflowTracker(observer, native.Object);
            var request = new AnnounceRequest(InfoHashes.FromV1(new InfoHash(new byte[20])));
            Assert.ThrowsAsync<InvalidOperationException>(async () => await tracker.AnnounceAsync(request, CancellationToken.None));
        }

        [Test]
        public void stalled_discovery_should_yield_before_parent_budget_without_abandoning_native_work()
        {
            var native = new Mock<ITracker>();
            var finished = false;
            async ReusableTask<AnnounceResponse> Slow(CancellationToken token)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(8), token);
                    return new AnnounceResponse(TrackerState.Ok);
                }
                catch (OperationCanceledException)
                {
                    return new AnnounceResponse(TrackerState.Offline);
                }
                finally
                {
                    finished = true;
                }
            }

            native.Setup(t => t.AnnounceAsync(It.IsAny<AnnounceRequest>(), It.IsAny<CancellationToken>()))
                .Returns((AnnounceRequest _, CancellationToken token) => Slow(token));
            using var observer = new MagnetMetadataDiscoveryObserver(MagnetMetadataResolver.CreateEngineSettings(System.IO.Path.GetTempPath()), new MagnetMetadataDiagnostics());
            var tracker = OverflowTracker(observer, native.Object);
            var request = new AnnounceRequest(InfoHashes.FromV1(new InfoHash(new byte[20])));
            var clock = Stopwatch.StartNew();
            Assert.ThrowsAsync<InvalidOperationException>(async () => await tracker.AnnounceAsync(request, CancellationToken.None));
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(7));
            finished.Should().BeTrue();
        }

        [TestCase(false, TrackerState.Ok)]
        [TestCase(true, TrackerState.Offline)]
        public async Task should_preserve_successful_zero_peer_and_stopped_responses(bool stopped, TrackerState state)
        {
            var native = new Mock<ITracker>();
            var response = new AnnounceResponse(state);
            async ReusableTask<AnnounceResponse> Respond()
            {
                await Task.Yield();
                return response;
            }

            native.Setup(t => t.AnnounceAsync(It.IsAny<AnnounceRequest>(), It.IsAny<CancellationToken>())).Returns(() => Respond());
            var tracker = new MagnetMetadataTrackerFailover(native.Object, _ => { });
            var request = new AnnounceRequest(InfoHashes.FromV1(new InfoHash(new byte[20])));
            if (stopped)
            {
                request = request.WithClientEvent(TorrentEvent.Stopped);
            }

            (await tracker.AnnounceAsync(request, CancellationToken.None)).Should().BeSameAs(response);
        }

        [Test]
        public void parent_cancellation_should_not_be_converted_to_retryable_failure()
        {
            using var parent = new CancellationTokenSource();
            parent.Cancel();
            var native = new Mock<ITracker>(MockBehavior.Strict);
            var tracker = new MagnetMetadataTrackerFailover(native.Object, _ => { });
            var request = new AnnounceRequest(InfoHashes.FromV1(new InfoHash(new byte[20])));
            Assert.ThrowsAsync<OperationCanceledException>(async () => await tracker.AnnounceAsync(request, parent.Token));
            native.VerifyNoOtherCalls();
        }
    }
}
