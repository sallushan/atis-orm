using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Text;

namespace Atis.Orm.Abstractions
{
    public interface IExpressionCacheKeyProvider
    {
        /// <summary>
        ///     Returns the key under which the compiled form of <paramref name="expression"/> is cached.
        ///     Two expressions must get equal keys if and only if they can share one compiled query. The default
        ///     implementation returns a <see cref="string"/> that describes the whole tree, so a different query
        ///     can never get the same key.
        /// </summary>
        /// <returns>
        ///     The key, or <c>null</c> when this expression must not be cached. The query still runs; it is
        ///     compiled again every time.
        /// </returns>
        object GetCacheKey(Expression expression);
    }
}
