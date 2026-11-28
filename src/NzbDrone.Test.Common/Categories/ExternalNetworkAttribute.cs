using NUnit.Framework;

namespace NzbDrone.Test.Common.Categories
{
    public class ExternalNetworkAttribute : CategoryAttribute
    {
        public ExternalNetworkAttribute()
            : base("ExternalNetwork")
        {
        }
    }
}
