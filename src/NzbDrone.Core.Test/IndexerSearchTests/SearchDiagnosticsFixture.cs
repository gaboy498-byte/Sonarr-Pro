using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NLog.Config;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.ProgressMessaging;

namespace NzbDrone.Core.Test.IndexerSearchTests
{
    [TestFixture]
    public class SearchDiagnosticsFixture
    {
        private CaptureTarget _target;
        private LogFactory _logs;
        private Logger _logger;

        [SetUp]
        public void SetUp()
        {
            _target = new CaptureTarget();
            var config = new LoggingConfiguration();
            config.AddRule(LogLevel.Trace, LogLevel.Fatal, _target);
            _logs = new LogFactory { Configuration = config };
            _logger = _logs.GetLogger("SearchPerformance");
        }

        [TearDown]
        public void TearDown()
        {
            _logs.Dispose();
        }

        [Test]
        public async Task concurrent_indexers_use_wall_time_and_identify_the_slowest()
        {
            using (SearchDiagnostics.Start(_logger))
            {
                await Indexer(0, 1);
            }

            _target.Events.Clear();
            using (SearchDiagnostics.Start(_logger))
            using (SearchDiagnostics.BeginMapping("Default", 2))
            {
                await Task.WhenAll(Indexer(1, 80), Indexer(2, 160));
            }

            var summary = Event("SearchCompleted");
            summary.Properties["SlowestIndexerId"].Should().Be(2);
            Convert.ToDouble(summary.Properties["IndexerWorkMs"]).Should().BeGreaterThan(Convert.ToDouble(summary.Properties["SlowestIndexerMs"]));
            Convert.ToDouble(summary.Properties["TotalMs"]).Should().BeLessThan(Convert.ToDouble(summary.Properties["IndexerWorkMs"]));
            Convert.ToDouble(summary.Properties["TotalMs"]).Should().BeGreaterThanOrEqualTo(Convert.ToDouble(summary.Properties["SlowestIndexerMs"]));
            summary.Properties["MappingCount"].Should().Be(1L);
            _target.Events.Count(e => Equals(e.Properties["Event"], "IndexerCompleted")).Should().Be(2);
        }

        [Test]
        public void repeated_requests_are_observed_without_exposing_their_identity()
        {
            const string secret = "synthetic-secret-passkey";
            var request = new HttpRequest("https://tracker.invalid/" + secret + "?apikey=" + secret + "&q=magnet%3Asecret");
            using (SearchDiagnostics.Start(_logger))
            using (SearchDiagnostics.BeginMapping("SearchTitle", 1))
            using (SearchDiagnostics.BeginIndexer(1, "https://indexer.invalid/" + secret))
            {
                SearchDiagnostics.RecordQueryPlan(true, true);
                using (SearchDiagnostics.BeginQuery(true, true))
                {
                    using (SearchDiagnostics.BeginRequest(request))
                    {
                    }

                    using (SearchDiagnostics.BeginRequest(request))
                    {
                    }
                }
            }

            var summary = Event("SearchCompleted");
            summary.Properties["RequestCount"].Should().Be(2L);
            summary.Properties["DuplicateRequestCount"].Should().Be(1L);
            summary.Properties["GeneratedAlternateTitleQueries"].Should().Be(1L);
            summary.Properties["ExecutedAlternateTitleQueries"].Should().Be(1L);
            AllText().Should().NotContain(secret).And.NotContain("https://").And.NotContain("magnet").And.NotContain("apikey");
            _target.Events.Should().OnlyContain(e => e.Exception == null && !e.Properties.ContainsKey("Status"));
        }

        [Test]
        public void generated_but_unexecuted_queries_and_unknown_classification_are_explicit()
        {
            using (SearchDiagnostics.Start(_logger))
            using (SearchDiagnostics.BeginIndexer(1, "Safe Indexer"))
            {
                SearchDiagnostics.RecordQueryPlan(true, true);
                SearchDiagnostics.RecordQueryPlan(null, null);
            }

            Event("SearchCompleted").Properties["GeneratedQueries"].Should().Be(2L);
            Event("SearchCompleted").Properties["ExecutedQueries"].Should().Be(0L);
            Event("SearchCompleted").Properties["GeneratedUnknownQueries"].Should().Be(1L);
        }

