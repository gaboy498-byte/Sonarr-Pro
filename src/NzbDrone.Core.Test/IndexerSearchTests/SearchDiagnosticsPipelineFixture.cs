using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NLog.Config;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Dispatchers;
using NzbDrone.Common.TPL;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.Newznab;
using NzbDrone.Core.Indexers.Torznab;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Localization;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Tv;
using HttpClient = NzbDrone.Common.Http.HttpClient;

namespace NzbDrone.Core.Test.IndexerSearchTests
{
    [TestFixture]
    public class SearchDiagnosticsPipelineFixture
    {
        [TestCase("aliases", 3, 3, 1, 1, 0)]
        [TestCase("id-success", 3, 1, 0, 1, 0)]
        [TestCase("cross-mode", 2, 2, 0, 2, 1)]
        [TestCase("pagination", 1, 2, 0, 1, 0)]
        [TestCase("timeout", 1, 1, 0, 1, 0)]
        [TestCase("slow", 2, 2, 0, 1, 0)]
        [TestCase("guard-fallback", 2, 1, 0, 1, 0)]
        public async Task observes_real_search_pipeline_without_changing_queries_results_or_decisions(string scenario, int planned, int requests, int alternate, int groups, int repeats)
        {
            var target = new CaptureTarget();
            var config = new LoggingConfiguration();
            config.AddRule(LogLevel.Trace, LogLevel.Fatal, target);
            using var logs = new LogFactory { Configuration = config };
            var baseline = await Run(scenario, null);
            var observed = await Run(scenario, logs.GetLogger("SearchPerformance"));
            observed.Urls.Should().Equal(baseline.Urls);
            observed.Decisions.Select(Decision).Should().Equal(baseline.Decisions.Select(Decision));
            observed.DecisionInputs.Should().Equal(baseline.DecisionInputs);
            observed.TimestampWrites.Should().Be(baseline.TimestampWrites);
            var summary = target.Events.Single(e => Equals(e.Properties["Event"], "SearchCompleted"));
            summary.Properties["GeneratedQueries"].Should().Be((long)planned);
            summary.Properties["RequestCount"].Should().Be((long)requests);
            summary.Properties["ExecutedAlternateTitleQueries"].Should().Be((long)alternate);
            summary.Properties["MappingCount"].Should().Be((long)groups);
            summary.Properties["DuplicateRequestCount"].Should().Be((long)repeats);
            summary.Properties["HttpAttempts"].Should().Be((long)requests);
            summary.Properties["HttpTimingObserved"].Should().Be(true);
            if (scenario == "aliases" || scenario == "id-success")
            {
                summary.Properties["GeneratedAlternateTitleQueries"].Should().Be(1L);
            }

            if (scenario == "pagination")
            {
                summary.Properties["ExecutedQueries"].Should().Be(1L);
                observed.Decisions.Should().HaveCount(3);
            }

            if (scenario == "timeout")
            {
                target.Events.Single(e => Equals(e.Properties["Event"], "IndexerCompleted")).Properties["Outcome"].Should().Be("Timeout");
                observed.Decisions.Should().BeEmpty();
            }

            if (scenario == "slow")
            {
                summary.Properties["SlowestIndexerId"].Should().Be(2);
                Convert.ToDouble(summary.Properties["TotalMs"]).Should().BeLessThan(Convert.ToDouble(summary.Properties["IndexerWorkMs"]));
                var indexerEvents = target.Events.Where(e => Equals(e.Properties["Event"], "IndexerCompleted")).OrderBy(e => e.Properties["IndexerId"]).ToList();
                indexerEvents.Should().OnlyContain(e => Equals(e.Properties["HttpAttempts"], 1L));
                Convert.ToDouble(indexerEvents[1].Properties["HttpMs"]).Should().BeGreaterThan(Convert.ToDouble(indexerEvents[0].Properties["HttpMs"]));
                Convert.ToDouble(summary.Properties["HttpMs"]).Should().BeApproximately(indexerEvents.Sum(e => Convert.ToDouble(e.Properties["HttpMs"])), 0.001);
            }

            var text = string.Join("\n", target.Events.Select(e => e.FormattedMessage + string.Join(" ", e.Properties.Values)));
            text.Should().NotContain("synthetic-secret").And.NotContain("indexer.invalid").And.NotContain("download.invalid").And.NotContain("magnet:").And.NotContain("apikey");
            if (scenario == "aliases")
            {
                foreach (var entry in target.Events)
                {
                    await TestContext.Out.WriteLineAsync(entry.FormattedMessage);
                }
            }
        }

