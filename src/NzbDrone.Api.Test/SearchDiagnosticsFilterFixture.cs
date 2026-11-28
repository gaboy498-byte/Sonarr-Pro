using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NLog;
using NLog.Config;
using NLog.Targets;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.IndexerSearch;
using Sonarr.Http;

namespace NzbDrone.Api.Test
{
    [TestFixture]
    public class SearchDiagnosticsFilterFixture
    {
        [TestCase("?episodeId=1")]
        [TestCase("?seriesId=1&seasonNumber=3")]
        public async Task total_search_includes_response_preparation_and_writing(string query)
        {
            var target = new CaptureTarget();
            var config = new LoggingConfiguration();
            config.AddRule(LogLevel.Debug, LogLevel.Fatal, target);
            using var logs = new LogFactory { Configuration = config };
            var filter = new InteractiveSearchDiagnosticsAttribute(logs.GetLogger("SearchPerformance"));
            var action = Context(query);
            var filters = new List<IFilterMetadata>();
            var resource = new ResourceExecutingContext(action, filters, new List<IValueProviderFactory>());
            await filter.OnResourceExecutionAsync(resource, async () =>
            {
                SearchDiagnostics.IsActive.Should().BeTrue();
                using (SearchDiagnostics.Measure(SearchPhase.ResponsePreparation))
                {
                    await Task.Delay(20);
                }

                var result = new OkObjectResult(new[] { "synthetic" });
                await filter.OnResultExecutionAsync(new ResultExecutingContext(action, filters, result, new object()), async () =>
                {
                    await Task.Delay(40);
                    return new ResultExecutedContext(action, filters, result, new object());
                });
                return new ResourceExecutedContext(action, filters);
            });

            SearchDiagnostics.IsActive.Should().BeFalse();
            var summary = target.Events.Single();
            var preparation = Convert.ToDouble(summary.Properties["ResponsePreparationMs"]);
            var writing = Convert.ToDouble(summary.Properties["ResponseWriteMs"]);
            preparation.Should().BeGreaterThanOrEqualTo(10);
            writing.Should().BeGreaterThanOrEqualTo(30);
            Convert.ToDouble(summary.Properties["TotalMs"]).Should().BeGreaterThanOrEqualTo(preparation + writing);
        }

        [Test]
        public async Task rss_is_not_an_interactive_operation()
        {
            var filter = new InteractiveSearchDiagnosticsAttribute();
            var action = Context(string.Empty);
            var filters = new List<IFilterMetadata>();
            await filter.OnResourceExecutionAsync(new ResourceExecutingContext(action, filters, new List<IValueProviderFactory>()), () =>
            {
                SearchDiagnostics.IsActive.Should().BeFalse();
                return Task.FromResult(new ResourceExecutedContext(action, filters));
            });
        }

