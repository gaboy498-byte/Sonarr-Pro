using System;
using System.Diagnostics;
using System.Threading;

namespace NzbDrone.Common.Http
{
    public enum HttpTimingPhase
    {
        RateLimit,
        Response
    }

    // Opt-in observations only. No URLs, exception messages or request contents cross this boundary.
    public static class HttpTimingContext
    {
        private static readonly AsyncLocal<Action<HttpTimingPhase, long, int?>> Observer = new AsyncLocal<Action<HttpTimingPhase, long, int?>>();

        public static IDisposable Push(Action<HttpTimingPhase, long, int?> observer)
        {
            var previous = Observer.Value;
            Observer.Value = observer;
            return new Restore(() => Observer.Value = previous);
        }

        public static Measurement Measure(HttpTimingPhase phase)
        {
            var observer = Observer.Value;
            return observer == null ? null : new Measurement(observer, phase);
        }

        public sealed class Measurement : IDisposable
        {
            private readonly Action<HttpTimingPhase, long, int?> _observer;
            private readonly HttpTimingPhase _phase;
            private readonly long _started = Stopwatch.GetTimestamp();
            private int? _responseCode;
            private bool _disposed;

            internal Measurement(Action<HttpTimingPhase, long, int?> observer, HttpTimingPhase phase)
            {
                _observer = observer;
                _phase = phase;
            }

            public void ResponseCode(int code) => _responseCode = code;

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                try
                {
                    _observer(_phase, Stopwatch.GetTimestamp() - _started, _responseCode);
                }
                catch (Exception)
                {
                    // Diagnostic consumers must not interfere with HTTP/application operations.
                }
            }
        }

        private sealed class Restore : IDisposable
        {
            private readonly Action _restore;
            public Restore(Action restore) => _restore = restore;
            public void Dispose() => _restore();
        }
    }
}
