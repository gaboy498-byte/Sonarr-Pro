using System;
using System.Net;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using MonoTorrent;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download.FakeRelease;
using NzbDrone.Core.Download.MagnetMetadata;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Localization;
using NzbDrone.Core.MediaFiles.TorrentInfo;
using NzbDrone.Core.Organizer;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.ThingiProvider;

namespace NzbDrone.Core.Download
{
    public abstract class TorrentClientBase<TSettings> : DownloadClientBase<TSettings>
        where TSettings : IProviderConfig, new()
    {
        private enum MagnetDownloadContext
        {
            DirectMagnet,
            HttpRedirectToMagnet,
            HttpFallbackMagnet
        }

        protected readonly IHttpClient _httpClient;
        private readonly IBlocklistService _blocklistService;
        protected readonly ITorrentFileInfoReader _torrentFileInfoReader;

        // Constructed directly rather than injected: the inspector's only dependency is the
        // logger, and adding a constructor parameter would churn all 13 torrent client
        // subclasses for no benefit. The detection logic is tested directly against
        // FakeReleaseInspector, which is where all the behaviour lives.
        private readonly IInspectReleaseContents _fakeReleaseInspector;

        protected TorrentClientBase(ITorrentFileInfoReader torrentFileInfoReader,
            IHttpClient httpClient,
            IConfigService configService,
            IDiskProvider diskProvider,
            IRemotePathMappingService remotePathMappingService,
            ILocalizationService localizationService,
            IBlocklistService blocklistService,
            Logger logger,
            IMagnetMetadataResolver magnetMetadataResolver)
            : base(configService, diskProvider, remotePathMappingService, logger, localizationService)
        {
            _httpClient = httpClient;
            _blocklistService = blocklistService;
            _torrentFileInfoReader = torrentFileInfoReader;

            // Retain the constructor contract for torrent clients; grabbing never invokes discovery.
            _fakeReleaseInspector = new FakeReleaseInspector(logger);
        }

        public override DownloadProtocol Protocol => DownloadProtocol.Torrent;

        public virtual bool PreferTorrentFile => false;

        protected abstract string AddFromMagnetLink(RemoteEpisode remoteEpisode, string hash, string magnetLink);
        protected abstract string AddFromTorrentFile(RemoteEpisode remoteEpisode, string hash, string filename, byte[] fileContent);

        public override async Task<string> Download(RemoteEpisode remoteEpisode, IIndexer indexer)
        {
            var diagnostics = new TorrentGrabDiagnostics(remoteEpisode);
            try
            {
                var result = await DownloadWithDiagnostics(remoteEpisode, indexer, diagnostics);
                diagnostics.Completed = true;
                return result;
            }
            catch (FakeReleaseException)
            {
                diagnostics.Inspection = TorrentGrabInspection.Rejected;
                throw;
            }
            catch (System.OperationCanceledException)
            {
                if (diagnostics.Inspection == TorrentGrabInspection.InProgress)
                {
                    diagnostics.Inspection = TorrentGrabInspection.Cancelled;
                }

                throw;
            }
            finally
            {
                _logger.Info("{0}", diagnostics);
            }
        }

        private async Task<string> DownloadWithDiagnostics(RemoteEpisode remoteEpisode, IIndexer indexer, TorrentGrabDiagnostics diagnostics)
        {
            var torrentInfo = remoteEpisode.Release as TorrentInfo;

            string magnetUrl = null;
            string torrentUrl = null;

            if (remoteEpisode.Release.DownloadUrl.IsNotNullOrWhiteSpace() && remoteEpisode.Release.DownloadUrl.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                magnetUrl = remoteEpisode.Release.DownloadUrl;
            }
            else
            {
                torrentUrl = remoteEpisode.Release.DownloadUrl;
            }

            if (torrentInfo != null && !torrentInfo.MagnetUrl.IsNullOrWhiteSpace())
            {
                magnetUrl = torrentInfo.MagnetUrl;
            }

            var fakeReleaseProtectionEnabled = _configService.EnableFakeReleaseProtection;

            if (fakeReleaseProtectionEnabled)
            {
                EnsureReleaseTitleIsNotFake(remoteEpisode);

                if (torrentUrl.IsNotNullOrWhiteSpace())
                {
                    return await DownloadFromWebUrl(remoteEpisode, indexer, torrentUrl, diagnostics, magnetUrl);
                }

                if (magnetUrl.IsNotNullOrWhiteSpace())
                {
                    _logger.Warn("Magnet file-list inspection is delegated to the download client; Sonarr did not inspect its contents.");
                }
            }

            if (PreferTorrentFile)
            {
                if (torrentUrl.IsNotNullOrWhiteSpace())
                {
                    try
                    {
                        return await DownloadFromWebUrl(remoteEpisode, indexer, torrentUrl, diagnostics);
                    }
                    catch (Exception ex)
                    {
                        if (!magnetUrl.IsNullOrWhiteSpace())
                        {
                            throw;
                        }

                        _logger.Debug("Torrent download failed, trying magnet. ({0})", ex.Message);
                    }
                }

                if (magnetUrl.IsNotNullOrWhiteSpace())
                {
                    try
                    {
                        return await DownloadFromMagnetUrl(remoteEpisode, indexer, magnetUrl, diagnostics);
                    }
                    catch (NotSupportedException ex)
                    {
                        throw new ReleaseDownloadException(remoteEpisode.Release, "Magnet not supported by download client. ({0})", ex.Message);
                    }
                }
            }
            else
            {
                if (magnetUrl.IsNotNullOrWhiteSpace())
                {
                    try
                    {
                        return await DownloadFromMagnetUrl(remoteEpisode, indexer, magnetUrl, diagnostics);
                    }
                    catch (NotSupportedException ex)
                    {
                        if (torrentUrl.IsNullOrWhiteSpace())
                        {
                            throw new ReleaseDownloadException(remoteEpisode.Release, "Magnet not supported by download client. ({0})", ex.Message);
                        }

                        _logger.Debug("Magnet not supported by download client, trying torrent. ({0})", ex.Message);
                    }
                }

                if (torrentUrl.IsNotNullOrWhiteSpace())
                {
                    return await DownloadFromWebUrl(remoteEpisode, indexer, torrentUrl, diagnostics);
                }
            }

            return null;
        }

        private async Task<string> DownloadFromWebUrl(RemoteEpisode remoteEpisode, IIndexer indexer, string torrentUrl, TorrentGrabDiagnostics diagnostics, string fallbackMagnetUrl = null, int redirectCount = 0)
        {
            ValidateTorrentUrl(remoteEpisode, torrentUrl);
            HttpResponse response;

            try
            {
                var request = indexer?.GetDownloadRequest(torrentUrl) ?? new HttpRequest(torrentUrl);
                request.RateLimitKey = remoteEpisode?.Release?.IndexerId.ToString();
                request.Headers.Accept = "application/x-bittorrent";
                request.AllowAutoRedirect = false;

                response = await RetryStrategy
                    .ExecuteAsync(static async (state, token) => await state._httpClient.GetAsync(state.request, token), (_httpClient, request))
                    .ConfigureAwait(false);
            }
            catch (HttpException ex)
            {
                // Security rejections must never become HTTP-error magnet fallbacks.
                ValidateTorrentResponse(remoteEpisode, ex.Response);

                if (ex.Response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    _logger.Error(ex, "Downloading torrent file for episode '{0}' failed since it no longer exists ({1})", remoteEpisode.Release.Title, torrentUrl);
                    return await FallbackToMagnetOrThrow(remoteEpisode, indexer, fallbackMagnetUrl, diagnostics, new ReleaseUnavailableException(remoteEpisode.Release, "Downloading torrent failed", ex));
                }

                if ((int)ex.Response.StatusCode == 429)
                {
                    _logger.Error("API Grab Limit reached for {0}", torrentUrl);
                }
                else
                {
                    _logger.Error(ex, "Downloading torrent file for episode '{0}' failed ({1})", remoteEpisode.Release.Title, torrentUrl);
                }

                return await FallbackToMagnetOrThrow(remoteEpisode, indexer, fallbackMagnetUrl, diagnostics, new ReleaseDownloadException(remoteEpisode.Release, "Downloading torrent failed", ex));
            }
            catch (WebException ex)
            {
                _logger.Error(ex, "Downloading torrent file for episode '{0}' failed ({1})", remoteEpisode.Release.Title, torrentUrl);

                return await FallbackToMagnetOrThrow(remoteEpisode, indexer, fallbackMagnetUrl, diagnostics, new ReleaseDownloadException(remoteEpisode.Release, "Downloading torrent failed", ex));
            }

            ValidateTorrentResponse(remoteEpisode, response);

            if (response.HasHttpRedirect)
            {
                if (redirectCount >= 5)
                {
                    throw new ReleaseDownloadException(remoteEpisode.Release, "Torrent redirect limit exceeded; nothing was submitted.");
                }

                var location = response.Headers.GetSingleValue("Location");
                if (string.IsNullOrWhiteSpace(location))
                {
                    throw new ReleaseDownloadException(remoteEpisode.Release, "Torrent redirect has no destination; nothing was submitted.");
                }

                if (location.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                {
                    // Submission is deliberately outside the HTTP fetch catch blocks: an ambiguous
                    // client failure must never trigger a second submission through HTTP fallback.
                    return await DownloadFromMagnetUrl(remoteEpisode, indexer, location, diagnostics, MagnetDownloadContext.HttpRedirectToMagnet);
                }

                var destination = new Uri(new Uri(torrentUrl), location).AbsoluteUri;
                return await DownloadFromWebUrl(remoteEpisode, indexer, destination, diagnostics, fallbackMagnetUrl, redirectCount + 1);
            }

            if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300)
            {
                throw new ReleaseDownloadException(remoteEpisode.Release, "Unexpected torrent HTTP response; nothing was submitted.");
            }

            var torrentFile = response.ResponseData;
            diagnostics.Route = TorrentGrabRoute.TorrentResponse;

            var filename = string.Format("{0}.torrent", FileNameBuilder.CleanFileName(remoteEpisode.Release.Title));
            var hash = _torrentFileInfoReader.GetHashFromTorrentFile(torrentFile);

            EnsureReleaseIsNotBlocklisted(remoteEpisode, indexer, hash);
            diagnostics.Inspection = EnsureReleaseIsNotFake(remoteEpisode, torrentFile);

            diagnostics.Submission = TorrentGrabSubmission.Started;
            var actualHash = AddFromTorrentFile(remoteEpisode, hash, filename, torrentFile);
            diagnostics.Submission = TorrentGrabSubmission.Succeeded;

            if (actualHash.IsNotNullOrWhiteSpace() && hash != actualHash)
            {
                _logger.Debug(
                    "{0} did not return the expected InfoHash for '{1}', Sonarr could potentially lose track of the download in progress.",
                    Definition.Implementation,
                    remoteEpisode.Release.DownloadUrl);
            }

            return actualHash;
        }

        private Task<string> FallbackToMagnetOrThrow(RemoteEpisode remoteEpisode, IIndexer indexer, string magnetUrl, TorrentGrabDiagnostics diagnostics, Exception exception)
        {
            if (magnetUrl.IsNullOrWhiteSpace())
            {
                throw exception;
            }

            _logger.Warn(exception, "Unable to inspect torrent for '{0}', falling back to uninspectable magnet route", remoteEpisode.Release.Title);
            return DownloadFromMagnetUrl(remoteEpisode, indexer, magnetUrl, diagnostics, MagnetDownloadContext.HttpFallbackMagnet);
        }

        private Task<string> DownloadFromMagnetUrl(RemoteEpisode remoteEpisode,
            IIndexer indexer,
            string magnetUrl,
            TorrentGrabDiagnostics diagnostics,
            MagnetDownloadContext context = MagnetDownloadContext.DirectMagnet)
        {
            diagnostics.Route = context switch
            {
                MagnetDownloadContext.HttpRedirectToMagnet => TorrentGrabRoute.HttpRedirectToMagnet,
                MagnetDownloadContext.HttpFallbackMagnet => TorrentGrabRoute.HttpFallbackMagnet,
                _ => TorrentGrabRoute.DirectMagnet
            };
            string hash = null;
            string actualHash = null;
            MagnetLink originalMagnet;

            try
            {
                originalMagnet = MagnetLink.Parse(magnetUrl);
                hash = originalMagnet.InfoHashes.V1OrV2.ToHex();
            }
            catch (FormatException)
            {
                throw new ReleaseDownloadException(remoteEpisode.Release, "Failed to parse magnet link; the magnet was not submitted.");
            }
            catch (ArgumentException)
            {
                throw new ReleaseDownloadException(remoteEpisode.Release, "Failed to parse magnet link; the magnet was not submitted.");
            }

            if (hash != null)
            {
                EnsureReleaseIsNotBlocklisted(remoteEpisode, indexer, hash);

                // Parsing validates identity, not the magnet's contents. The configured client
                // owns all tracker/peer activity and metadata discovery for this route.
                diagnostics.Inspection = TorrentGrabInspection.DelegatedToDownloadClient;

                diagnostics.Submission = TorrentGrabSubmission.Started;
                try
                {
                    actualHash = AddFromMagnetLink(remoteEpisode, hash, magnetUrl);
                }
                catch (Exception ex) when (ex is not NotSupportedException)
                {
                    // NotSupportedException is the existing pre-submission capability contract.
                    // Other failures may follow an accepted add with a lost acknowledgement.
                    // ReleaseDownloadException also stops DownloadService cross-client fallback.
                    throw new MagnetSubmissionUncertainException(remoteEpisode.Release, ex);
                }

                diagnostics.Submission = TorrentGrabSubmission.Succeeded;
            }

            if (actualHash.IsNotNullOrWhiteSpace() && hash != actualHash)
            {
                _logger.Debug(
                    "{0} did not return the expected InfoHash for '{1}', Sonarr could potentially lose track of the download in progress.",
                    Definition.Implementation,
                    remoteEpisode.Release.DownloadUrl);
            }

            return Task.FromResult(actualHash);
        }

        private static void ValidateTorrentUrl(RemoteEpisode remoteEpisode, string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ReleaseDownloadException(remoteEpisode.Release, "Unsupported torrent URL scheme; nothing was submitted.");
            }

            RejectExecutableName(remoteEpisode, Uri.UnescapeDataString(uri.AbsolutePath));
        }

