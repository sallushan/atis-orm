using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;

namespace Atis.SqlExpressionEngine.Postprocessors
{
    /// <summary>
    ///     <para>
    ///         Turns a query that is nothing but an <c>EXISTS</c> into a query: a select whose single column is
    ///         that <c>EXISTS</c>.
    ///     </para>
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <c>Any()</c> converts to an <see cref="SqlExistsExpression"/> wherever it is written, and that is
    ///         right everywhere except at the very top, where <c>db.Items.Any(...)</c> <em>is</em> the whole query.
    ///         A condition cannot be the whole query, so it is put in the select list of one.
    ///     </para>
    ///     <para>
    ///         That is all this does. How a condition is written when it is a value (<c>CASE WHEN ... THEN 1 ELSE 0</c>
    ///         or whatever the database uses) and how the reader gets a <see cref="bool"/> back are for the translator
    ///         and the element factory, exactly as for <c>Select(x =&gt; x.Children.Any())</c>.
    ///     </para>
    ///     <para>
    ///         Only the root is looked at, so an <c>EXISTS</c> inside a larger query is left alone. The result is a
    ///         derived table, no longer an <c>EXISTS</c>, so running this again changes nothing.
    ///     </para>
    /// </remarks>
    public class ExistsToQueryPostprocessor : ISqlExpressionPostprocessor
    {
        private readonly ISqlExpressionFactory sqlFactory;

        /// <summary>
        ///     Initializes a new instance of the <see cref="ExistsToQueryPostprocessor"/> class.
        /// </summary>
        public ExistsToQueryPostprocessor(ISqlExpressionFactory sqlFactory)
        {
            this.sqlFactory = sqlFactory ?? throw new ArgumentNullException(nameof(sqlFactory));
        }

        /// <inheritdoc />
        public void Initialize()
        {
            // Stateless.
        }

        /// <inheritdoc />
        public SqlExpression Postprocess(SqlExpression sqlExpression)
        {
            // All(pred) at the top is rewritten to !Any(!pred), so the root is NOT EXISTS: a condition too
            if (!IsExistsCondition(sqlExpression))
                return sqlExpression;

            var query = this.sqlFactory.CreateSelectQueryFromStandaloneSelect(new SqlStandaloneSelectExpression(sqlExpression));
            return this.sqlFactory.ConvertSelectQueryToDeriveTable(query);
        }

        // EXISTS (Any), or EXISTS under any number of NOTs (All, !Any, !All)
        private static bool IsExistsCondition(SqlExpression sqlExpression)
        {
            while (sqlExpression is SqlNotExpression not)
                sqlExpression = not.Operand;
            return sqlExpression is SqlExistsExpression;
        }
    }
}
