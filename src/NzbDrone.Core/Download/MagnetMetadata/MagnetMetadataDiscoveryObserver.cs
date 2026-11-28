using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Connections.Peer;
using MonoTorrent.Connections.Tracker;
using MonoTorrent.Trackers;
using ReusableTasks;

namespace NzbDrone.Core.Download.MagnetMetadata
{
    // One instance per resolution. Only exact, known-public tracker hostnames are observable.
    // Never log full URLs, arbitrary hosts, peer addresses, headers, messages or protocol contents.
    internal sealed class MagnetMetadataDiscoveryObserver : IMagnetMetadataEngine
    {
        internal static readonly Guid SupportedClientModule = new Guid("6b46f08b-d704-4867-8122-6af5d3af544b");
        private const int MaximumTrackerSlots = 16;
        private const int MaximumCounters = 1024;
        private readonly object _gate = new object();
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>();
        private readonly Dictionary<string, string> _trackerHosts = new Dictionary<string, string>();
        private readonly MagnetMetadataAnnounceCancellation _announceCancellation = new MagnetMetadataAnnounceCancellation();
        private readonly HashSet<TorrentManager> _managers = new HashSet<TorrentManager>();
        private readonly ClientEngine _engine;
        private readonly MagnetMetadataDiagnostics _diagnostics;
        private readonly bool _managerBridgeSupported;
        private bool _managerBridgeFailed;
        private bool _frozen;
        private bool _countersTruncated;
        private int _trackerSlots;
        private long? _firstStopStarted;
        private long? _lastStopEnded;
        private bool _completed;

        internal MagnetMetadataDiscoveryObserver(EngineSettings settings, MagnetMetadataDiagnostics diagnostics)
        {
            _diagnostics = diagnostics;
            var defaults = Factories.Default;
            _managerBridgeSupported = SupportsManagerBridge(typeof(ClientEngine).Module.ModuleVersionId);

            // Unknown binary: leave native factories intact and report unavailable observation.
            // The package is pinned; this guard also protects the reviewed factory composition.
            var factories = _managerBridgeSupported ? defaults
                .WithTrackerCreator("http", uri => CreateTracker(uri, defaults))
                .WithTrackerCreator("https", uri => CreateTracker(uri, defaults))
                .WithPeerConnectionCreator("ipv4", uri => WrapConnection(defaults.CreatePeerConnection(uri)))
                .WithPeerConnectionCreator("ipv6", uri => WrapConnection(defaults.CreatePeerConnection(uri))) : defaults;
            _engine = new ClientEngine(settings, factories);
            _engine.StatsUpdate += ObserveConnections;
            Publish();
        }

        internal static bool SupportsManagerBridge(Guid module) => module == SupportedClientModule;

        internal static string DiagnosticTrackerHost(Uri uri)
        {
            // Diagnostic disclosure list only: this never changes tracker admission or routing.
            // Arbitrary hostnames can themselves contain credentials or private identifiers.
            if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query))
            {
                return "Redacted";
            }

