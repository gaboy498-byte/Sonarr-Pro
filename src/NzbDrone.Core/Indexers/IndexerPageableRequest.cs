using System.Collections;
using System.Collections.Generic;

namespace NzbDrone.Core.Indexers
{
    public class IndexerPageableRequest : IEnumerable<IndexerRequest>
    {
        private readonly IEnumerable<IndexerRequest> _enumerable;

        public IndexerPageableRequest(IEnumerable<IndexerRequest> enumerable)
            : this(enumerable, null, null)
        {
        }

        public IndexerPageableRequest(IEnumerable<IndexerRequest> enumerable, bool? isTitleQuery, bool? isAlternateTitleQuery)
        {
            _enumerable = enumerable;
            IsTitleQuery = isTitleQuery;
            IsAlternateTitleQuery = isAlternateTitleQuery;
        }

        public bool? IsTitleQuery { get; }
        public bool? IsAlternateTitleQuery { get; }

        public IEnumerator<IndexerRequest> GetEnumerator()
        {
            return _enumerable.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return _enumerable.GetEnumerator();
        }
    }
}
