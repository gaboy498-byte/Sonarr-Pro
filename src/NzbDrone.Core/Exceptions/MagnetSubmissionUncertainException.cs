using System;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Exceptions
{
    // Stops automatic client fallback without treating an uncertain add as an indexer failure.
    public class MagnetSubmissionUncertainException : ReleaseDownloadException
    {
        public MagnetSubmissionUncertainException(ReleaseInfo release, Exception innerException)
            : base(release, "Magnet submission failed; client acceptance is unknown. Check the download client before retrying.", innerException)
        {
        }
    }
}