            return uri.IdnHost.ToLowerInvariant() switch
            {
                "tracker.opentrackr.org" => "tracker.opentrackr.org",
                "tracker.openbittorrent.com" => "tracker.openbittorrent.com",
                "tracker.zhuqiy.com" => "tracker.zhuqiy.com",
                _ => "Redacted"
            };
        }

        internal ITracker CreateTracker(Uri uri, Factories defaults)
        {
            var slot = Interlocked.Increment(ref _trackerSlots);
            if (slot > MaximumTrackerSlots)
            {
                Count("TrackerSlotsOmitted");
                return new TrackerObserver(new MagnetMetadataTrackerFailover(defaults.CreateTracker(uri), key => Count(key)), this, null);
            }

            var prefix = "T" + slot.ToString(CultureInfo.InvariantCulture);
            lock (_gate)
            {
                _trackerHosts[prefix] = DiagnosticTrackerHost(uri);
            }

            ITrackerConnection CreateConnection(AddressFamily family)
            {
                TrackerConnectionObserver connection = null;
                HttpClient CreateClient(AddressFamily requestedFamily)
                {
                    var original = defaults.CreateHttpClient(requestedFamily);
                    var phase = connection?.HttpPhase ?? "Unattributed";
                    return CreateObservedHttpClient(original, key => Count(prefix + "." + phase + "." + key), requestedFamily);
                }

                connection = new TrackerConnectionObserver(new HttpTrackerConnection(uri, CreateClient, family), this, prefix, family);
                return connection;
            }

            // These are the exact native components/families in the pinned default factory.
            // Preserve one native tracker (including its state) for every announce event.
            var native = new Tracker(new ITrackerConnection[]
            {
                CreateConnection(AddressFamily.InterNetwork),
                CreateConnection(AddressFamily.InterNetworkV6)
            });
            return new TrackerObserver(new MagnetMetadataTrackerFailover(native, key => Count(prefix + "." + key)), this, prefix);
        }

        private IPeerConnection WrapConnection(IPeerConnection connection)
        {
            return connection == null ? null : new ConnectionObserver(connection, this);
        }

        internal void Count(string key, int amount = 1)
        {
            lock (_gate)
            {
                if (_frozen)
                {
                    return;
                }

                if (_counts.TryGetValue(key, out var previous))
                {
                    _counts[key] = (int)Math.Clamp((long)previous + Math.Max(0, amount), 0, int.MaxValue);
                }
                else if (_counts.Count < MaximumCounters)
                {
                    _counts[key] = Math.Max(0, amount);
                }
                else
                {
                    _countersTruncated = true;
                }
            }
        }

        private void AttachManagers()
        {
            lock (_gate)
            {
                if (_frozen || !_managerBridgeSupported || _managerBridgeFailed)
                {
                    return;
                }

                try
                {
                    // Read-only, MVID-guarded bridge: public Torrents excludes metadata sessions.
                    // Called on the engine path before announce/connect, never from a polling thread.
                    var property = typeof(ConnectionManager).GetProperty("Torrents", BindingFlags.Instance | BindingFlags.NonPublic);
                    if (property?.GetValue(_engine.ConnectionManager) is not IEnumerable managers)
                    {
                        _managerBridgeFailed = true;
                        return;
                    }

                    foreach (TorrentManager manager in managers)
                    {
                        if (!_managers.Add(manager))
                        {
                            continue;
                        }

                        manager.PeerConnected += Connected;
                        manager.ConnectionAttemptFailed += Failed;
                        manager.PeersFound += Found;
                    }
                }
                catch (Exception)
                {
                    // Optional telemetry must not change metadata inspection outcomes.
                    _managerBridgeFailed = true;
                }
            }
        }

        private void Connected(object sender, PeerConnectedEventArgs args) => Count("HandshakesAccepted");

        private void Failed(object sender, ConnectionAttemptFailedEventArgs args) => Count("PeerFailure_" + args.Reason);

        private void Found(object sender, PeersAddedEventArgs args)
        {
            Count("PeersAdded", args.NewPeers);
            Count("ExistingPeerEntries", args.ExistingPeers);
        }

        private void ObserveConnections(object sender, StatsUpdateEventArgs args)
        {
            try
            {
                _diagnostics.ObserveConnections(_engine.ConnectionManager.OpenConnections, _engine.ConnectionManager.HalfOpenConnections);
            }
            catch (Exception)
            {
                _diagnostics.ConnectionObservationFailed();
            }
        }

        private void Publish()
        {
            lock (_gate)
            {
                var counters = string.Join(",", _counts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));
                var availability = _managerBridgeSupported ? "Observed" : "Unavailable_UnsupportedLibrary";
                _diagnostics.TrackerStats = availability + "[CountersTruncated=" + _countersTruncated + "," + counters + "]";
                _diagnostics.TrackerHosts = availability + "[" + string.Join(",", _trackerHosts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) + "]";
                if (_announceCancellation.ShutdownDeadlineExpired)
                {
                    _diagnostics.TrackerStats = _diagnostics.TrackerStats.TrimEnd(']') + ",ShutdownDeadlineExpired=1]";
                }

                _diagnostics.PeerDiscoveryStats = !_managerBridgeSupported ? "Unavailable_UnsupportedLibrary" : _managerBridgeFailed ? "Unavailable_HookFailure" : _managers.Count == 0 ? "Unavailable_NoManagerObserved" : "Observed";
                _diagnostics.MetadataProgress = _completed ? "Completed" : _counts.GetValueOrDefault("HandshakesAccepted") > 0 ? "AwaitingMetadataAfterHandshake" : "NotReachedOrUnobserved";
                _diagnostics.InternalStopWallMs = _firstStopStarted.HasValue && _lastStopEnded.HasValue
                    ? MagnetMetadataDiagnostics.BoundedMilliseconds(Stopwatch.GetElapsedTime(_firstStopStarted.Value, _lastStopEnded.Value)) : null;
            }
        }

        public Task StartAllAsync() => _engine.StartAllAsync();

        public async Task<ReadOnlyMemory<byte>> DownloadMetadataAsync(MagnetLink magnet, TorrentSettings settings, CancellationToken token)
        {
            _announceCancellation.SetDiscoveryToken(token);
            try
            {
                var metadata = await _engine.DownloadMetadataAsync(magnet, settings, token).ConfigureAwait(false);
                _completed = !metadata.IsEmpty;
                return metadata;
            }
            finally
            {
                Publish();
            }
        }

        public async Task StopAllAsync(TimeSpan timeout)
        {
            try
            {
                await _engine.StopAllAsync(timeout).ConfigureAwait(false);
            }
            finally
            {
                Publish();
            }
        }

        public void Dispose()
        {
            try
            {
                _engine.StatsUpdate -= ObserveConnections;
                lock (_gate)
                {
                    foreach (var manager in _managers)
                    {
                        manager.PeerConnected -= Connected;
                        manager.ConnectionAttemptFailed -= Failed;
                        manager.PeersFound -= Found;
                    }

                    Publish();
                    _frozen = true;
                    _managers.Clear();
                }
            }
            finally
            {
                try
                {
                    _engine.Dispose();
                }
                finally
                {
                    _announceCancellation.Dispose();
                }
            }
        }

        // Keep native HTTP timeout, response buffering, request-version defaults, headers,
        // cookies, credentials, proxy, redirect and certificate policy in the original client.
        internal static HttpClient CreateObservedHttpClient(HttpClient original, Action<string> observe, AddressFamily family)
        {
            var client = new HttpClient(new HttpForwarder(original, observe, family))
            {
                Timeout = original.Timeout,
                BaseAddress = original.BaseAddress,
                MaxResponseContentBufferSize = original.MaxResponseContentBufferSize,
                DefaultRequestVersion = original.DefaultRequestVersion,
                DefaultVersionPolicy = original.DefaultVersionPolicy
            };
            foreach (var header in original.DefaultRequestHeaders)
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
            }

            return client;
        }

        private sealed class HttpForwarder : HttpMessageHandler
        {
            private readonly HttpClient _original;
            private readonly Action<string> _observe;
            private readonly string _family;

            public HttpForwarder(HttpClient original, Action<string> observe, AddressFamily family)
            {
                _original = original;
                _observe = observe;
                _family = family == AddressFamily.InterNetworkV6 ? "IPv6." : "IPv4.";
            }

            private void Observe(string category)
            {
                try
                {
                    _observe(_family + category);
                }
                catch (Exception)
                {
                    // Never surface observer exceptions or their possibly sensitive text.
                }
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Observe("HttpSendStarted");

                // MonoTorrent uses GET without content. Transfer content ownership only for an
                // unexpected future request, then detach before disposing the forwarded message.
                using var forwarded = new HttpRequestMessage(request.Method, request.RequestUri)
                {
                    Version = request.Version,
                    VersionPolicy = request.VersionPolicy,
                    Content = request.Content
                };
                foreach (var header in request.Headers)
                {
                    forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                foreach (var option in request.Options)
                {
                    forwarded.Options.Set(new HttpRequestOptionsKey<object>(option.Key), option.Value);
                }

                try
                {
                    var response = await _original.SendAsync(forwarded, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

                    // Preserve the caller-visible request lifetime; the native client owns TLS,
                    // redirects and credentials. Observe only the final exposed response status.
                    if (ReferenceEquals(response.RequestMessage, forwarded))
                    {
                        // SocketsHttpHandler may mutate this same message when following its
                        // existing redirect policy. Preserve its final URI/header state too.
                        request.RequestUri = forwarded.RequestUri;
                        request.Headers.Clear();
                        foreach (var header in forwarded.Headers)
                        {
                            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        }

                        response.RequestMessage = request;
                    }

                    Observe("HttpStatus_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
                    return response;
                }
                catch (HttpRequestException ex)
                {
                    Observe("HttpFailure_" + ex.HttpRequestError);
                    if (ex.InnerException is SocketException socket)
                    {
                        Observe("Socket_" + socket.SocketErrorCode);
                    }

                    throw;
                }
                catch (OperationCanceledException)
                {
                    Observe("HttpCanceled");
                    throw;
                }
                catch (Exception)
                {
                    Observe("HttpFailure_Other");
                    throw;
                }
                finally
                {
                    forwarded.Content = null;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _original.Dispose();
                }

                base.Dispose(disposing);
            }
        }

        private sealed class TrackerObserver : ITracker
        {
            private readonly ITracker _original;
            private readonly MagnetMetadataDiscoveryObserver _owner;
            private readonly string _prefix;

            public TrackerObserver(ITracker original, MagnetMetadataDiscoveryObserver owner, string prefix)
            {
                _original = original;
                _owner = owner;
                _prefix = prefix;
            }

            public bool CanScrape => _original.CanScrape;
            public TimeSpan MinUpdateInterval => _original.MinUpdateInterval;
            public TimeSpan UpdateInterval => _original.UpdateInterval;
            public TimeSpan TimeSinceLastAnnounce => _original.TimeSinceLastAnnounce;
            public TrackerState Status => _original.Status;
            public Uri Uri => _original.Uri;
            public string WarningMessage => _original.WarningMessage;
            public string FailureMessage => _original.FailureMessage;
            public ReusableTask<ScrapeResponse> ScrapeAsync(ScrapeRequest request, CancellationToken token) => _original.ScrapeAsync(request, token);

            public async ReusableTask<AnnounceResponse> AnnounceAsync(AnnounceRequest request, CancellationToken token)
            {
                var stopped = request.ClientEvent == TorrentEvent.Stopped;

                // Cancellation applies to every tracker, independently of the telemetry slot cap.
                using var cancellation = _owner._announceCancellation.Link(stopped, token);
                if (_prefix == null)
                {
                    return await _original.AnnounceAsync(request, cancellation.Token);
                }

                var prefix = _prefix + (stopped ? ".Stop." : ".Discovery.");
                var started = Stopwatch.GetTimestamp();
                _owner.AttachManagers();
                _owner.Count(prefix + "AnnounceStarted");
                if (stopped)
                {
                    lock (_owner._gate)
                    {
                        _owner._firstStopStarted ??= started;
                    }
                }

                try
                {
                    // Native DownloadMetadataAsync awaits its own stopped announces before returning.
                    // Bound that network work here; still await native shutdown and removal in full.
                    var response = await _original.AnnounceAsync(request, cancellation.Token);
                    _owner.Count(prefix + "TrackerState_" + response.State);
                    _owner.Count(prefix + "WarningPresent", string.IsNullOrEmpty(response.WarningMessage) ? 0 : 1);
                    _owner.Count(prefix + "RejectionPresent", string.IsNullOrEmpty(response.FailureMessage) ? 0 : 1);
                    _owner.Count(prefix + "PeerEntriesReturned", 0);
                    if (response.Peers != null)
                    {
                        foreach (var peers in response.Peers.Values)
                        {
                            _owner.Count(prefix + "PeerEntriesReturned", peers.Count);
                        }
                    }

                    return response;
                }
                catch (OperationCanceledException)
                {
                    _owner.Count(prefix + "AnnounceCanceled");
                    throw;
                }
                catch (Exception)
                {
                    _owner.Count(prefix + "AnnounceException");
                    throw;
                }
                finally
                {
                    var elapsed = MagnetMetadataDiagnostics.ElapsedMs(started);
                    lock (_owner._gate)
                    {
                        var key = prefix + "AnnounceMaxMs";
                        _owner._counts[key] = Math.Max(_owner._counts.GetValueOrDefault(key), elapsed);
                        if (stopped)
                        {
                            _owner._lastStopEnded = Stopwatch.GetTimestamp();
                        }
                    }
                }
            }
        }

        private sealed class TrackerConnectionObserver : ITrackerConnection
        {
            private readonly ITrackerConnection _original;
            private readonly MagnetMetadataDiscoveryObserver _owner;
            private readonly string _prefix;
            private readonly object _activityGate = new object();
            private int _active;
            private int _stopped;

            public TrackerConnectionObserver(ITrackerConnection original, MagnetMetadataDiscoveryObserver owner, string prefix, AddressFamily family)
            {
                _original = original;
                _owner = owner;
                _prefix = prefix + (family == AddressFamily.InterNetworkV6 ? ".IPv6." : ".IPv4.");
            }

            // Capture phase at native client creation; never attribute overlapping calls by guess.
            public string HttpPhase
            {
                get
                {
                    lock (_activityGate)
                    {
                        return _active != 1 ? "Unattributed" : _stopped > 0 ? "Stop" : "Discovery";
                    }
                }
            }

            public bool CanScrape => _original.CanScrape;
            public Uri Uri => _original.Uri;
            public ReusableTask<ScrapeResponse> ScrapeAsync(ScrapeRequest request, CancellationToken token) => _original.ScrapeAsync(request, token);

            public async ReusableTask<AnnounceResponse> AnnounceAsync(AnnounceRequest request, CancellationToken token)
            {
                var stopped = request.ClientEvent == TorrentEvent.Stopped;
                var prefix = _prefix + (stopped ? "Stop." : "Discovery.");
                lock (_activityGate)
                {
                    _active++;
                    if (stopped)
                    {
                        _stopped++;
                    }
                }

                try
                {
                    var response = await _original.AnnounceAsync(request, token);
                    _owner.Count(prefix + "ParsedState_" + response.State);
                    _owner.Count(prefix + "PeerEntriesReturned", response.Peers?.Values.Sum(peers => peers.Count) ?? 0);
                    return response;
                }
                catch (HttpRequestException ex)
                {
                    _owner.Count(prefix + "ResponseFailure_" + ex.HttpRequestError);
                    throw;
                }
                catch (OperationCanceledException)
                {
                    _owner.Count(prefix + "ResponseCanceled");
                    throw;
                }
                catch (Exception)
                {
                    _owner.Count(prefix + "ResponseFailure_Other");
                    throw;
                }
                finally
                {
                    lock (_activityGate)
                    {
                        if (stopped)
                        {
                            _stopped--;
                        }

                        _active--;
                    }
                }
            }
        }

        private sealed class ConnectionObserver : IPeerConnection
        {
            private readonly IPeerConnection _original;
            private readonly MagnetMetadataDiscoveryObserver _owner;

            public ConnectionObserver(IPeerConnection original, MagnetMetadataDiscoveryObserver owner)
            {
                _original = original;
                _owner = owner;
                owner.AttachManagers();
            }

            public ReadOnlyMemory<byte> AddressBytes => _original.AddressBytes;
            public bool CanReconnect => _original.CanReconnect;
            public bool Disposed => _original.Disposed;
            public IPEndPoint EndPoint => _original.EndPoint;
            public bool IsIncoming => _original.IsIncoming;
            public Uri Uri => _original.Uri;

            public async ReusableTask ConnectAsync()
            {
                _owner.Count("TcpConnectStarted");
                try
                {
                    await _original.ConnectAsync();
                    _owner.Count("TcpConnected");
                }
                catch (SocketException ex)
                {
                    _owner.Count("TcpFailure_" + ex.SocketErrorCode);
                    throw;
                }
                catch (Exception)
                {
                    _owner.Count("TcpFailure_Other");
                    throw;
                }
            }

            public ReusableTask<int> ReceiveAsync(Memory<byte> buffer) => _original.ReceiveAsync(buffer);
            public ReusableTask<int> SendAsync(Memory<byte> buffer) => _original.SendAsync(buffer);
            public void Dispose() => _original.Dispose();
        }
    }
}
