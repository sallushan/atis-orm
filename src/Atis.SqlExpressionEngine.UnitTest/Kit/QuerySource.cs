using System.Linq.Expressions;
using Atis.Orm;

namespace Atis.SqlExpressionEngine.UnitTest
{
    /// <summary>
    ///     For queries that do not start from a table: <c>db.Source().Select(() => new { n = 1 })</c> and
    ///     <c>db.Source().From(() => new { a = Table&lt;A&gt;(), b = Table&lt;B&gt;() })</c>. Those two are extension
    ///     methods on the query provider, and the context keeps its provider to itself.
    /// </summary>
    public static class QuerySource
    {
        public static IQueryProvider Source(this DataContext db) => db.CreateQuery<Invoice>().Provider;
    }
}