        private static string Decision(DownloadDecision decision) => decision.RemoteEpisode.Release.Guid + ":" + decision.Approved + ":" + string.Join(",", decision.Rejections.Select(r => r.Reason + "-" + r.Message));

        private static async Task<RunResult> Run(string scenario, Logger diagnosticLogger)
        {
            var urls = new ConcurrentQueue<string>();
            var decisionInputs = new List<string>();
            var series = new Series { Id = 1, TvdbId = 123, Title = "Synthetic Show", CleanTitle = "syntheticshow", Tags = new HashSet<int>() };
            var episode = new Episode { Id = 1, SeriesId = 1, SeasonNumber = 3, EpisodeNumber = 6 };
            var mappings = new List<SceneMapping>();
            if (scenario == "aliases" || scenario == "id-success")
            {
                mappings.Add(new SceneMapping { SceneOrigin = "tvdb", SearchTerm = "Synthetic Show FR", SearchMode = SearchMode.Default });
            }

            if (scenario == "cross-mode")
            {
                mappings.Add(new SceneMapping { SceneOrigin = "tvdb", SearchTerm = series.Title, SearchMode = SearchMode.Default });
                mappings.Add(new SceneMapping { SceneOrigin = "tvdb", SearchTerm = series.Title, SearchMode = SearchMode.SearchTitle });
            }

            var scene = new Mock<ISceneMappingService>();
            scene.Setup(s => s.FindByTvdbId(123)).Returns(mappings);
            var seriesService = new Mock<ISeriesService>();
            seriesService.Setup(s => s.GetSeries(1)).Returns(series);
            var episodeService = new Mock<IEpisodeService>();
            var decisions = new Mock<IMakeDownloadDecision>();
            decisions.Setup(d => d.GetSearchDecision(It.IsAny<List<ReleaseInfo>>(), It.IsAny<SearchCriteriaBase>())).Returns((List<ReleaseInfo> reports, SearchCriteriaBase criteria) =>
            {
                decisionInputs.Add(string.Join(",", reports.Select(r => r.Guid)));
                return reports.Select(r => new DownloadDecision(new RemoteEpisode { Series = series, Episodes = new List<Episode> { episode }, Release = r }, r.Guid == "r2" ? new[] { new DownloadRejection(DownloadRejectionReason.UnknownSeries, "synthetic rejection") } : Array.Empty<DownloadRejection>())).ToList();
            });
            var indexers = new List<IIndexer>();
            for (var i = 1; i <= (scenario == "slow" ? 2 : 1); i++)
            {
                var id = i;
                var caps = new Mock<INewznabCapabilitiesProvider>();
                caps.Setup(c => c.GetCapabilities(It.IsAny<NewznabSettings>())).Returns(new NewznabCapabilities { SupportedTvSearchParameters = scenario == "aliases" || scenario == "id-success" ? new[] { "q", "tvdbid", "season", "ep" } : new[] { "q", "season", "ep" } });
                var dispatcher = new Mock<IHttpDispatcher>(MockBehavior.Strict);
                dispatcher.Setup(d => d.GetResponseAsync(It.IsAny<HttpRequest>(), It.IsAny<CookieContainer>(), It.IsAny<CancellationToken>())).Returns(async (HttpRequest request, CookieContainer cookies, CancellationToken token) =>
                {
                    urls.Enqueue(request.Url.FullUri);
                    if (scenario == "slow")
                    {
                        await Task.Delay(id == 2 ? 150 : 80, token);
                    }

                    if (scenario == "timeout")
                    {
                        throw new WebException("https://indexer.invalid/synthetic-secret", WebExceptionStatus.Timeout);
                    }

                    return new HttpResponse(request, new HttpHeader(), Array.Empty<byte>(), HttpStatusCode.OK);
                });
                var parser = new Mock<IParseIndexerResponse>();
                parser.Setup(p => p.ParseResponse(It.IsAny<IndexerResponse>())).Returns((IndexerResponse response) =>
                {
                    var url = response.HttpResponse.Request.Url.FullUri;
                    if (scenario == "aliases" && url.Contains("tvdbid="))
                    {
                        return new List<ReleaseInfo>();
                    }

                    var first = scenario == "pagination" && url.Contains("offset=0");
                    return Enumerable.Range(first ? 1 : scenario == "pagination" ? 3 : 1, first ? 2 : 1).Select(n => (ReleaseInfo)new TorrentInfo { Guid = "r" + n, Title = "Synthetic.Show.S03E06.1080p.WEB-DL", DownloadUrl = "https://download.invalid/synthetic-secret" }).ToList();
                });
                var limiter = new Mock<IRateLimitService>();
                var http = new HttpClient(Array.Empty<IHttpRequestInterceptor>(), new CacheManager(), limiter.Object, dispatcher.Object, LogManager.GetLogger("SyntheticHttp"));
                var indexer = new SyntheticIndexer(caps.Object, http, parser.Object, scenario == "pagination" ? 2 : 100)
                {
                    Definition = new IndexerDefinition { Id = id, Name = "Safe Indexer " + id, Tags = new HashSet<int>(), Settings = new TorznabSettings { BaseUrl = "https://indexer.invalid", ApiPath = "/api", ApiKey = "synthetic-secret", Categories = new[] { 5000 } } }
                };
                if (scenario == "guard-fallback")
                {
                    var chain = new IndexerPageableRequestChain();
                    chain.Add(FirstPageOnly(), false, false);
                    chain.AddTier();
                    chain.Add(NeverEnumerate(), true, true);
                    var generator = new Mock<IIndexerRequestGenerator>(MockBehavior.Strict);
                    generator.Setup(g => g.GetSearchRequests(It.IsAny<SingleEpisodeSearchCriteria>())).Returns(chain);
                    indexer.OverrideGenerator = generator.Object;
                }

                indexers.Add(indexer);
            }

            var factory = new Mock<IIndexerFactory>();
            factory.Setup(f => f.InteractiveSearchEnabled(true)).Returns(indexers);
            var service = new ReleaseSearchService(factory.Object, scene.Object, seriesService.Object, episodeService.Object, decisions.Object, LogManager.GetLogger("SyntheticSearch"));
            List<DownloadDecision> result;
            using (diagnosticLogger == null ? null : SearchDiagnostics.Start(diagnosticLogger))
            {
                result = await service.EpisodeSearch(episode, true, true);
            }

            return new RunResult { Decisions = result, Urls = urls.ToList(), DecisionInputs = decisionInputs, TimestampWrites = episodeService.Invocations.Count(i => i.Method.Name == "UpdateLastSearchTime") };
        }

