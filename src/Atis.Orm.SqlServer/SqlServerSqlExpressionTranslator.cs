using System;

using Atis.Orm.Abstractions;
using Atis.Orm.Translation;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.Orm.SqlServer
{
    /// <summary>
    ///     <para>
    ///         SQL Server dialect translator. Overrides the provider-agnostic base to emit
    ///         real T-SQL for constructs whose default rendering is not valid SQL Server syntax.
    ///     </para>
    /// </summary>
    public class SqlServerSqlExpressionTranslator : SqlExpressionTranslatorBase
    {
        /// <summary>Constructs a translator that spells names the SQL Server way (see <see cref="SqlServerNaming"/>).</summary>
        public SqlServerSqlExpressionTranslator()
            : base(new SqlServerNaming())
        {
        }

        /// <summary>Constructs a translator that spells table and column names through <paramref name="naming"/>.</summary>
        public SqlServerSqlExpressionTranslator(ISqlNaming naming)
            : this(naming, false)
        {
        }

        /// <summary>
        ///     Constructs a translator that also decides whether correlated APPLY is rewritten as a join
        ///     (see <see cref="SqlServerExtension.RewriteApplyAsJoin"/>).
        /// </summary>
        public SqlServerSqlExpressionTranslator(ISqlNaming naming, bool rewriteApplyAsJoin)
            : base(naming)
        {
            this.rewriteApplyAsJoin = rewriteApplyAsJoin;
        }

        private readonly bool rewriteApplyAsJoin;

        /// <inheritdoc />
        protected override bool RewriteApplyAsJoin => this.rewriteApplyAsJoin;

        /// <summary>
        ///     SQL Server has no boolean type to return; a condition used as a value is a <c>bit</c>, which is what
        ///     the reader gets when it asks for a <see cref="bool"/>. A bare <c>1</c> would be an int.
        /// </summary>
        protected override string GetTrueLiteral() => "cast(1 as bit)";

        /// <summary>The counterpart of <see cref="GetTrueLiteral"/>.</summary>
        protected override string GetFalseLiteral() => "cast(0 as bit)";

        // SQL Server has no tick date part. A tick is 100 nanoseconds, so ticks are written with parts SQL Server does
        // have. The date operand is cast to datetime2 because DATEADD refuses nanoseconds on a datetime, which is what a
        // DateTime parameter is sent as. An operand that appears more than once in the output is translated once per
        // occurrence, the same rule TranslateStringFunction follows, so every placeholder stays in position.

        private const string TicksPerDay = "864000000000";
        private const string TicksPerSecond = "10000000";

        /// <summary>
        ///     <c>DATEADD</c> takes an int, and ticks outrun an int within two seconds, so a tick count is split into
        ///     days, seconds and nanoseconds, each of which fits.
        /// </summary>
        protected override void TranslateDateAdd(SqlDateAddExpression node)
        {
            if (node.DatePart != SqlDatePart.Tick)
            {
                base.TranslateDateAdd(node);
                return;
            }

            this.Append("DATEADD(NANOSECOND, CAST((");
            this.TranslateExpression(node.Interval);
            this.Append($") % {TicksPerSecond} * 100 AS int), DATEADD(SECOND, CAST((");
            this.TranslateExpression(node.Interval);
            this.Append($") % {TicksPerDay} / {TicksPerSecond} AS int), DATEADD(DAY, CAST((");
            this.TranslateExpression(node.Interval);
            this.Append($") / {TicksPerDay} AS int), CAST(");
            this.TranslateExpression(node.DateExpression);
            this.Append(" AS datetime2(7)))))");
        }

        /// <summary>
        ///     The ticks between two dates: whole microseconds (<c>DATEDIFF_BIG</c> counts boundaries, so this is exact),
        ///     times ten, plus the difference of the sub-microsecond parts. Nanoseconds alone would overflow a bigint
        ///     after 292 years.
        /// </summary>
        protected override void TranslateDateSubtract(SqlDateSubtractExpression node)
        {
            if (node.DatePart != SqlDatePart.Tick)
            {
                base.TranslateDateSubtract(node);
                return;
            }

            this.Append("(DATEDIFF_BIG(MICROSECOND, CAST(");
            this.TranslateExpression(node.StartDate);
            this.Append(" AS datetime2(7)), CAST(");
            this.TranslateExpression(node.EndDate);
            this.Append(" AS datetime2(7))) * 10 + (DATEPART(NANOSECOND, CAST(");
            this.TranslateExpression(node.EndDate);
            this.Append(" AS datetime2(7))) % 1000 - DATEPART(NANOSECOND, CAST(");
            this.TranslateExpression(node.StartDate);
            this.Append(" AS datetime2(7))) % 1000) / 100)");
        }

        /// <summary>The ticks since 0001-01-01, which is what <see cref="DateTime.Ticks"/> counts.</summary>
        protected override void TranslateDatePart(SqlDatePartExpression node)
        {
            if (node.DatePart != SqlDatePart.Tick)
            {
                base.TranslateDatePart(node);
                return;
            }

            this.Append("(DATEDIFF_BIG(MICROSECOND, CAST('00010101' AS datetime2(7)), CAST(");
            this.TranslateExpression(node.DateExpression);
            this.Append(" AS datetime2(7))) * 10 + DATEPART(NANOSECOND, CAST(");
            this.TranslateExpression(node.DateExpression);
            this.Append(" AS datetime2(7))) % 1000 / 100)");
        }

        /// <summary>
        ///     SQL Server runs <c>ROWS</c> with any bound, but <c>RANGE</c> only with UNBOUNDED and CURRENT ROW. It rejects
        ///     <c>RANGE 3 PRECEDING</c> at run time with a message that does not name the cause, so it is refused here.
        /// </summary>
        protected override void TranslateWindowFrame(Atis.Orm.Functions.SqlWindowFrame frame)
        {
            if (frame.Mode == Atis.Orm.Functions.SqlWindowFrameMode.Range
                && (frame.StartOffset.HasValue || frame.EndOffset.HasValue))
                throw new NotSupportedException(
                    "SQL Server does not support a row count in a RANGE frame (RANGE n PRECEDING / n FOLLOWING). " +
                    "Use ROWS, or RANGE with UNBOUNDED PRECEDING, UNBOUNDED FOLLOWING and CURRENT ROW only.");
            base.TranslateWindowFrame(frame);
        }

        /// <summary>Writes <c> WITHIN GROUP (ORDER BY a ASC, b DESC)</c> for the ordering of a string aggregate.</summary>
        private void TranslateWithinGroup(SqlExpression ordering)
        {
            var orderBy = ordering as SqlOrderByClauseExpression
                ?? throw new InvalidOperationException("The ordering of a string aggregate must be an ORDER BY clause.");
            this.Append(" WITHIN GROUP (ORDER BY ");
            for (var i = 0; i < orderBy.OrderByColumns.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                this.TranslateExpression(orderBy.OrderByColumns[i].ColumnExpression);
                this.Append(orderBy.OrderByColumns[i].Direction == SortDirection.Ascending ? " ASC" : " DESC");
            }
            this.Append(")");
        }

        /// <inheritdoc />
        protected override void TranslateStringFunction(SqlStringFunctionExpression node)
        {
            // Translate children strictly in the order they appear in the output. Each parameter marker
            // is therefore emitted once per textual occurrence, in position: the invariant that works for
            // named (@pN) and positional ("?") dialects alike. When an operand appears twice in the
            // output (e.g. SUBSTRING's LEN(s)), it is translated twice on purpose - one marker per slot.
            void Str() => this.TranslateExpression(node.StringExpression);
            void Arg(int i) => this.TranslateExpression(node.Arguments[i]);
            var argCount = node.Arguments?.Count ?? 0;

            switch (node.StringFunction)
            {
                case SqlStringFunction.Concat:
                    this.Append("CONCAT(");
                    Str();
                    for (var i = 0; i < argCount; i++)
                    {
                        this.Append(", ");
                        Arg(i);
                    }
                    this.Append(")");
                    break;
                case SqlStringFunction.Join:
                    // args[0] = separator, string expression = the value collection (comma-separated).
                    // The values operand is a list position: a captured collection expands into one
                    // placeholder per element. An empty collection emits two NULLs: CONCAT_WS ignores NULLs
                    // (so the result is an empty string, matching string.Join over an empty sequence) and it
                    // also satisfies CONCAT_WS's minimum of two value arguments.
                    this.Append("CONCAT_WS(");
                    Arg(0);
                    this.Append(", ");
                    this.TranslateValueList(node.StringExpression, emptyListTemplate: "NULL, NULL");
                    this.Append(")");
                    break;
                case SqlStringFunction.JoinAggregate:
                    // string expression = the aggregated value, args[0] = separator, args[1] = optional ordering
                    // (from string.Join(sep, g.OrderBy(...).Select(...))) written as WITHIN GROUP (ORDER BY ...).
                    this.Append("STRING_AGG(");
                    Str();
                    this.Append(", ");
                    Arg(0);
                    this.Append(")");
                    if (argCount > 1)
                        this.TranslateWithinGroup(node.Arguments[1]);
                    break;
                case SqlStringFunction.ConcatAggregate:
                    this.Append("STRING_AGG(");
                    Str();
                    this.Append(", '')");
                    if (argCount > 0)
                        this.TranslateWithinGroup(node.Arguments[0]);
                    break;
                case SqlStringFunction.ToUpper:
                    this.Append("UPPER(");
                    Str();
                    this.Append(")");
                    break;
                case SqlStringFunction.ToLower:
                    this.Append("LOWER(");
                    Str();
                    this.Append(")");
                    break;
                case SqlStringFunction.Trim:
                    this.Append("TRIM(");
                    Str();
                    this.Append(")");
                    break;
                case SqlStringFunction.TrimStart:
                    this.Append("LTRIM(");
                    Str();
                    this.Append(")");
                    break;
                case SqlStringFunction.TrimEnd:
                    this.Append("RTRIM(");
                    Str();
                    this.Append(")");
                    break;
                case SqlStringFunction.Replace:
                    this.Append("REPLACE(");
                    Str();
                    this.Append(", ");
                    Arg(0);
                    this.Append(", ");
                    Arg(1);
                    this.Append(")");
                    break;
                case SqlStringFunction.CharLength:
                    this.Append("LEN(");
                    Str();
                    this.Append(")");
                    break;
                case SqlStringFunction.SubString:
                    // .NET Substring is 0-based; T-SQL SUBSTRING is 1-based and requires a length.
                    this.Append("SUBSTRING(");
                    Str();
                    this.Append(", (");
                    Arg(0);
                    if (argCount >= 2)
                    {
                        this.Append(") + 1, ");
                        Arg(1);
                        this.Append(")");
                    }
                    else
                    {
                        this.Append(") + 1, LEN(");
                        Str();
                        this.Append("))");
                    }
                    break;
                case SqlStringFunction.CharIndex:
                    // .NET IndexOf(x): 0-based, returns -1 when not found.
                    // T-SQL CHARINDEX(substring, string): 1-based (operands reversed), returns 0 when not found.
                    this.Append("CHARINDEX(");
                    Arg(0);
                    this.Append(", ");
                    Str();
                    this.Append(") - 1");
                    break;
                default:
                    throw new NotSupportedException($"String function '{node.StringFunction}' is not supported by the SQL Server translator.");
            }
        }
    }
}
