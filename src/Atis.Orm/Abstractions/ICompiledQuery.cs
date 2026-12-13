using System.Collections.Generic;

namespace Atis.Orm.Abstractions
{
    public interface ICompiledQuery
    {
        /// <summary>
        ///     Identifies this compiled query by what it is, not by when it was made: a hash of its command text, the same on every
        ///     server and after every restart (see <see cref="QueryExecutionInfo.QueryId"/>). May be <c>null</c> for an implementation
        ///     that does not provide one.
        /// </summary>
        string Id { get; }

        /// <param name="queryContext">
        ///     Supplies the values of contextual parameters. May be <c>null</c> only for a query that has none;
        ///     a contextual parameter met without one is an error.
        /// </param>
        IExecutionContext GetExecutionContext(IReadOnlyDictionary<string, object> parameterValuesByIdentity, bool useInitialValues, IQueryContext queryContext = null);
    }
}