        private static void RejectExecutableName(RemoteEpisode remoteEpisode, string name)
        {
            if (FakeReleaseInspector.IsDangerousReleaseTitle(name?.TrimEnd(' ', '.')))
            {
                throw new FakeReleaseException(
                    remoteEpisode.Release,
                    FakeReleaseRejectionReason.ExecutablePayload,
                    "Executable download transport rejected; nothing was submitted.");
            }
        }

        private static void ValidateTorrentResponse(RemoteEpisode remoteEpisode, HttpResponse response)
        {
            var contentType = response.Headers.GetSingleValue("Content-Type")?.Split(';')[0].Trim();
            if (string.Equals(contentType, "application/x-msdownload", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(contentType, "application/x-msdos-program", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(contentType, "application/x-executable", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(contentType, "application/x-sh", StringComparison.OrdinalIgnoreCase))
            {
                throw new FakeReleaseException(
                    remoteEpisode.Release,
                    FakeReleaseRejectionReason.ExecutablePayload,
                    "Executable HTTP response rejected; nothing was submitted.");
            }

            var disposition = response.Headers.GetSingleValue("Content-Disposition");
            if (disposition != null)
            {
                if (!ContentDispositionHeaderValue.TryParse(disposition, out var parsed))
                {
                    throw new ReleaseDownloadException(remoteEpisode.Release, "Invalid download filename header; nothing was submitted.");
                }

                RejectExecutableName(remoteEpisode, parsed.FileName?.Trim('"'));
                RejectExecutableName(remoteEpisode, parsed.FileNameStar?.Trim('"'));
            }

            var data = response.ResponseData;
            if (data?.Length >= 2 &&
                ((data[0] == 0x4d && data[1] == 0x5a) ||
                 (data[0] == 0x23 && data[1] == 0x21) ||
                 (data.Length >= 4 && data[0] == 0x7f && data[1] == 0x45 && data[2] == 0x4c && data[3] == 0x46)))
            {
                throw new FakeReleaseException(
                    remoteEpisode.Release,
                    FakeReleaseRejectionReason.ExecutablePayload,
                    "Executable HTTP payload rejected; nothing was submitted.");
            }
        }

        private TorrentGrabInspection EnsureReleaseIsNotFake(RemoteEpisode remoteEpisode, byte[] torrentFile)
        {
            if (!_configService.EnableFakeReleaseProtection)
            {
                return TorrentGrabInspection.ProtectionDisabled;
            }

            TorrentContents contents;

            try
            {
                contents = _torrentFileInfoReader.GetContentsFromTorrentFile(torrentFile);
            }
            catch (Exception ex)
            {
                // The hash was already read from this file, so a failure here is unexpected.
                // Inspection is a safety net, not a gate: let the grab proceed rather than
                // blocking a release because we could not read its file list.
                _logger.Warn(ex, "Unable to read contents of torrent for '{0}', fake-release inspection failed open", remoteEpisode.Release.Title);
                return TorrentGrabInspection.FailedOpenContents;
            }

            if (contents?.Files == null || contents.Files.Empty())
            {
                _logger.Warn("Torrent contents for '{0}' were empty; fake-release inspection was not performed", remoteEpisode.Release.Title);
                return TorrentGrabInspection.FailedOpenContents;
            }

            var detection = _fakeReleaseInspector.Inspect(contents);

            if (detection.IsFake)
            {
                _logger.Warn("Release '{0}' rejected as fake ({1}): {2}",
                    remoteEpisode.Release.Title,
                    detection.Reason,
                    detection.Message);

                throw new FakeReleaseException(
                    remoteEpisode.Release,
                    detection.Reason,
                    string.Format("Release rejected as fake: {0}", detection.Message));
            }

            return TorrentGrabInspection.VerifiedClean;
        }

        private void EnsureReleaseTitleIsNotFake(RemoteEpisode remoteEpisode)
        {
            if (!FakeReleaseInspector.IsDangerousReleaseTitle(remoteEpisode.Release.Title))
            {
                return;
            }

            throw new FakeReleaseException(
                remoteEpisode.Release,
                FakeReleaseRejectionReason.ExecutablePayload,
                "Release title ends with a dangerous executable or script extension");
        }

        private void EnsureReleaseIsNotBlocklisted(RemoteEpisode remoteEpisode, IIndexer indexer, string hash)
        {
            var indexerSettings = indexer?.Definition?.Settings as ITorrentIndexerSettings;
            var torrentInfo = remoteEpisode.Release as TorrentInfo;
            var torrentInfoHash = torrentInfo?.InfoHash;

            // If the release didn't come from an interactive search,
            // the hash wasn't known during processing and the
            // indexer is configured to reject blocklisted releases
            // during grab check if it's already been blocklisted.

            if (torrentInfo != null && torrentInfoHash.IsNullOrWhiteSpace())
            {
                // If the hash isn't known from parsing we set it here so it can be used for blocklisting.
                torrentInfo.InfoHash = hash;

                if (remoteEpisode.ReleaseSource != ReleaseSourceType.InteractiveSearch &&
                    indexerSettings?.RejectBlocklistedTorrentHashesWhileGrabbing == true &&
                    _blocklistService.BlocklistedTorrentHash(remoteEpisode.Series.Id, hash))
                {
                    throw new ReleaseBlockedException(remoteEpisode.Release, "Release previously added to blocklist");
                }
            }
        }
    }
}