        [Test]
        public async Task original_errors_survive_and_scopes_are_restored()
        {
            var target = new MemoryTarget { Layout = "${message}" };
            var config = new LoggingConfiguration();
            config.AddRule(LogLevel.Debug, LogLevel.Fatal, target);
            using var logs = new LogFactory { Configuration = config };
            var filter = new InteractiveSearchDiagnosticsAttribute(logs.GetLogger("SearchPerformance"));
            var action = Context("?episodeId=1&apikey=synthetic-secret");
            var expected = new InvalidOperationException("synthetic-secret");
            Func<Task> run = () => filter.OnResourceExecutionAsync(new ResourceExecutingContext(action, new List<IFilterMetadata>(), new List<IValueProviderFactory>()), () => throw expected);
            (await run.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(expected);
            SearchDiagnostics.IsActive.Should().BeFalse();
            target.Logs.Single().Should().Contain("Outcome=Failure").And.NotContain("synthetic-secret");
        }

        private static ActionContext Context(string query)
        {
            var http = new DefaultHttpContext();
            http.Request.QueryString = new QueryString(query);
            return new ActionContext(http, new RouteData(), new ActionDescriptor());
        }

        [TestCase(typeof(Sonarr.Api.V3.Indexers.ReleaseController))]
        [TestCase(typeof(Sonarr.Api.V5.Release.ReleaseController))]
        public void both_api_versions_use_the_complete_pipeline_filter(Type controller)
        {
            controller.GetMethod("GetReleases").GetCustomAttributes(typeof(InteractiveSearchDiagnosticsAttribute), false).Should().ContainSingle();
        }

        [Test]
        public async Task configured_info_level_does_not_enable_diagnostics_through_the_sidebar_trace_rule()
        {
            var target = new MemoryTarget { Layout = "${message}" };
            var logging = new LoggingConfiguration();
            logging.AddRule(LogLevel.Trace, LogLevel.Fatal, target);
            using var logs = new LogFactory { Configuration = logging };
            var config = new Mock<IConfigFileProvider>();
            config.SetupGet(c => c.LogLevel).Returns("info");
            using var services = new ServiceCollection().AddSingleton(config.Object).BuildServiceProvider();
            var action = Context("?episodeId=1");
            action.HttpContext.RequestServices = services;
            var filters = new List<IFilterMetadata>();
            await new InteractiveSearchDiagnosticsAttribute(logs.GetLogger("SearchPerformance")).OnResourceExecutionAsync(new ResourceExecutingContext(action, filters, new List<IValueProviderFactory>()), () =>
            {
                SearchDiagnostics.IsActive.Should().BeFalse();
                return Task.FromResult(new ResourceExecutedContext(action, filters));
            });
            target.Logs.Should().BeEmpty();
        }

        private sealed class CaptureTarget : Target
        {
            public List<LogEventInfo> Events { get; } = new List<LogEventInfo>();
            protected override void Write(LogEventInfo logEvent) => Events.Add(logEvent);
        }

        [Test]
        public async Task actual_mvc_json_serialization_runs_inside_the_operation()
        {
            var target = new MemoryTarget { Layout = "${message}" };
            var logging = new LoggingConfiguration();
            logging.AddRule(LogLevel.Debug, LogLevel.Fatal, target);
            using var logs = new LogFactory { Configuration = logging };
            var collection = new ServiceCollection();
            using var listener = new DiagnosticListener("SyntheticMvc");
            collection.AddSingleton<DiagnosticListener>(listener);
            collection.AddSingleton<DiagnosticSource>(listener);
            collection.AddLogging();
            collection.AddControllers();
            using var services = collection.BuildServiceProvider();
            var action = Context("?episodeId=1");
            action.HttpContext.RequestServices = services;
            using var body = new MemoryStream();
            action.HttpContext.Response.Body = body;
            var payload = new SyntheticPayload();
            var filter = new InteractiveSearchDiagnosticsAttribute(logs.GetLogger("SearchPerformance"));
            var filters = new List<IFilterMetadata>();
            await filter.OnResourceExecutionAsync(new ResourceExecutingContext(action, filters, new List<IValueProviderFactory>()), async () =>
            {
                var result = new OkObjectResult(payload);
                await filter.OnResultExecutionAsync(new ResultExecutingContext(action, filters, result, new object()), async () =>
                {
                    await result.ExecuteResultAsync(action);
                    return new ResultExecutedContext(action, filters, result, new object());
                });
                return new ResourceExecutedContext(action, filters);
            });
            payload.WasReadWhileActive.Should().BeTrue();
            System.Text.Encoding.UTF8.GetString(body.ToArray()).Should().Contain("synthetic-payload");
            target.Logs.Single().Should().Contain("ResponseWriteMs").And.NotContain("synthetic-payload");
            SearchDiagnostics.IsActive.Should().BeFalse();
        }

        private sealed class SyntheticPayload
        {
            internal bool WasReadWhileActive { get; private set; }
            public string Value
            {
                get
                {
                    WasReadWhileActive = SearchDiagnostics.IsActive;
                    return "synthetic-payload";
                }
            }
        }
    }
}
