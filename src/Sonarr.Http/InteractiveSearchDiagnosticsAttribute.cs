using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Filters;
using NLog;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.IndexerSearch;

namespace Sonarr.Http
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class InteractiveSearchDiagnosticsAttribute : Attribute, IAsyncResourceFilter, IAsyncResultFilter
    {
        private readonly Logger _logger;

        public InteractiveSearchDiagnosticsAttribute()
            : this(LogManager.GetLogger("SearchPerformance"))
        {
        }

        public InteractiveSearchDiagnosticsAttribute(Logger logger) => _logger = logger;

        public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
        {
            var query = context.HttpContext.Request.Query;
            if (!query.ContainsKey("episodeId") && !(query.ContainsKey("seriesId") && query.ContainsKey("seasonNumber")))
            {
                await next();
                return;
            }

            // Resource filters include action execution and result formatting/writing.
            var config = context.HttpContext.RequestServices?.GetService(typeof(IConfigFileProvider)) as IConfigFileProvider;
            var level = config?.LogLevel;
            bool? enabled = level == null ? null : level.Equals("debug", StringComparison.OrdinalIgnoreCase) || level.Equals("trace", StringComparison.OrdinalIgnoreCase);
            bool? trace = level == null ? null : level.Equals("trace", StringComparison.OrdinalIgnoreCase);

            // The sidebar target enables all NLog levels, even when application logs are Info.
            using var operation = SearchDiagnostics.Start(_logger, enabled, trace);
            try
            {
                var executed = await next();
                if (executed.Exception != null || context.HttpContext.Response.StatusCode >= 400)
                {
                    operation?.Fail();
                }
            }
            catch
            {
                operation?.Fail();
                throw;
            }
        }

        public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
        {
            using (SearchDiagnostics.Measure(SearchPhase.ResponseWrite))
            {
                await next();
            }
        }
    }
}