        [Test]
        public void failure_message_and_status_never_become_diagnostics_or_sidebar_progress()
        {
            var queue = new Mock<IManageCommandQueue>();
            var events = new Mock<IEventAggregator>();
            _logs.Configuration.AddRule(LogLevel.Trace, LogLevel.Fatal, new ProgressMessageTarget(events.Object, queue.Object));
            _logs.ReconfigExistingLoggers();
            ProgressMessageContext.CommandModel = new CommandModel { Body = new EpisodeSearchCommand() };
            try
            {
                using (SearchDiagnostics.Start(_logger))
                using (SearchDiagnostics.BeginIndexer(1, "Safe Indexer"))
                using (var request = SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/?token=secret")))
                {
                    request.Fail(new WebException("signed URL magnet:?token=secret", WebExceptionStatus.Timeout));
                }

                Event("IndexerCompleted").Properties["Outcome"].Should().Be("Timeout");
                AllText().Should().NotContain("secret").And.NotContain("magnet:");
                queue.Verify(q => q.SetMessage(It.IsAny<CommandModel>(), It.IsAny<string>()), Times.Never());
                events.Verify(e => e.PublishEvent(It.IsAny<CommandUpdatedEvent>()), Times.Never());
            }
            finally
            {
                ProgressMessageContext.CommandModel = null;
            }
        }

        [Test]
        public async Task simultaneous_operations_have_separate_ids_and_repeat_counters()
        {
            async Task Run()
            {
                using (SearchDiagnostics.Start(_logger))
                using (SearchDiagnostics.BeginIndexer(1, "Safe"))
                {
                    await Task.Yield();
                    using (SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/")))
                    {
                    }
                }
            }

            await Task.WhenAll(Run(), Run());
            var completed = _target.Events.Where(e => Equals(e.Properties["Event"], "SearchCompleted")).ToList();
            completed.Select(e => e.Properties["SearchOperationId"]).Distinct().Should().HaveCount(2);
            completed.Should().OnlyContain(e => Equals(e.Properties["DuplicateRequestCount"], 0L));
            SearchDiagnostics.IsActive.Should().BeFalse();
        }

        [Test]
        public void repeat_tracking_is_bounded_and_reports_incomplete_coverage()
        {
            using (SearchDiagnostics.Start(_logger))
            using (SearchDiagnostics.BeginIndexer(1, "Safe"))
            {
                for (var i = 0; i < 4100; i++)
                {
                    using (SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/" + i)))
                    {
                    }
                }

                using (SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/0")))
                {
                }
            }

            Event("SearchCompleted").Properties["UntrackedRequestCount"].Should().Be(4L);
            Event("SearchCompleted").Properties["DuplicateRequestCount"].Should().Be(1L);
            Event("SearchCompleted").Properties["RequestCount"].Should().Be(4101L);
        }

        [Test]
        public void disabled_logging_does_not_start_diagnostic_context()
        {
            using var logs = new LogFactory { Configuration = new LoggingConfiguration() };
            SearchDiagnostics.Start(logs.GetLogger("Disabled")).Should().BeNull();
            SearchDiagnostics.IsActive.Should().BeFalse();
            SearchDiagnostics.BeginIndexer(1, "Safe").Should().BeNull();
            SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/")).Should().BeNull();
        }

        [Test]
        public void logging_failure_cannot_replace_the_original_application_exception()
        {
            var config = new LoggingConfiguration();
            config.AddRule(LogLevel.Trace, LogLevel.Fatal, new ThrowingTarget());
            using var logs = new LogFactory { Configuration = config, ThrowExceptions = true };
            var expected = new InvalidOperationException("original application failure");
            Action run = () =>
            {
                using (SearchDiagnostics.Start(logs.GetLogger("Throwing")))
                using (SearchDiagnostics.BeginMapping("Default", 1))
                using (SearchDiagnostics.BeginIndexer(1, "Safe"))
                using (SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/")))
                {
                    throw expected;
                }
            };
            run.Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(expected);
            SearchDiagnostics.IsActive.Should().BeFalse();
        }

        private sealed class ThrowingTarget : Target
        {
            protected override void Write(LogEventInfo logEvent) => throw new InvalidOperationException("synthetic logging failure");
        }

        [TestCase("Safe Indexer\n")]
        [TestCase("Safe Indexer\r")]
        [TestCase("Safe\r\nIndexer")]
        [TestCase("magnet:?xt=synthetic-secret")]
        [TestCase("Indexer apikey synthetic-secret")]
        public void untrusted_display_names_are_redacted_wholesale(string name)
        {
            using (SearchDiagnostics.Start(_logger))
            using (SearchDiagnostics.BeginIndexer(1, name))
            {
            }

            Event("IndexerCompleted").Properties["IndexerName"].Should().Be("[redacted]");
            Event("SearchCompleted").Properties["SlowestIndexerName"].Should().Be("[redacted]");
            AllText().Should().NotContain(name);
        }

        [Test]
        public void debug_counting_does_not_emit_request_trace_even_when_a_target_accepts_trace()
        {
            using (SearchDiagnostics.Start(_logger, true, false))
            using (SearchDiagnostics.BeginIndexer(1, "Safe"))
            using (SearchDiagnostics.BeginRequest(new HttpRequest("https://synthetic.invalid/")))
            {
            }

            _target.Events.Should().NotContain(e => Equals(e.Properties["Event"], "RequestCompleted"));
            Event("SearchCompleted").Properties["RequestCount"].Should().Be(1L);
        }

        private async Task Indexer(int id, int milliseconds)
        {
            using (SearchDiagnostics.BeginIndexer(id, "Synthetic " + id))
            {
                await Task.Delay(milliseconds);
            }
        }

        private LogEventInfo Event(string name) => _target.Events.Single(e => Equals(e.Properties["Event"], name));
        private string AllText() => string.Join("\n", _target.Events.Select(e => e.FormattedMessage + string.Join(" ", e.Properties.Values)));

        private sealed class CaptureTarget : Target
        {
            public ConcurrentQueue<LogEventInfo> Events { get; } = new ConcurrentQueue<LogEventInfo>();
            protected override void Write(LogEventInfo logEvent) => Events.Enqueue(logEvent);
        }
    }
}