        private sealed class RunResult
        {
            public List<DownloadDecision> Decisions { get; set; }
            public List<string> Urls { get; set; }
            public List<string> DecisionInputs { get; set; }
            public int TimestampWrites { get; set; }
        }

        private static IEnumerable<IndexerRequest> FirstPageOnly()
        {
            yield return new IndexerRequest("https://indexer.invalid/api?apikey=synthetic-secret", HttpAccept.Rss);
            throw new InvalidOperationException("Next page must remain lazy");
        }

        private static IEnumerable<IndexerRequest> NeverEnumerate()
        {
            return Enumerable.Range(0, 1).Select<int, IndexerRequest>(_ => throw new InvalidOperationException("Unused fallback must remain lazy"));
        }

        private sealed class SyntheticIndexer : Torznab
        {
            private readonly IParseIndexerResponse _parser;
            private readonly int _pageSize;
            public SyntheticIndexer(INewznabCapabilitiesProvider caps, IHttpClient http, IParseIndexerResponse parser, int pageSize)
                : base(caps, http, new Mock<IIndexerStatusService>().Object, new Mock<IConfigService>().Object, new Mock<IParsingService>().Object, LogManager.GetLogger("SyntheticIndexer"), new Mock<ILocalizationService>().Object)
            {
                _parser = parser;
                _pageSize = pageSize;
            }

            public override int PageSize => _pageSize;
            public IIndexerRequestGenerator OverrideGenerator { get; set; }
            public override IIndexerRequestGenerator GetRequestGenerator() => OverrideGenerator ?? base.GetRequestGenerator();
            public override IParseIndexerResponse GetParser() => _parser;
        }

        private sealed class CaptureTarget : Target
        {
            public ConcurrentQueue<LogEventInfo> Events { get; } = new ConcurrentQueue<LogEventInfo>();
            protected override void Write(LogEventInfo logEvent) => Events.Enqueue(logEvent);
        }
    }
}
