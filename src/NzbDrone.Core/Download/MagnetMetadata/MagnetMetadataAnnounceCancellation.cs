using System;
using System.Threading;

namespace NzbDrone.Core.Download.MagnetMetadata
{
    // Lifetime is one engine/resolution. All stopped announces share a single deadline.
    internal sealed class MagnetMetadataAnnounceCancellation : IDisposable
    {
        private readonly object _gate = new object();
        private readonly TimeSpan _shutdownTimeout;
        private CancellationToken _discoveryToken;
        private CancellationTokenSource _shutdown;

        internal MagnetMetadataAnnounceCancellation(TimeSpan? shutdownTimeout = null)
        {
            _shutdownTimeout = shutdownTimeout ?? TimeSpan.FromSeconds(5);
        }

        internal bool ShutdownDeadlineExpired
        {
            get
            {
                lock (_gate)
                {
                    return _shutdown?.IsCancellationRequested == true;
                }
            }
        }

        internal void SetDiscoveryToken(CancellationToken token)
        {
            lock (_gate)
            {
                _discoveryToken = token;
            }
        }

        internal CancellationTokenSource Link(bool stopped, CancellationToken nativeToken)
        {
            lock (_gate)
            {
                if (stopped)
                {
                    _shutdown ??= new CancellationTokenSource(_shutdownTimeout);
                    return CancellationTokenSource.CreateLinkedTokenSource(nativeToken, _shutdown.Token);
                }

                return CancellationTokenSource.CreateLinkedTokenSource(nativeToken, _discoveryToken);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _shutdown?.Dispose();
            }
        }
    }
}
