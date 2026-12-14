using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Text;

using Atis.Orm.Abstractions;
namespace Atis.Orm.Services
{
    /// <summary>
    ///     Builds the cache key as text that describes the whole tree (see <see cref="ExpressionCacheKeyWriter"/>).
    ///     A query that holds a constant which is not a plain value gets no key, so it is never cached.
    /// </summary>
    public class ExpressionCacheKeyProvider : IExpressionCacheKeyProvider
    {
        public object GetCacheKey(Expression expression)
        {
            return ExpressionCacheKeyWriter.TryWrite(expression);
        }
    }
}
