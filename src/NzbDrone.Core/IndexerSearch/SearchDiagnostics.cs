using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.Indexers.Exceptions;

namespace NzbDrone.Core.IndexerSearch
{
    public enum SearchPhase
    {
        Search,
        Aggregation,
        Eligibility,
        Prioritization,
        ResponsePreparation,
        ResponseWrite
    }

    public static class SearchDiagnostics
    {
        private static readonly AsyncLocal<Frame> Ambient = new AsyncLocal<Frame>();
        private static readonly Regex SafeName = new Regex(@"\A[A-Za-z0-9 _().-]{1,64}\z", RegexOptions.Compiled);
        private static readonly Regex UnsafeName = new Regex(@"key|token|secret|pass|magnet|http|www|[a-f0-9]{12}|[a-z0-9]{20}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsActive => Ambient.Value != null;

        public static Operation Start(Logger logger, bool? enabled = null, bool? traceRequests = null)
        {
            if (!(enabled ?? logger.IsDebugEnabled) || !logger.IsDebugEnabled)
            {
                return null;
            }

            return new Operation(logger, traceRequests ?? logger.IsTraceEnabled);
        }

        public static IDisposable Measure(SearchPhase phase)
        {
            var operation = Ambient.Value?.Operation;
            return operation == null ? null : new PhaseMeasurement(operation, phase);
        }

        public static MappingScope BeginMapping(string mode, int titleCount)
        {
            return Ambient.Value == null ? null : new MappingScope(mode, titleCount);
        }

        public static IndexerScope BeginIndexer(int id, string name)
        {
            return Ambient.Value == null ? null : new IndexerScope(id, name);
        }

        public static IDisposable BeginQuery(bool? isTitle, bool? isAlternate)
        {
            var frame = Ambient.Value;
            if (frame?.Indexer == null)
            {
                return null;
            }

            Ambient.Value = new Frame(frame) { Query = new Query { IsTitle = isTitle, IsAlternate = isAlternate } };
            return new Restore(frame);
        }

        public static void RecordQueryPlan(bool? isTitle, bool? isAlternate)
        {
            var counts = Ambient.Value?.Indexer?.Counts;
            if (counts == null)
            {
                return;
            }

            counts.Add(Metric.GeneratedQueries);
            counts.Add(isTitle == true ? Metric.GeneratedTitleQueries : isTitle == null ? Metric.GeneratedUnknownQueries : Metric.GeneratedIdQueries);
            if (isAlternate == true)
            {
                counts.Add(Metric.GeneratedAlternateTitleQueries);
            }
            else if (isTitle == true && isAlternate == null)
            {
                counts.Add(Metric.GeneratedUnclassifiedTitleQueries);
            }
        }

        public static RequestScope BeginRequest(HttpRequest request)
        {
            return Ambient.Value?.Indexer == null ? null : new RequestScope(request);
        }

        public static void Failure(Exception exception) => Ambient.Value?.Indexer?.Fail(exception);

        private static string Classify(Exception exception)
        {
            return exception switch
            {
                WebException { Status: WebExceptionStatus.Timeout } => "Timeout",
                OperationCanceledException => "CanceledOrTimedOut",
                TooManyRequestsException => "RateLimited",
                RequestLimitReachedException => "RateLimited",
                ApiKeyException => "AuthenticationFailure",
                HttpException => "HttpFailure",
                _ => "Failure"
            };
        }

        internal enum Metric
        {
            GeneratedQueries,
            GeneratedTitleQueries,
            GeneratedAlternateTitleQueries,
            GeneratedIdQueries,
            GeneratedUnknownQueries,
            GeneratedUnclassifiedTitleQueries,
            ExecutedQueries,
            ExecutedTitleQueries,
            ExecutedAlternateTitleQueries,
            ExecutedUnknownQueries,
            ExecutedUnclassifiedTitleQueries,
            RequestCount,
            DuplicateRequestCount,
            UntrackedRequestCount,
            HttpAttempts,
            RateLimitTicks,
            HttpTicks,
            Count
        }

        internal sealed class Counts
        {
            private readonly long[] _values = new long[(int)Metric.Count];
            public long Get(Metric metric) => Interlocked.Read(ref _values[(int)metric]);
            public void Add(Metric metric, long value = 1) => Interlocked.Add(ref _values[(int)metric], value);
            public void Merge(Counts counts)
            {
                for (var i = 0; i < (int)Metric.Count; i++)
                {
                    Add((Metric)i, counts.Get((Metric)i));
                }
            }

            public void Write(LogEventInfo log)
            {
                for (var i = 0; i < (int)Metric.RateLimitTicks; i++)
                {
                    log.Properties[((Metric)i).ToString()] = Get((Metric)i);
                }

                log.Properties["RateLimitWaitMs"] = Milliseconds(Get(Metric.RateLimitTicks));
                log.Properties["HttpMs"] = Milliseconds(Get(Metric.HttpTicks));
                log.Properties["HttpTimingObserved"] = Get(Metric.HttpAttempts) > 0;
            }
        }

        internal sealed class Query
        {
            public bool? IsTitle;
            public bool? IsAlternate;
            public int Started;
        }

        internal sealed class Frame
        {
            public Operation Operation;
            public MappingScope Mapping;
            public IndexerScope Indexer;
            public Query Query;
            public RequestScope Request;

            public Frame(Frame parent)
            {
                Operation = parent?.Operation;
                Mapping = parent?.Mapping;
                Indexer = parent?.Indexer;
                Query = parent?.Query;
                Request = parent?.Request;
            }
        }

        public sealed class Operation : IDisposable
        {
            private readonly Frame _parent = Ambient.Value;
            private readonly Logger _logger;
            private readonly bool _traceEnabled;
            private readonly long _started = Stopwatch.GetTimestamp();
            private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
            private readonly Dictionary<string, int> _queries = new Dictionary<string, int>();
            private readonly Dictionary<int, (string Name, double Ms)> _indexers = new Dictionary<int, (string, double)>();
            private readonly object _gate = new object();
            private readonly Counts _counts = new Counts();
            private readonly long[] _phases = new long[Enum.GetValues<SearchPhase>().Length];
            private long _mappings;
            private long _indexerExecutions;
            private long _failedIndexers;
            private long _untrackedIndexers;
            private bool _disposed;
            private string _outcome = "Completed";

            internal Operation(Logger logger, bool traceEnabled)
            {
                _logger = logger;
                _traceEnabled = traceEnabled;
                Id = Guid.NewGuid().ToString("N");
                Ambient.Value = new Frame(null) { Operation = this };
            }

            public string Id { get; }
            internal bool TraceEnabled => _traceEnabled && _logger.IsTraceEnabled;
            public void Fail() => _outcome = "Failure";
            internal void AddPhase(SearchPhase phase, long ticks) => Interlocked.Add(ref _phases[(int)phase], ticks);
            internal long NextMapping() => Interlocked.Increment(ref _mappings);

            internal (int Id, bool Repeated) Identify(int indexerId, HttpRequest request)
            {
                // Only keyed digests survive this call. Never log either the input or digest.
                var identity = Encoding.UTF8.GetBytes(indexerId + "\n" + request.Method + "\n" + request.Url.FullUri + "\n" + Convert.ToBase64String(request.ContentData ?? Array.Empty<byte>()));
                var digest = Convert.ToHexString(HMACSHA256.HashData(_key, identity));
                lock (_gate)
                {
                    if (_queries.TryGetValue(digest, out var existing))
                    {
                        return (existing, true);
                    }

                    if (_queries.Count >= 4096)
                    {
                        return (0, false);
                    }

                    var id = _queries.Count + 1;
                    _queries.Add(digest, id);
                    return (id, false);
                }
            }

            internal void IndexerCompleted(IndexerScope indexer, double elapsed)
            {
                _counts.Merge(indexer.Counts);
                Interlocked.Increment(ref _indexerExecutions);
                if (indexer.Outcome != "Completed")
                {
                    Interlocked.Increment(ref _failedIndexers);
                }

                lock (_gate)
                {
                    if (_indexers.TryGetValue(indexer.Id, out var total))
                    {
                        _indexers[indexer.Id] = (total.Name, total.Ms + elapsed);
                    }
                    else if (_indexers.Count < 256)
                    {
                        _indexers.Add(indexer.Id, (indexer.Name, elapsed));
                    }
                    else
                    {
                        _untrackedIndexers++;
                    }
                }
            }

            internal LogEventInfo Event(string name, long mappingId = 0)
            {
                var log = new LogEventInfo(LogLevel.Debug, _logger.Name, "Search performance: {Event} Operation={SearchOperationId}");
                log.Properties["Event"] = name;
                log.Properties["SearchOperationId"] = Id;
                log.Properties["MappingId"] = mappingId;
                return log;
            }

            internal void Write(LogEventInfo log)
            {
                // Keep properties visible in existing text logs as well as structured targets.
                log.Message = "Search performance " + string.Join(" ", log.Properties.Select(p => p.Key + "=" + Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)));
                try
                {
                    _logger.Log(log);
                }
                catch (Exception)
                {
                    // Logging failure must not replace a search result or its original exception.
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                Ambient.Value = _parent;
                var log = Event("SearchCompleted");
                log.Properties["TotalMs"] = Elapsed(_started);
                log.Properties["Outcome"] = _outcome;
                log.Properties["MappingCount"] = _mappings;
                log.Properties["IndexerExecutions"] = _indexerExecutions;
                log.Properties["FailedIndexerExecutions"] = _failedIndexers;
                log.Properties["UntrackedIndexerExecutions"] = _untrackedIndexers;
                _counts.Write(log);
                for (var i = 0; i < _phases.Length; i++)
                {
                    log.Properties[((SearchPhase)i) + "Ms"] = Milliseconds(Interlocked.Read(ref _phases[i]));
                }

                lock (_gate)
                {
                    var slowest = _indexers.OrderByDescending(i => i.Value.Ms).Take(3).ToList();
                    log.Properties["SlowestIndexerId"] = slowest.FirstOrDefault().Key;
                    log.Properties["SlowestIndexerName"] = slowest.FirstOrDefault().Value.Name ?? "[none]";
                    log.Properties["SlowestIndexerMs"] = slowest.FirstOrDefault().Value.Ms;
                    log.Properties["IndexerWorkMs"] = _indexers.Sum(i => i.Value.Ms);
                    log.Properties["SlowestIndexers"] = string.Join(",", slowest.Select(i => i.Key + ":" + i.Value.Ms.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));
                    _queries.Clear();
                }

                CryptographicOperations.ZeroMemory(_key);
                Write(log);
            }
        }

        public sealed class MappingScope : IDisposable
        {
            private readonly Frame _parent = Ambient.Value;
            private readonly long _started = Stopwatch.GetTimestamp();
            private readonly string _mode;
            private readonly int _titles;
            internal long Id { get; }
            internal Counts Counts { get; } = new Counts();

            internal MappingScope(string mode, int titles)
            {
                Id = _parent.Operation.NextMapping();
                _mode = Enum.TryParse<SearchMode>(mode, out var parsed) ? parsed.ToString() : "Unknown";
                _titles = titles;
                Ambient.Value = new Frame(_parent) { Mapping = this };
            }

            public void Dispose()
            {
                Ambient.Value = _parent;
                var log = _parent.Operation.Event("MappingCompleted", Id);
                log.Properties["MappingMode"] = _mode;
                log.Properties["SceneTitleCount"] = _titles;
                log.Properties["ElapsedMs"] = Elapsed(_started);
                Counts.Write(log);
                _parent.Operation.Write(log);
            }
        }

        public sealed class IndexerScope : IDisposable
        {
            private readonly Frame _parent = Ambient.Value;
            private readonly long _started = Stopwatch.GetTimestamp();
            private readonly IDisposable _http;
            internal int Id { get; }
            internal string Name { get; }
            internal string Outcome { get; private set; } = "Completed";
            internal Counts Counts { get; } = new Counts();

            internal IndexerScope(int id, string name)
            {
                Id = id;
                Name = name != null && SafeName.IsMatch(name) && !UnsafeName.IsMatch(name) ? name : "[redacted]";
                Ambient.Value = new Frame(_parent) { Indexer = this };
                _http = HttpTimingContext.Push((phase, ticks, code) =>
                {
                    Counts.Add(phase == HttpTimingPhase.RateLimit ? Metric.RateLimitTicks : Metric.HttpTicks, ticks);
                    if (phase == HttpTimingPhase.Response)
                    {
                        Counts.Add(Metric.HttpAttempts);
                    }

                    Ambient.Value?.Request?.ObserveHttp(phase, ticks, code);
                });
            }

            public void Fail(Exception exception) => Outcome = Classify(exception);

            public void Dispose()
            {
                _http.Dispose();
                Ambient.Value = _parent;
                var elapsed = Elapsed(_started);
                _parent.Operation.IndexerCompleted(this, elapsed);
                _parent.Mapping?.Counts.Merge(Counts);
                var log = _parent.Operation.Event("IndexerCompleted", _parent.Mapping?.Id ?? 0);
                log.Properties["IndexerId"] = Id;
                log.Properties["IndexerName"] = Name;
                log.Properties["ElapsedMs"] = elapsed;
                log.Properties["Outcome"] = Outcome;
                Counts.Write(log);
                _parent.Operation.Write(log);
            }
        }

        public sealed class RequestScope : IDisposable
        {
            private readonly Frame _parent = Ambient.Value;
            private readonly long _started = Stopwatch.GetTimestamp();
            private readonly int _queryId;
            private readonly bool _repeated;
            private string _outcome = "Completed";
            private int? _responseCode;
            private long _rateTicks;
            private long _httpTicks;
            private long _httpAttempts;

            internal RequestScope(HttpRequest request)
            {
                var indexer = _parent.Indexer;
                indexer.Counts.Add(Metric.RequestCount);
                var query = _parent.Query;
                if (query != null && Interlocked.Exchange(ref query.Started, 1) == 0)
                {
                    indexer.Counts.Add(Metric.ExecutedQueries);
                    if (query.IsTitle == true)
                    {
                        indexer.Counts.Add(Metric.ExecutedTitleQueries);
                    }
                    else if (query.IsTitle == null)
                    {
                        indexer.Counts.Add(Metric.ExecutedUnknownQueries);
                    }

                    if (query.IsAlternate == true)
                    {
                        indexer.Counts.Add(Metric.ExecutedAlternateTitleQueries);
                    }
                    else if (query.IsTitle == true && query.IsAlternate == null)
                    {
                        indexer.Counts.Add(Metric.ExecutedUnclassifiedTitleQueries);
                    }
                }

                (_queryId, _repeated) = _parent.Operation.Identify(indexer.Id, request);
                if (_repeated)
                {
                    indexer.Counts.Add(Metric.DuplicateRequestCount);
                }

                if (_queryId == 0)
                {
                    indexer.Counts.Add(Metric.UntrackedRequestCount);
                }

                Ambient.Value = new Frame(_parent) { Request = this };
            }

            internal void ObserveHttp(HttpTimingPhase phase, long ticks, int? code)
            {
                if (phase == HttpTimingPhase.RateLimit)
                {
                    Interlocked.Add(ref _rateTicks, ticks);
                }
                else
                {
                    Interlocked.Add(ref _httpTicks, ticks);
                    Interlocked.Increment(ref _httpAttempts);
                    _responseCode = code;
                }
            }

            public void Fail(Exception exception)
            {
                _outcome = Classify(exception);
                _parent.Indexer.Fail(exception);
            }

            public void Dispose()
            {
                Ambient.Value = _parent;
                if (!_parent.Operation.TraceEnabled)
                {
                    return;
                }

                var log = _parent.Operation.Event("RequestCompleted", _parent.Mapping?.Id ?? 0);
                log.Level = LogLevel.Trace;
                log.Properties["IndexerId"] = _parent.Indexer.Id;
                log.Properties["QueryId"] = _queryId;
                log.Properties["Repeated"] = _repeated;
                log.Properties["ElapsedMs"] = Elapsed(_started);
                log.Properties["Outcome"] = _outcome;
                log.Properties["ResponseCode"] = _responseCode;
                log.Properties["IsTitleQuery"] = _parent.Query?.IsTitle;
                log.Properties["IsAlternateTitleQuery"] = _parent.Query?.IsAlternate;
                log.Properties["RateLimitWaitMs"] = Milliseconds(_rateTicks);
                log.Properties["HttpMs"] = Milliseconds(_httpTicks);
                log.Properties["HttpAttempts"] = _httpAttempts;
                log.Properties["HttpTimingObserved"] = _httpAttempts > 0;
                _parent.Operation.Write(log);
            }
        }

        private sealed class PhaseMeasurement : IDisposable
        {
            private readonly Operation _operation;
            private readonly SearchPhase _phase;
            private readonly long _started = Stopwatch.GetTimestamp();
            public PhaseMeasurement(Operation operation, SearchPhase phase)
            {
                _operation = operation;
                _phase = phase;
            }

            public void Dispose() => _operation.AddPhase(_phase, Stopwatch.GetTimestamp() - _started);
        }

        private sealed class Restore : IDisposable
        {
            private readonly Frame _parent;
            public Restore(Frame parent) => _parent = parent;
            public void Dispose() => Ambient.Value = _parent;
        }

        private static double Elapsed(long start) => Milliseconds(Stopwatch.GetTimestamp() - start);
        private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
    }
}
