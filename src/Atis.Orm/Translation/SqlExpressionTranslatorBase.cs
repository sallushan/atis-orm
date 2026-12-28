using Atis.SqlExpressionEngine;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using Atis.Orm.Abstractions;
using Atis.Orm.Functions;
using Atis.Orm.Querying;
namespace Atis.Orm.Translation
{
    /// <summary>
    ///     <para>
    ///         Abstract base class for translating SQL expressions to SQL strings.
    ///     </para>
    ///     <para>
    ///         This class provides the core translation logic and can be extended
    ///         to support database-specific SQL syntax.
    ///     </para>
    ///     <para>
    ///         Translation builds an ordered list of <see cref="ICommandFragment"/> (see the
    ///         <c>Translate*</c> methods, which return <c>void</c>). Literal text goes through
    ///         <see cref="Append(string)"/>; parameter placeholders are recorded as markers via
    ///         <see cref="EmitParameter"/>, and that marker bookkeeping is owned by the base and cannot
    ///         be altered by derived translators.
    ///     </para>
    ///     <para>
    ///         A fragment whose rendering depends on the values bound at execution time is built by
    ///         capturing its children with <see cref="BeginCapture"/> / <see cref="EndCapture"/> (or the
    ///         <see cref="TranslateFragments"/> shorthand) and handing them to the fragment's own
    ///         constructor, then <see cref="AppendFragment"/>. The capture API knows nothing about
    ///         individual fragment types, so a provider adds one without touching this class.
    ///     </para>
    ///     <para>
    ///         <b>Not thread-safe, and not shareable.</b> <see cref="Translate"/> accumulates state on
    ///         the instance — the parameter list, the fragment buffers, the alias cache, the nesting
    ///         depth — and resets it at the start of each call. Two translations running at once on one
    ///         instance corrupt each other. It is therefore registered <c>Scoped</c>, matching its only
    ///         consumer (<c>IQueryTranslator</c>) and the rest of that chain; registering it as a
    ///         singleton reintroduces the hazard.
    ///     </para>
    /// </summary>
    public class SqlExpressionTranslatorBase : ISqlExpressionTranslator
    {
        /// <summary>
        ///     <para>
        ///         Gets the collection of query parameters generated during translation.
        ///     </para>
        /// </summary>
        protected List<IQueryParameter> Parameters { get; } = new List<IQueryParameter>();

        /// <summary>
        ///     One level of output being collected: the fragments completed so far and the literal text
        ///     accumulated since the last one. A capture pushes a frame, so a nested capture never disturbs
        ///     the text its caller had half-written.
        /// </summary>
        private sealed class CaptureFrame
        {
            public readonly List<ICommandFragment> Fragments = new List<ICommandFragment>();
            public readonly StringBuilder PendingText = new StringBuilder();
        }

        // Never empty between Translate() calls: the bottom frame is the statement itself.
        private readonly Stack<CaptureFrame> captureFrames = new Stack<CaptureFrame>();
        private Dictionary<Guid, string> aliasCache;
        private int depth;
        // When set, the next derived-table / union query emits without its outer parentheses.
        // Replaces the old string-based RemoveOuterParentheses post-processing (union/update/delete).
        private bool suppressDerivedTableParens;
        // Depth of optional terms currently being translated - see TranslateOptionalPredicate, which rejects
        // anything past the first. Note this is NOT a limit on capture nesting: a null switch inside an
        // optional term's predicate is the ordinary shape and must keep working.
        private int openOptionalPredicates;
        // Guards the public entry point against re-entry - see Translate.
        private bool isTranslating;

        private readonly ISqlNaming naming;
        private ApplyJoinRewriter applyJoinRewriter;

        /// <summary>
        ///     <para>
        ///         Whether a correlated <c>OUTER APPLY</c> / <c>CROSS APPLY</c> is written as a join instead
        ///         (see <see cref="ApplyJoinRewriter"/>). <c>false</c> by default: the rewrite changes the
        ///         shape of the SQL the LINQ asked for, so a provider turns it on only when its user opted in.
        ///     </para>
        ///     <para>
        ///         It changes the SQL of the same query, so a provider that makes it configurable must also
        ///         separate its service providers by the setting - compiled queries are cached process-wide.
        ///     </para>
        /// </summary>
        protected virtual bool RewriteApplyAsJoin => false;

        /// <summary>Constructs a translator that spells names the default way (see <see cref="SqlNaming"/>).</summary>
        public SqlExpressionTranslatorBase()
            : this(null)
        {
        }

        /// <summary>Constructs a translator that spells table and column names through <paramref name="naming"/>.</summary>
        /// <param name="naming">The provider's naming. <c>null</c> means the default <see cref="SqlNaming"/>.</param>
        public SqlExpressionTranslatorBase(ISqlNaming naming)
        {
            this.naming = naming ?? new SqlNaming();
        }

        /// <summary>
        ///     <para>
        ///         Translates a SQL expression tree to a SQL string with parameters.
        ///     </para>
        ///     <para>
        ///         The entry point for a whole statement, and <b>only</b> that: it discards all per-statement
        ///         state before it starts. To translate a child node from inside a <c>Translate*</c> method,
        ///         call <see cref="TranslateExpression"/> - or <see cref="TranslateFragments"/> to capture it -
        ///         never this method. Re-entering it is refused rather than allowed to half-work.
        ///     </para>
        /// </summary>
        /// <param name="sqlExpression">The SQL expression to translate.</param>
        /// <returns>A <see cref="SqlTranslationResult"/> containing the SQL string and parameters.</returns>
        public SqlTranslationResult Translate(SqlExpression sqlExpression)
        {
            // Re-entry would clear the parameter list, the alias cache and the fragment buffers of the
            // translation already in progress. The damage is silent - aliases renumber, parameters vanish from
            // the plan, and the statement still renders - so it is refused outright, with a message naming the
            // method that was actually meant.
            if (this.isTranslating)
                throw new InvalidOperationException(
                    $"{nameof(Translate)} was called while a translation was already in progress. It is the " +
                    $"entry point for a complete statement and resets all per-statement state, so calling it " +
                    $"from inside a Translate* method would discard the translation in progress. Use " +
                    $"{nameof(TranslateExpression)} to translate a child node, or {nameof(TranslateFragments)} " +
                    $"to capture one into its own fragment list.");

            this.isTranslating = true;
            try
            {
                return this.TranslateCore(sqlExpression);
            }
            finally
            {
                this.isTranslating = false;
            }
        }

        private SqlTranslationResult TranslateCore(SqlExpression sqlExpression)
        {
            this.Parameters.Clear();
            this.aliasCache = new Dictionary<Guid, string>();
            this.depth = 0;
            this.suppressDerivedTableParens = false;
            this.openOptionalPredicates = 0;
            // A fresh frame stack, so an exception mid-translation cannot leave a half-open capture behind
            // and corrupt the next call. The bottom frame collects the statement itself.
            this.captureFrames.Clear();
            this.captureFrames.Push(new CaptureFrame());

            this.TranslateExpression(sqlExpression);

            if (this.captureFrames.Count != 1)
                throw new InvalidOperationException(
                    $"{this.captureFrames.Count - 1} capture(s) were opened and never closed. Every " +
                    $"{nameof(BeginCapture)} needs a matching {nameof(EndCapture)}.");

            // The frame is handed over whole and replaced on the next call, so the returned list is never
            // touched by a later translation.
            var fragments = this.CloseFrame();

            // Only the top level is inspected: a composite fragment reports its children's requirement
            // itself (see ICommandFragment.RequirePerExecutionRendering).
            var requirePerExecutionRendering = fragments.Any(x => x.RequirePerExecutionRendering);

            // Parameters gets no such treatment: it is one list, created with this translator and cleared at
            // the top of this method. Handing out the live reference means a compiled query keeps pointing at
            // it for the life of its cache entry, and the next translation of anything rewrites its parameter
            // plan underneath it — so it is copied. This translator is registered as a singleton, which makes
            // the aliasing process-wide.
            return new SqlTranslationResult(this.Parameters.ToArray(), fragments, requirePerExecutionRendering);
        }

        #region Output helpers

        /// <summary>
        ///     Appends literal SQL text to the output. Consecutive appends coalesce into a single
        ///     <see cref="TextCommandFragment"/>, which is sealed as soon as a fragment is added beside it.
        /// </summary>
        protected void Append(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            this.captureFrames.Peek().PendingText.Append(text);
        }

        /// <summary>Appends a single literal SQL character to the output.</summary>
        protected void Append(char c) => this.captureFrames.Peek().PendingText.Append(c);

        /// <summary>
        ///     <para>
        ///         Seals the literal text written so far and records <paramref name="fragment"/> at this exact
        ///         point in the output.
        ///     </para>
        ///     <para>
        ///         Any <see cref="ICommandFragment"/> is accepted, including a provider's own type - this
        ///         method is what makes the translator a factory for fragments rather than a fixed menu of
        ///         them.
        ///     </para>
        /// </summary>
        protected void AppendFragment(ICommandFragment fragment)
        {
            if (fragment is null)
                throw new ArgumentNullException(nameof(fragment));

            var frame = this.captureFrames.Peek();
            FlushPendingText(frame);
            frame.Fragments.Add(fragment);
        }

        /// <summary>
        ///     <para>
        ///         Starts collecting output separately, so it can be handed to a composite fragment's
        ///         constructor instead of going straight into the statement. Everything written until the
        ///         matching <see cref="EndCapture"/> is collected.
        ///     </para>
        ///     <para>
        ///         Captures nest. That is not a corner case: a null switch sits inside an optional term's
        ///         predicate for every <c>WhereBuilder.Equal</c> over a nullable value, which is the ordinary
        ///         shape of the whole feature.
        ///     </para>
        /// </summary>
        protected void BeginCapture()
        {
            this.captureFrames.Push(new CaptureFrame());
        }

        /// <summary>
        ///     Closes the capture opened by the matching <see cref="BeginCapture"/> and returns everything
        ///     written inside it, with any trailing literal text sealed into a final fragment.
        /// </summary>
        protected IReadOnlyList<ICommandFragment> EndCapture()
        {
            if (this.captureFrames.Count <= 1)
                throw new InvalidOperationException($"{nameof(EndCapture)} was called without a matching {nameof(BeginCapture)}.");

            return this.CloseFrame();
        }

        /// <summary>
        ///     Shorthand for a capture around a single child translation: the common case when building a
        ///     composite fragment's branch.
        /// </summary>
        /// <param name="node">The expression to translate into the capture.</param>
        /// <param name="visitMethod">
        ///     How to translate it - defaults to <see cref="TranslateExpression"/>. Pass
        ///     <see cref="TranslateAsLogicalExpression"/> / <see cref="TranslateAsNonLogicalExpression"/> when
        ///     the position demands one of those forms.
        /// </param>
        protected IReadOnlyList<ICommandFragment> TranslateFragments(SqlExpression node, Action<SqlExpression> visitMethod = null)
        {
            this.BeginCapture();
            (visitMethod ?? this.TranslateExpression)(node);
            return this.EndCapture();
        }

        // Pops the innermost frame and returns its fragments, sealing whatever text it ended with.
        private IReadOnlyList<ICommandFragment> CloseFrame()
        {
            var frame = this.captureFrames.Pop();
            FlushPendingText(frame);
            return frame.Fragments;
        }

        private static void FlushPendingText(CaptureFrame frame)
        {
            if (frame.PendingText.Length == 0)
                return;

            frame.Fragments.Add(new TextCommandFragment(frame.PendingText.ToString()));
            frame.PendingText.Clear();
        }

        #endregion

        #region Parameter and Alias Helpers

        /// <summary>
        ///     <para>
        ///         Creates a query parameter and adds it to the parameters collection.
        ///     </para>
        ///     <para>
        ///         Override this method to provide a custom <see cref="IQueryParameter"/> implementation.
        ///     </para>
        ///     <para>
        ///         The placeholder name is not decided here: it is assigned when the fragments are rendered,
        ///         by <see cref="IDbParameterNameGenerator"/> (see <see cref="ICommandRenderer"/>), so a
        ///         dialect can name positionally (<c>?</c>) or by index without the translator knowing.
        ///     </para>
        /// </summary>
        /// <param name="value">The parameter value.</param>
        /// <param name="isLiteral">Whether this is a literal value.</param>
        /// <param name="sourceExpression">The source SQL expression.</param>
        /// <returns>The created query parameter.</returns>
        protected virtual IQueryParameter CreateQueryParameter(object value, bool isLiteral, SqlExpression sourceExpression)
        {
            // Non-literal parameters carry the source variable's identity so their value can be rebound by
            // lookup (not by traversal position) on a cache hit. Literals keep InitialValue and need none.
            var source = sourceExpression as SqlParameterExpression;
            return new QueryParameter(value, isLiteral, sourceExpression, source?.Identity, source?.ContextKey);
        }

        /// <summary>
        ///     <para>
        ///         Emits a parameter placeholder: records the query parameter and writes the parameter marker
        ///         at the current output position. The marker's name is assigned later, at render time.
        ///     </para>
        ///     <para>
        ///         Marker recording is owned here and is intentionally non-virtual so derived translators
        ///         cannot bypass or corrupt it. Providers customize the parameter object via
        ///         <see cref="CreateQueryParameter"/>.
        ///     </para>
        /// </summary>
        /// <param name="value">The parameter value.</param>
        /// <param name="isLiteral">Whether this is a literal value.</param>
        /// <param name="source">The source SQL expression (literal or parameter node).</param>
        /// <param name="isExpandable">
        ///     Whether this position accepts a comma-separated list, so a collection value expands into one
        ///     placeholder per element at execution time. Set only by <see cref="TranslateValueList"/>.
        /// </param>
        /// <param name="emptyListTemplate">
        ///     Self-contained SQL emitted in place of the value list when an expandable collection is empty
        ///     (no parameter is bound).
        /// </param>
        /// <param name="valueDelimiter">
        ///     Set when the value is one delimited string standing for the whole list, so the renderer splits
        ///     it before expanding. Read from the expression, never from the value.
        /// </param>
        /// <returns>
        ///     The parameter that was recorded, for the callers that need to refer to it again - a repeated
        ///     term names it as the collection it repeats over.
        /// </returns>
        protected IQueryParameter EmitParameter(object value, bool isLiteral, SqlExpression source, bool isExpandable = false, string emptyListTemplate = null, string valueDelimiter = null)
        {
            var queryParameter = this.CreateQueryParameter(value, isLiteral, source);
            this.Parameters.Add(queryParameter);
            this.AppendFragment(isExpandable
                ? (ICommandFragment)new ExpandableParameterCommandFragment(queryParameter, emptyListTemplate, valueDelimiter)
                : new ParameterCommandFragment(queryParameter));
            return queryParameter;
        }

        /// <summary>
        ///     <para>
        ///         Reads a node that carries a value - a captured variable or an inline constant - as the pair
        ///         the parameter machinery needs. Returns <c>false</c> for anything else, leaving the caller to
        ///         raise the error that fits its position.
        ///     </para>
        /// </summary>
        protected static bool TryReadValueNode(SqlExpression node, out object value, out bool isLiteral)
        {
            if (node is SqlParameterExpression parameter)
            {
                value = parameter.Value;
                isLiteral = false;
                return true;
            }

            if (node is SqlLiteralExpression literal)
            {
                value = literal.LiteralValue;
                isLiteral = true;
                return true;
            }

            value = null;
            isLiteral = false;
            return false;
        }

        /// <summary>
        ///     <para>
        ///         Translates <paramref name="node"/> at a position where the SQL accepts a comma-separated
        ///         list of values (an <c>IN</c> list, a <c>CONCAT_WS</c> value operand, ...).
        ///     </para>
        ///     <para>
        ///         A parameter here is emitted as a single expandable marker, which the renderer turns into
        ///         <c>@p0_1, @p0_2, ...</c> using the collection's length at execution time. Expansion is
        ///         opted into by the <em>position</em>, never inferred from the value: <c>byte[]</c> is a
        ///         collection too, and a blob compared with <c>=</c> never reaches here, so it stays one
        ///         parameter. Reading the value instead would settle the placeholder count from whatever the
        ///         collection happened to hold when the query was first compiled - including <c>null</c>,
        ///         which then breaks every later execution that does supply values.
        ///     </para>
        ///     <para>
        ///         A collection expression is an inline array, whose length is fixed by the expression itself.
        ///         Its elements are translated in place and each keeps its own nature: a constant stays a
        ///         literal, a captured variable stays a parameter that rebinds on a cache hit.
        ///     </para>
        /// </summary>
        /// <param name="node">The expression occupying the list position.</param>
        /// <param name="emptyListTemplate">
        ///     Self-contained SQL to emit when the list turns out to be empty (no parameter is bound).
        /// </param>
        protected void TranslateValueList(SqlExpression node, string emptyListTemplate)
        {
            if (node is SqlCollectionExpression collection)
            {
                var first = true;
                foreach (var element in collection.SqlExpressions)
                {
                    if (!first)
                        this.Append(", ");
                    first = false;
                    this.TranslateExpression(element);
                }
                // Backstop. An empty inline list is rejected at conversion, where the offending query can be
                // named; if one reaches here from some other producer, emit valid SQL rather than `IN ()`.
                if (first)
                    this.Append(emptyListTemplate ?? "NULL");
            }
            else if (node is SqlDelimitedValuesExpression delimited)
            {
                // One value that stands for many. It is emitted as a single expandable marker like any other
                // collection; the renderer splits the string first, so the SQL is the same either way.
                if (!TryReadValueNode(delimited.Values, out var delimitedValue, out var delimitedIsLiteral))
                    throw new InvalidOperationException(
                        $"A delimited value list needs a value - a captured variable or a constant string - " +
                        $"but it translated to '{delimited.Values.GetType().Name}'.");

                this.EmitParameter(delimitedValue, delimitedIsLiteral, source: delimited.Values, isExpandable: true, emptyListTemplate: emptyListTemplate, valueDelimiter: delimited.Delimiter);
            }
            else if (node is SqlParameterExpression parameter)
            {
                this.EmitParameter(parameter.Value, isLiteral: false, source: parameter, isExpandable: true, emptyListTemplate: emptyListTemplate);
            }
            else
            {
                this.TranslateExpression(node);
            }
        }

        /// <summary>
        ///     <para>
        ///         Gets or creates a simplified alias for a data source GUID.
        ///     </para>
        /// </summary>
        /// <param name="aliasGuid">The GUID of the data source.</param>
        /// <param name="prefix">Optional prefix for the alias (default is "t").</param>
        /// <returns>A simplified alias like "t1", "t2", etc.</returns>
        protected virtual string GetAlias(Guid aliasGuid, string prefix = null)
        {
            if (!this.aliasCache.TryGetValue(aliasGuid, out var alias))
            {
                alias = $"{prefix ?? "t"}{this.aliasCache.Count + 1}";
                this.aliasCache.Add(aliasGuid, alias);
            }
            return alias;
        }

        // Reads and clears the one-shot "emit next query without outer parentheses" flag.
        private bool ConsumeSuppressParens()
        {
            var value = this.suppressDerivedTableParens;
            this.suppressDerivedTableParens = false;
            return value;
        }

        #endregion

        #region Main Dispatch

        /// <summary>
        ///     <para>
        ///         Main dispatch method that routes to the appropriate translation method based on expression type.
        ///     </para>
        /// </summary>
        /// <param name="node">The SQL expression to translate.</param>
        protected virtual void TranslateExpression(SqlExpression node)
        {
            if (node == null)
                return;

            // Every recursion routes through here, so incrementing on entry gives each node its
            // query-nesting depth: the root query is reached at depth 1, every subquery at depth >= 2.
            // TranslateDerivedTable/TranslateUnionQuery use this to wrap subqueries in parentheses
            // while emitting the outermost query as a bare statement (a parenthesized top-level
            // query expression is invalid T-SQL once it carries an ORDER BY).
            this.depth++;
            try
            {
                this.DispatchExpression(node);
            }
            finally
            {
                this.depth--;
            }
        }

        /// <summary>
        ///     <para>
        ///         Routes to the appropriate translation method based on expression type.
        ///     </para>
        /// </summary>
        /// <param name="node">The SQL expression to translate.</param>
        protected virtual void DispatchExpression(SqlExpression node)
        {
            if (node is SqlLiteralExpression literal)
                this.TranslateLiteral(literal);
            else if (node is SqlParameterExpression parameter)
                this.TranslateParameter(parameter);
            else if (node is SqlBinaryExpression binary)
                this.TranslateBinary(binary);
            else if (node is SqlDataSourceColumnExpression column)
                this.TranslateDataSourceColumn(column);
            else if (node is SqlTableExpression table)
                this.TranslateTable(table);
            else if (node is SqlDerivedTableExpression derivedTable)
                this.TranslateDerivedTable(derivedTable);
            else if (node is SqlAliasedFromSourceExpression aliasedFromSource)
                this.TranslateAliasedFromSource(aliasedFromSource);
            else if (node is SqlAliasedJoinSourceExpression aliasedJoinSource)
                this.TranslateAliasedJoinSource(aliasedJoinSource);
            else if (node is SqlAliasedCteSourceExpression aliasedCteSource)
                this.TranslateAliasedCteSource(aliasedCteSource);
            else if (node is SqlCteReferenceExpression cteReference)
                this.TranslateCteReference(cteReference);
            else if (node is SqlAliasExpression alias)
                this.TranslateAlias(alias);
            else if (node is SqlTemplateFunctionExpression templateFunction)
                this.TranslateTemplateFunction(templateFunction);
            else if (node is SqlWindowFunctionExpression windowFunction)
                this.TranslateWindowFunction(windowFunction);
            else if (node is SqlOverClauseExpression overClause)
                this.TranslateOverClause(overClause);
            else if (node is SqlAggregateFunctionExpression aggregateFunction)
                this.TranslateAggregateFunction(aggregateFunction);
            else if (node is SqlMathFunctionExpression mathFunction)
                this.TranslateMathFunction(mathFunction);
            else if (node is SqlNewDateTimeExpression newDateTime)
                this.TranslateNewDateTime(newDateTime);
            else if (node is SqlFunctionExpression functionCall)
                this.TranslateFunctionCall(functionCall);
            else if (node is SqlExistsExpression exists)
                this.TranslateExists(exists);
            else if (node is SqlConditionalExpression conditional)
                this.TranslateConditional(conditional);
            else if (node is SqlNotExpression not)
                this.TranslateNot(not);
            else if (node is SqlNegateExpression negate)
                this.TranslateNegate(negate);
            else if (node is SqlInValuesExpression inValues)
                this.TranslateInValues(inValues);
            else if (node is SqlDelimitedValuesExpression delimitedValues)
                this.TranslateDelimitedValues(delimitedValues);
            else if (node is SqlOptionalPredicateExpression optionalPredicate)
                this.TranslateOptionalPredicate(optionalPredicate);
            else if (node is SqlLikeExpression like)
                this.TranslateLike(like);
            else if (node is SqlLikeAnyExpression likeAny)
                this.TranslateLikeAny(likeAny);
            else if (node is SqlCastExpression cast)
                this.TranslateCast(cast);
            else if (node is SqlDateAddExpression dateAdd)
                this.TranslateDateAdd(dateAdd);
            else if (node is SqlDatePartExpression datePart)
                this.TranslateDatePart(datePart);
            else if (node is SqlDateSubtractExpression dateSubtract)
                this.TranslateDateSubtract(dateSubtract);
            else if (node is SqlStringFunctionExpression stringFunction)
                this.TranslateStringFunction(stringFunction);
            else if (node is SqlCollectionExpression collection)
                this.TranslateCollection(collection);
            else if (node is SqlUnionQueryExpression unionQuery)
                this.TranslateUnionQuery(unionQuery);
            else if (node is SqlStandaloneSelectExpression standaloneSelect)
                this.TranslateStandaloneSelect(standaloneSelect);
            else if (node is SqlUpdateExpression update)
                this.TranslateUpdate(update);
            else if (node is SqlInsertExpression insert)
                this.TranslateInsert(insert);
            else if (node is SqlDeleteExpression delete)
                this.TranslateDelete(delete);
            else if (node is SqlInsertIntoExpression insertInto)
                this.TranslateInsertInto(insertInto);
            else if (node is SqlNewGuidExpression newGuid)
                this.TranslateNewGuid(newGuid);
            else if (node is SqlFragmentExpression fragment)
                this.TranslateFragment(fragment);
            else if (node is SqlQueryableExpression queryable)
                this.TranslateQueryable(queryable);
            else if (node is SqlOutputColumnExpression outputColumn)
                this.TranslateOutputColumn(outputColumn);
            else
                this.TranslateUnknown(node);
        }

        /// <summary>
        ///     <para>
        ///         Handles unknown or unsupported expression types.
        ///     </para>
        ///     <para>
        ///         Override this method to provide custom handling for additional expression types.
        ///     </para>
        /// </summary>
        /// <param name="node">The unknown SQL expression.</param>
        protected virtual void TranslateUnknown(SqlExpression node)
        {
            throw new NotSupportedException($"SQL expression type '{node?.GetType().Name}' is not supported.");
        }

        #endregion

        #region Literal and Parameter Translation

        /// <summary>
        ///     <para>
        ///         Translates a literal expression to a parameter placeholder.
        ///     </para>
        /// </summary>
        protected virtual void TranslateLiteral(SqlLiteralExpression node)
        {
            this.EmitParameter(node.LiteralValue, isLiteral: true, node);
        }

        /// <summary>
        ///     <para>
        ///         Translates a parameter expression to a parameter placeholder.
        ///     </para>
        /// </summary>
        protected virtual void TranslateParameter(SqlParameterExpression node)
        {
            this.EmitParameter(node.Value, isLiteral: false, node);
        }

        #endregion

        #region Binary Expression Translation

        /// <summary>
        ///     <para>
        ///         Translates a binary expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateBinary(SqlBinaryExpression node)
        {
            if (node.NodeType == SqlExpressionType.Coalesce)
            {
                this.TranslateCoalesce(node.Left, node.Right);
                return;
            }

            if (node.NodeType == SqlExpressionType.NullSafeEqual || node.NodeType == SqlExpressionType.NullSafeNotEqual)
            {
                this.TranslateNullSafeComparison(node.Left, node.Right, isEqual: node.NodeType == SqlExpressionType.NullSafeEqual);
                return;
            }

            if (node.NodeType == SqlExpressionType.Equal || node.NodeType == SqlExpressionType.NotEqual)
            {
                var isEqual = node.NodeType == SqlExpressionType.Equal;

                // A null written into the query (`x.Col == null`) is frozen by design: the tree itself says
                // null, so no execution can make it say otherwise, and folding it is safe forever.
                if (this.IsNullLiteral(node.Right))
                {
                    this.TranslateNullTest(node.Left, isEqual);
                    return;
                }
                if (this.IsNullLiteral(node.Left))
                {
                    this.TranslateNullTest(node.Right, isEqual);
                    return;
                }

                // A null that arrived in a *value* is not frozen: this compiled query is cached by expression
                // shape and re-executed with whatever the caller supplies next, so the choice between
                // `col = @p` and `col IS NULL` belongs to each execution, not to this translation. Emit both.
                if (node.Right is SqlParameterExpression rightParameter && rightParameter.CanBeNull)
                {
                    this.TranslateNullSwitch(node.Left, rightParameter, isEqual);
                    return;
                }
                if (node.Left is SqlParameterExpression leftParameter && leftParameter.CanBeNull)
                {
                    this.TranslateNullSwitch(node.Right, leftParameter, isEqual);
                    return;
                }
            }

            var op = this.GetBinaryOperator(node.NodeType);
            this.Append("(");
            if (node.NodeType == SqlExpressionType.AndAlso || node.NodeType == SqlExpressionType.OrElse)
            {
                this.TranslateAsLogicalExpression(node.Left);
                this.Append($" {op} ");
                this.TranslateAsLogicalExpression(node.Right);
            }
            else
            {
                this.TranslateAsNonLogicalExpression(node.Left);
                this.Append($" {op} ");
                this.TranslateAsNonLogicalExpression(node.Right);
            }
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates an equality where two NULLs also count as equal
        ///         (<see cref="SqlExpressionType.NullSafeEqual"/>).
        ///     </para>
        ///     <para>
        ///         Writes <c>((left = right) OR ((left IS NULL) AND (right IS NULL)))</c>, which every database
        ///         understands. Override it for a shorter spelling the database has, e.g. <c>left IS NOT DISTINCT FROM
        ///         right</c> (PostgreSQL, SQL Server 2022) or <c>left &lt;=&gt; right</c> (MySQL).
        ///     </para>
        /// </summary>
        protected virtual void TranslateNullSafeEqual(SqlExpression left, SqlExpression right)
        {
            this.Append("((");
            this.TranslateAsNonLogicalExpression(left);
            this.Append(" = ");
            this.TranslateAsNonLogicalExpression(right);
            this.Append(") OR (");
            this.TranslateNullTest(left, isEqual: true);
            this.Append(" AND ");
            this.TranslateNullTest(right, isEqual: true);
            this.Append("))");
        }

        /// <summary>
        ///     <para>
        ///         Translates a not-equal where a NULL and a value differ and two NULLs do not
        ///         (<see cref="SqlExpressionType.NullSafeNotEqual"/>), when both sides can be NULL.
        ///     </para>
        ///     <para>
        ///         Writes <c>(((left &lt;&gt; right) OR (left IS NULL) OR (right IS NULL)) AND NOT ((left IS NULL) AND
        ///         (right IS NULL)))</c>, which is true or false, never NULL. Override it for a shorter spelling, e.g.
        ///         <c>left IS DISTINCT FROM right</c> (PostgreSQL, SQL Server 2022).
        ///     </para>
        /// </summary>
        protected virtual void TranslateNullSafeNotEqual(SqlExpression left, SqlExpression right)
        {
            this.Append("(((");
            this.TranslateAsNonLogicalExpression(left);
            this.Append(" <> ");
            this.TranslateAsNonLogicalExpression(right);
            this.Append(") OR ");
            this.TranslateNullTest(left, isEqual: true);
            this.Append(" OR ");
            this.TranslateNullTest(right, isEqual: true);
            this.Append(") AND NOT (");
            this.TranslateNullTest(left, isEqual: true);
            this.Append(" AND ");
            this.TranslateNullTest(right, isEqual: true);
            this.Append("))");
        }

        /// <summary>
        ///     <para>
        ///         Translates <see cref="SqlExpressionType.NullSafeEqual"/> / <see cref="SqlExpressionType.NullSafeNotEqual"/>,
        ///         writing no NULL test a side does not need:
        ///     </para>
        ///     <list type="bullet">
        ///         <item>a NULL literal side: <c>(x IS NULL)</c> / <c>(x IS NOT NULL)</c>;</item>
        ///         <item>a parameter that can be NULL: both spellings, picked per execution (as for <c>=</c>);</item>
        ///         <item>a side that is never NULL (a literal, a parameter of a non-nullable type): <c>(x = v)</c> /
        ///         <c>((x &lt;&gt; v) OR (x IS NULL))</c>;</item>
        ///         <item>otherwise <see cref="TranslateNullSafeEqual"/> / <see cref="TranslateNullSafeNotEqual"/>.</item>
        ///     </list>
        /// </summary>
        protected virtual void TranslateNullSafeComparison(SqlExpression left, SqlExpression right, bool isEqual)
        {
            if (this.IsNullLiteral(right))
            {
                this.TranslateNullTest(left, isEqual);
                return;
            }
            if (this.IsNullLiteral(left))
            {
                this.TranslateNullTest(right, isEqual);
                return;
            }
            if (right is SqlParameterExpression rightParameter && rightParameter.CanBeNull)
            {
                this.TranslateNullSwitch(left, rightParameter, isEqual, orOperandIsNull: !isEqual);
                return;
            }
            if (left is SqlParameterExpression leftParameter && leftParameter.CanBeNull)
            {
                this.TranslateNullSwitch(right, leftParameter, isEqual, orOperandIsNull: !isEqual);
                return;
            }

            var leftNeverNull = this.IsNeverNull(left);
            var rightNeverNull = this.IsNeverNull(right);
            if (isEqual)
            {
                if (leftNeverNull || rightNeverNull)
                    this.TranslatePlainComparison(left, "=", right);
                else
                    this.TranslateNullSafeEqual(left, right);
                return;
            }
            if (leftNeverNull && rightNeverNull)
                this.TranslatePlainComparison(left, "<>", right);
            else if (leftNeverNull || rightNeverNull)
            {
                this.Append("(");
                this.TranslatePlainComparison(left, "<>", right);
                this.Append(" OR ");
                this.TranslateNullTest(rightNeverNull ? left : right, isEqual: true);
                this.Append(")");
            }
            else
                this.TranslateNullSafeNotEqual(left, right);
        }

        /// <summary>
        ///     <para>
        ///         Whether a side of a comparison is surely not NULL on any execution: a literal that is not NULL, or
        ///         a parameter whose declared type cannot hold one.
        ///     </para>
        /// </summary>
        protected virtual bool IsNeverNull(SqlExpression node)
            => (node is SqlLiteralExpression literal && literal.LiteralValue != null) ||
               (node is SqlParameterExpression parameter && !parameter.CanBeNull);

        private void TranslatePlainComparison(SqlExpression left, string op, SqlExpression right)
        {
            this.Append("(");
            this.TranslateAsNonLogicalExpression(left);
            this.Append($" {op} ");
            this.TranslateAsNonLogicalExpression(right);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a COALESCE expression.
        ///     </para>
        ///     <para>
        ///         Override this method for database-specific syntax (e.g., ISNULL for SQL Server).
        ///     </para>
        /// </summary>
        protected virtual void TranslateCoalesce(SqlExpression left, SqlExpression right)
        {
            this.Append("COALESCE(");
            this.TranslateAsNonLogicalExpression(left);
            this.Append(", ");
            this.TranslateAsNonLogicalExpression(right);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Gets the SQL operator for a binary expression type.
        ///     </para>
        /// </summary>
        protected virtual string GetBinaryOperator(SqlExpressionType nodeType)
        {
            switch (nodeType)
            {
                case SqlExpressionType.Add: return "+";
                case SqlExpressionType.Subtract: return "-";
                case SqlExpressionType.Multiply: return "*";
                case SqlExpressionType.Divide: return "/";
                case SqlExpressionType.Modulus: return "%";
                case SqlExpressionType.Equal: return "=";
                case SqlExpressionType.NotEqual: return "<>";
                case SqlExpressionType.GreaterThan: return ">";
                case SqlExpressionType.GreaterThanOrEqual: return ">=";
                case SqlExpressionType.LessThan: return "<";
                case SqlExpressionType.LessThanOrEqual: return "<=";
                case SqlExpressionType.AndAlso: return "AND";
                case SqlExpressionType.OrElse: return "OR";
                default: return "<unknown_op>";
            }
        }

        /// <summary>
        ///     <para>
        ///         Whether <paramref name="node"/> is a null the query itself states, rather than one that
        ///         merely happens to have arrived in a value on this execution.
        ///     </para>
        ///     <para>
        ///         Only a literal qualifies. A literal is part of the expression's shape, so it is part of the
        ///         cache key and cannot change between executions of the compiled query; a parameter's value
        ///         can, and folding on it is what bakes one caller's answer into every later caller's SQL.
        ///     </para>
        /// </summary>
        protected virtual bool IsNullLiteral(SqlExpression node)
            => node is SqlLiteralExpression literal && literal.LiteralValue == null;

        /// <summary>Emits <c>(&lt;operand&gt; IS NULL)</c> / <c>(&lt;operand&gt; IS NOT NULL)</c>.</summary>
        protected virtual void TranslateNullTest(SqlExpression operand, bool isEqual)
        {
            this.Append("(");
            this.TranslateAsNonLogicalExpression(operand);
            this.Append(isEqual ? " IS NULL)" : " IS NOT NULL)");
        }

        /// <summary>
        ///     <para>
        ///         Emits a comparison against a value that could be null, as both of its spellings - the
        ///         ordinary <c>col = @p</c> and the null test <c>col IS NULL</c> - leaving the choice to the
        ///         renderer, which knows the value this execution actually binds.
        ///     </para>
        ///     <para>
        ///         C# <c>==</c> treats two nulls as equal; SQL <c>=</c> never does. So the two languages need
        ///         different SQL for the same expression depending on the value, and the value is not known
        ///         here: a compiled query is cached by expression shape and re-run with whatever comes next.
        ///     </para>
        ///     <para>
        ///         Both spellings are built here, in the translator, using the ordinary translation methods -
        ///         the renderer only picks one. The operand is translated once and its fragments are shared by
        ///         both branches: exactly one branch reaches the output, so a marker inside it is emitted -
        ///         and bound - exactly once, and translating twice would only add a second unbindable copy.
        ///     </para>
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The deciding parameter is a second <see cref="IQueryParameter"/> over the same source node,
        ///         not the one the has-value branch emits, and is deliberately <em>not</em> added to
        ///         <see cref="Parameters"/>: it writes no placeholder of its own. It carries the same identity,
        ///         so it resolves to the same value on a cache hit - exactly as an optional term's guard does.
        ///         A parameter with no identity has no re-extractable source and falls back to its value at
        ///         translation time, which is the documented behaviour for such parameters everywhere else.
        ///     </para>
        /// </remarks>
        protected virtual void TranslateNullSwitch(SqlExpression operand, SqlParameterExpression parameter, bool isEqual)
            => this.TranslateNullSwitch(operand, parameter, isEqual, orOperandIsNull: false);

        /// <summary>
        ///     <para>
        ///         As <see cref="TranslateNullSwitch(SqlExpression, SqlParameterExpression, bool)"/>; with
        ///         <paramref name="orOperandIsNull"/> the has-value spelling also keeps a NULL operand:
        ///         <c>((col &lt;&gt; @p) OR (col IS NULL))</c>, C#'s <c>null != 1</c>
        ///         (<see cref="SqlExpressionType.NullSafeNotEqual"/>). The operand is then written twice in that
        ///         branch; each written parameter marker binds its own placeholder, so that is safe.
        ///     </para>
        /// </summary>
        protected virtual void TranslateNullSwitch(SqlExpression operand, SqlParameterExpression parameter, bool isEqual, bool orOperandIsNull)
        {
            var operandFragments = this.TranslateFragments(operand, this.TranslateAsNonLogicalExpression);
            var parameterFragments = this.TranslateFragments(parameter, this.TranslateAsNonLogicalExpression);
            var op = this.GetBinaryOperator(isEqual ? SqlExpressionType.Equal : SqlExpressionType.NotEqual);

            var whenNotNullFragments = new List<ICommandFragment>();
            if (orOperandIsNull)
                whenNotNullFragments.Add(new TextCommandFragment("("));
            whenNotNullFragments.AddRange(operandFragments);
            whenNotNullFragments.Add(new TextCommandFragment($" {op} "));
            whenNotNullFragments.AddRange(parameterFragments);
            if (orOperandIsNull)
            {
                whenNotNullFragments.Add(new TextCommandFragment(") OR ("));
                whenNotNullFragments.AddRange(operandFragments);
                whenNotNullFragments.Add(new TextCommandFragment(" IS NULL)"));
            }

            var whenNullFragments = new List<ICommandFragment>();
            whenNullFragments.AddRange(operandFragments);
            whenNullFragments.Add(new TextCommandFragment(isEqual ? " IS NULL" : " IS NOT NULL"));

            var decider = this.CreateQueryParameter(parameter.Value, isLiteral: false, parameter);

            // The parentheses wrap the switch rather than sitting inside each branch: both spellings need
            // them, and either branch is a complete predicate on its own.
            this.Append("(");
            this.AppendFragment(new NullSwitchCommandFragment(decider, whenNullFragments, whenNotNullFragments));
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Checks if an expression is a logical (boolean) expression.
        ///     </para>
        /// </summary>
        protected virtual bool IsLogicalExpression(SqlExpression node)
        {
            var nt = node.NodeType;
            return nt == SqlExpressionType.AndAlso ||
                   nt == SqlExpressionType.OrElse ||
                   nt == SqlExpressionType.GreaterThan ||
                   nt == SqlExpressionType.GreaterThanOrEqual ||
                   nt == SqlExpressionType.LessThan ||
                   nt == SqlExpressionType.LessThanOrEqual ||
                   nt == SqlExpressionType.Equal ||
                   nt == SqlExpressionType.NotEqual ||
                   nt == SqlExpressionType.NullSafeEqual ||
                   nt == SqlExpressionType.NullSafeNotEqual ||
                   nt == SqlExpressionType.Like ||
                   nt == SqlExpressionType.LikeStartsWith ||
                   nt == SqlExpressionType.LikeEndsWith ||
                   nt == SqlExpressionType.LikePattern ||
                   // A parenthesized OR of LIKE terms, so a boolean group however many copies it renders.
                   nt == SqlExpressionType.LikeAny ||
                   nt == SqlExpressionType.InValues ||
                   // Emitted as `(1 = 1 [AND ...])`, which is already a boolean group in both states.
                   nt == SqlExpressionType.OptionalPredicate ||
                   nt == SqlExpressionType.Not ||
                   nt == SqlExpressionType.Exists ||
                   // A function marked as a condition (for example `a IN b`) is a boolean already.
                   (node is SqlTemplateFunctionExpression templateFunction && templateFunction.IsCondition);
        }

        /// <summary>
        ///     <para>
        ///         Ensures an expression is translated as a logical expression.
        ///     </para>
        ///     <para>
        ///         If the expression is not logical, wraps it as "expression = true".
        ///     </para>
        /// </summary>
        protected virtual void TranslateAsLogicalExpression(SqlExpression node)
        {
            if (!this.IsLogicalExpression(node))
            {
                this.Append("(");
                this.TranslateExpression(node);
                this.Append(" = 1)");
            }
            else
            {
                this.TranslateExpression(node);
            }
        }

        /// <summary>
        ///     <para>
        ///         Ensures an expression is translated as a non-logical (value) expression.
        ///     </para>
        ///     <para>
        ///         If the expression is logical, wraps it in a CASE expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateAsNonLogicalExpression(SqlExpression node)
        {
            if (this.IsLogicalExpression(node))
            {
                this.Append("CASE WHEN ");
                this.TranslateExpression(node);
                this.Append($" THEN {this.GetTrueLiteral()} ELSE {this.GetFalseLiteral()} END");
            }
            else
            {
                this.TranslateExpression(node);
            }
        }

        /// <summary>
        ///     How <em>true</em> is written when a condition is used as a value (<c>CASE WHEN c THEN true ELSE false END</c>).
        ///     The default, <c>1</c>, is the neutral spelling; a dialect with a real boolean type overrides it, so that the
        ///     value comes back as one (SQL Server: <c>cast(1 as bit)</c>, PostgreSQL: <c>TRUE</c>).
        /// </summary>
        protected virtual string GetTrueLiteral()
        {
            return "1";
        }

        /// <summary>The counterpart of <see cref="GetTrueLiteral"/>; the default is <c>0</c>.</summary>
        protected virtual string GetFalseLiteral()
        {
            return "0";
        }

        #endregion

        #region Column and Table Translation

        /// <summary>
        ///     <para>
        ///         Translates a column of the rows a data-manipulation statement returns.
        ///     </para>
        ///     <para>
        ///         The default is the SQL Server spelling — the <c>inserted</c> and <c>deleted</c>
        ///         pseudo-tables — matching the rest of this base class, whose UPDATE ... FROM is
        ///         already T-SQL shaped. A dialect that returns rows differently overrides this: a
        ///         PostgreSQL translator emitting <c>RETURNING</c> would write the bare column name,
        ///         since there is no pseudo-table to qualify it with.
        ///     </para>
        /// </summary>
        protected virtual void TranslateOutputColumn(SqlOutputColumnExpression node)
        {
            switch (node.Source)
            {
                case SqlOutputSource.Inserted:
                    this.Append("inserted");
                    break;
                case SqlOutputSource.Deleted:
                    this.Append("deleted");
                    break;
                default:
                    throw new NotSupportedException($"Output source '{node.Source}' is not supported by {this.GetType().Name}.");
            }
            this.Append(".");
            this.Append(this.GetColumnName(node.ColumnName));
        }

        /// <summary>
        ///     <para>
        ///         Translates a data source column reference.
        ///     </para>
        /// </summary>
        protected virtual void TranslateDataSourceColumn(SqlDataSourceColumnExpression node)
        {
            this.Append(this.GetAlias(node.DataSourceAlias));
            this.Append(".");
            this.Append(this.GetColumnName(node.ColumnName));
        }

        /// <summary>
        ///     <para>
        ///         Translates a table reference.
        ///     </para>
        /// </summary>
        protected virtual void TranslateTable(SqlTableExpression node)
        {
            this.Append(this.GetQualifiedTableName(node.SqlTable));
        }

        /// <summary>
        ///     <para>
        ///         The name a table is written by. Every site that names a table — this one, the INSERT
        ///         destination, the INSERT ... SELECT destination — goes through here.
        ///     </para>
        ///     <para>
        ///         It asks <see cref="ISqlNaming"/>, which the ORM also uses for statements it writes
        ///         outside this translator. A dialect that quotes or brackets identifiers should change
        ///         the naming service rather than override this, or those statements would spell the table
        ///         differently.
        ///     </para>
        /// </summary>
        protected virtual string GetQualifiedTableName(SqlTable table)
        {
            return this.naming.GetQualifiedTableName(table);
        }

        /// <summary>
        ///     The name a column is written by, for every site that names one. Goes through
        ///     <see cref="ISqlNaming"/> for the same reason <see cref="GetQualifiedTableName"/> does.
        /// </summary>
        protected virtual string GetColumnName(string columnName)
        {
            return this.naming.GetColumnName(columnName);
        }

        /// <summary>
        ///     The name an output column alias is written by, for every site that defines or refers to one. A query
        ///     alias becomes a column of a derived table that an outer query then reads through <see cref="GetColumnName"/>,
        ///     so both must spell it the same way; this therefore asks <see cref="ISqlNaming.GetColumnName"/> too.
        /// </summary>
        protected virtual string GetColumnAlias(string alias)
        {
            return this.naming.GetColumnName(alias);
        }

        /// <summary>
        ///     <para>
        ///         Translates an alias expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateAlias(SqlAliasExpression node)
        {
            this.Append(this.GetColumnAlias(node.ColumnAlias));
        }

        #endregion

        #region Derived Table Translation

        /// <summary>
        ///     <para>
        ///         Translates a derived table (subquery).
        ///     </para>
        /// </summary>
        protected virtual void TranslateDerivedTable(SqlDerivedTableExpression node)
        {
            // Top-level query (depth 1) is a complete statement; only nest subqueries in parentheses.
            // A caller (union/update/delete) can suppress wrapping to emit a bare query.
            var wrap = this.depth > 1 && !this.ConsumeSuppressParens();
            if (wrap)
                this.Append("(\r\n");

            // Clauses are joined by "\r\n". A clause occupies a "part slot" only when present; the FROM
            // clause always occupies a slot (matching the original unconditional add, even when empty).
            var first = true;
            void Separator()
            {
                if (!first)
                    this.Append("\r\n");
                first = false;
            }

            if (node.CteDataSources != null && node.CteDataSources.Count > 0)
            {
                Separator();
                this.TranslateCteDataSources(node.CteDataSources);
            }

            if (node.SelectColumnCollection != null)
            {
                Separator();
                this.TranslateSelectClause(node);
            }

            // FROM clause always occupies a slot.
            Separator();
            this.TranslateFromClause(node.FromSource);

            if (node.Joins != null && node.Joins.Count > 0)
            {
                Separator();
                this.TranslateJoins(this.RewriteApplyAsJoin
                    ? (this.applyJoinRewriter ?? (this.applyJoinRewriter = new ApplyJoinRewriter())).Rewrite(node, node.Joins)
                    : node.Joins);
            }

            if (node.WhereClause != null && node.WhereClause.FilterConditions.Count > 0)
            {
                Separator();
                this.TranslateFilterClause(node.WhereClause, "WHERE");
            }

            if (node.GroupByClause != null && node.GroupByClause.Count > 0)
            {
                Separator();
                this.TranslateGroupByClause(node.GroupByClause);
            }

            if (node.HavingClause != null && node.HavingClause.FilterConditions.Count > 0)
            {
                Separator();
                this.TranslateFilterClause(node.HavingClause, "HAVING");
            }

            if (node.OrderByClause != null && node.OrderByClause.OrderByColumns.Count > 0)
            {
                Separator();
                this.TranslateOrderByClause(node.OrderByClause);
            }

            // a Skip with no Take sets only the offset; it still needs OFFSET, or the rows are not skipped (and in a
            // sub query SQL Server refuses the ORDER BY that is left without it)
            if (node.RowOffset != null || node.RowsPerPage != null)
            {
                Separator();
                this.TranslatePaging(node.RowOffset, node.RowsPerPage);
            }

            if (wrap)
                this.Append("\r\n)");
        }

        /// <summary>
        ///     <para>
        ///         Translates the SELECT clause of a derived table.
        ///     </para>
        /// </summary>
        protected virtual void TranslateSelectClause(SqlDerivedTableExpression node)
        {
            if (node.SelectColumnCollection == null)
                return;

            this.Append("SELECT ");
            if (node.IsDistinct)
                this.Append("DISTINCT ");
            if (node.Top > 0)
                this.Append($"TOP ({node.Top}) ");
            this.TranslateSelectColumns(node.SelectColumnCollection.SelectColumns);
        }

        /// <summary>
        ///     <para>
        ///         Translates a list of select columns.
        ///     </para>
        /// </summary>
        protected virtual void TranslateSelectColumns(IReadOnlyList<SelectColumn> selectColumns)
        {
            for (var i = 0; i < selectColumns.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                var col = selectColumns[i];
                this.TranslateAsNonLogicalExpression(col.ColumnExpression);
                this.Append(" AS ");
                this.Append(this.GetColumnAlias(col.Alias));
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates the FROM clause.
        ///     </para>
        /// </summary>
        protected virtual void TranslateFromClause(SqlAliasedFromSourceExpression fromSource)
        {
            if (fromSource == null)
                return;
            this.Append("FROM ");
            this.TranslateAliasedFromSource(fromSource);
        }

        /// <summary>
        ///     <para>
        ///         Translates an aliased FROM source.
        ///     </para>
        /// </summary>
        protected virtual void TranslateAliasedFromSource(SqlAliasedFromSourceExpression node)
        {
            this.TranslateExpression(node.QuerySource);
            this.Append(" AS ");
            this.Append(this.GetAlias(node.Alias));
        }

        /// <summary>
        ///     <para>
        ///         Translates JOIN clauses.
        ///     </para>
        /// </summary>
        protected virtual void TranslateJoins(IReadOnlyList<SqlAliasedJoinSourceExpression> joins)
        {
            if (joins == null || joins.Count == 0)
                return;

            for (var i = 0; i < joins.Count; i++)
            {
                if (i > 0)
                    this.Append("\r\n");
                this.TranslateAliasedJoinSource(joins[i]);
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates an aliased JOIN source.
        ///     </para>
        /// </summary>
        protected virtual void TranslateAliasedJoinSource(SqlAliasedJoinSourceExpression node)
        {
            this.Append(this.GetJoinTypeKeyword(node.JoinType));
            this.Append(" ");
            this.TranslateExpression(node.QuerySource);
            this.Append(" AS ");
            this.Append(this.GetAlias(node.Alias, node.JoinName));
            if (node.JoinCondition != null)
            {
                this.Append(" ON ");
                this.TranslateAsLogicalExpression(node.JoinCondition);
            }
        }

        /// <summary>
        ///     <para>
        ///         Gets the SQL keyword for a join type.
        ///     </para>
        /// </summary>
        protected virtual string GetJoinTypeKeyword(SqlJoinType joinType)
        {
            switch (joinType)
            {
                case SqlJoinType.Inner: return "INNER JOIN";
                case SqlJoinType.Left: return "LEFT JOIN";
                case SqlJoinType.Right: return "RIGHT JOIN";
                case SqlJoinType.Cross: return "CROSS JOIN";
                case SqlJoinType.OuterApply: return "OUTER APPLY";
                case SqlJoinType.CrossApply: return "CROSS APPLY";
                case SqlJoinType.FullOuter: return "FULL OUTER JOIN";
                default: return joinType.ToString();
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates a filter clause (WHERE or HAVING).
        ///     </para>
        /// </summary>
        protected virtual void TranslateFilterClause(SqlFilterClauseExpression filterClause, string keyword)
        {
            if (filterClause == null || filterClause.FilterConditions.Count == 0)
                return;

            this.Append(keyword);
            this.Append(" ");
            for (var i = 0; i < filterClause.FilterConditions.Count; i++)
            {
                var condition = filterClause.FilterConditions[i];
                if (i > 0)
                    this.Append(condition.UseOrOperator ? " OR " : " AND ");
                this.TranslateAsLogicalExpression(condition.Predicate);
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates the GROUP BY clause.
        ///     </para>
        /// </summary>
        protected virtual void TranslateGroupByClause(IReadOnlyList<SqlExpression> groupByClause)
        {
            if (groupByClause == null || groupByClause.Count == 0)
                return;

            this.Append("GROUP BY ");
            for (var i = 0; i < groupByClause.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                this.TranslateExpression(groupByClause[i]);
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates the ORDER BY clause.
        ///     </para>
        /// </summary>
        protected virtual void TranslateOrderByClause(SqlOrderByClauseExpression orderByClause)
        {
            if (orderByClause == null || orderByClause.OrderByColumns.Count == 0)
                return;

            this.Append("ORDER BY ");
            for (var i = 0; i < orderByClause.OrderByColumns.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                var o = orderByClause.OrderByColumns[i];
                this.TranslateExpression(o.ColumnExpression);
                this.Append(o.Direction == SortDirection.Ascending ? " ASC" : " DESC");
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates paging (OFFSET/FETCH).
        ///     </para>
        ///     <para>
        ///         Override this method for database-specific paging syntax.
        ///     </para>
        /// </summary>
        protected virtual void TranslatePaging(int? rowOffset, int? rowsPerPage)
        {
            if (rowOffset == null && rowsPerPage == null)
                return;

            // Skip alone: OFFSET with no FETCH (every row after the offset)
            this.Append($"OFFSET {rowOffset ?? 0} ROWS");
            if (rowsPerPage != null)
                this.Append($" FETCH NEXT {rowsPerPage} ROWS ONLY");
        }

        #endregion

        #region CTE Translation

        /// <summary>
        ///     <para>
        ///         Translates CTE (Common Table Expression) definitions.
        ///     </para>
        /// </summary>
        protected virtual void TranslateCteDataSources(IReadOnlyList<SqlAliasedCteSourceExpression> cteDataSources)
        {
            if (cteDataSources == null || cteDataSources.Count == 0)
                return;

            this.Append("WITH ");
            for (var i = 0; i < cteDataSources.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                this.TranslateAliasedCteSource(cteDataSources[i]);
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates an aliased CTE source.
        ///     </para>
        /// </summary>
        protected virtual void TranslateAliasedCteSource(SqlAliasedCteSourceExpression node)
        {
            this.Append(this.GetAlias(node.CteAlias, "cte"));
            this.Append(" AS\r\n");
            this.TranslateExpression(node.CteBody);
        }

        /// <summary>
        ///     <para>
        ///         Translates a CTE reference.
        ///     </para>
        /// </summary>
        protected virtual void TranslateCteReference(SqlCteReferenceExpression node)
        {
            this.Append(this.GetAlias(node.CteAlias, "cte"));
        }

        #endregion

        #region Function Translation

        /// <summary>
        ///     <para>
        ///         Translates a function written from a text template: the text is copied and every argument
        ///         piece is translated in place, in the order it is written. An argument written twice is
        ///         translated twice, so each place gets its own parameter.
        ///     </para>
        /// </summary>
        protected virtual void TranslateTemplateFunction(SqlTemplateFunctionExpression node)
        {
            foreach (var part in node.Parts)
            {
                if (part.Kind == SqlFunctionTemplatePartKind.Text)
                    this.Append(part.Text);
                else if (part.Kind == SqlFunctionTemplatePartKind.Condition)
                    this.TranslateAsLogicalExpression(node.Arguments[part.ArgumentIndex]);
                else if (part.Kind == SqlFunctionTemplatePartKind.OrderByList)
                    this.TranslateOrderByListOfOverClause(node.FunctionName, node.Arguments[part.ArgumentIndex]);
                else
                    this.TranslateAsNonLogicalExpression(node.Arguments[part.ArgumentIndex]);
            }
        }

        /// <summary>
        ///     Translates only the <c>a ASC, b DESC</c> list of an OVER clause built with
        ///     <c>Sql.Over().OrderBy(...)</c>, for a template that writes <c>WITHIN GROUP (ORDER BY ...)</c> itself.
        /// </summary>
        private void TranslateOrderByListOfOverClause(string functionName, SqlExpression argument)
        {
            if (!(argument is SqlOverClauseExpression over) || over.OrderBy.Count == 0 || over.PartitionBy.Count > 0)
                throw new InvalidOperationException(
                    $"'{functionName}' needs an ordering built inline in the query: Sql.Over().OrderBy(...). " +
                    "It cannot have a PartitionBy, and a clause kept in a variable cannot be translated.");

            this.Append("ORDER BY ");
            for (var i = 0; i < over.OrderBy.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                this.TranslateAsNonLogicalExpression(over.OrderBy[i].ColumnExpression);
                this.Append(over.OrderBy[i].Direction == SortDirection.Ascending ? " ASC" : " DESC");
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates a window function as <c>name(args) OVER (...)</c>, the standard spelling.
        ///     </para>
        ///     <para>
        ///         Override this method where the database spells one differently or does not have it; throw
        ///         <see cref="NotSupportedException"/> naming the function in the second case.
        ///     </para>
        /// </summary>
        protected virtual void TranslateWindowFunction(SqlWindowFunctionExpression node)
        {
            this.Append(this.GetWindowFunctionName(node.Function));
            this.Append("(");
            if (node.Function == SqlWindowFunction.Count && node.Arguments.Count == 0)
                this.Append("*");
            for (var i = 0; i < node.Arguments.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                this.TranslateAsNonLogicalExpression(node.Arguments[i]);
            }
            this.Append(") ");
            this.TranslateOverClause(node.Over);
        }

        /// <summary>The SQL name of a window function. The standard names are used unless a provider overrides this.</summary>
        protected virtual string GetWindowFunctionName(SqlWindowFunction function)
        {
            switch (function)
            {
                case SqlWindowFunction.RowNumber: return "ROW_NUMBER";
                case SqlWindowFunction.Rank: return "RANK";
                case SqlWindowFunction.DenseRank: return "DENSE_RANK";
                case SqlWindowFunction.Ntile: return "NTILE";
                case SqlWindowFunction.PercentRank: return "PERCENT_RANK";
                case SqlWindowFunction.CumeDist: return "CUME_DIST";
                case SqlWindowFunction.Lag: return "LAG";
                case SqlWindowFunction.Lead: return "LEAD";
                case SqlWindowFunction.FirstValue: return "FIRST_VALUE";
                case SqlWindowFunction.LastValue: return "LAST_VALUE";
                case SqlWindowFunction.Sum: return "SUM";
                case SqlWindowFunction.Avg: return "AVG";
                case SqlWindowFunction.Min: return "MIN";
                case SqlWindowFunction.Max: return "MAX";
                case SqlWindowFunction.Count: return "COUNT";
                default: throw new NotSupportedException($"Window function '{function}' is not supported.");
            }
        }

        /// <summary>Translates <c>OVER (PARTITION BY ... ORDER BY ...)</c>.</summary>
        protected virtual void TranslateOverClause(SqlOverClauseExpression node)
        {
            this.Append("OVER (");
            if (node.PartitionBy.Count > 0)
            {
                this.Append("PARTITION BY ");
                for (var i = 0; i < node.PartitionBy.Count; i++)
                {
                    if (i > 0)
                        this.Append(", ");
                    this.TranslateAsNonLogicalExpression(node.PartitionBy[i]);
                }
            }
            if (node.OrderBy.Count > 0)
            {
                if (node.PartitionBy.Count > 0)
                    this.Append(" ");
                this.Append("ORDER BY ");
                for (var i = 0; i < node.OrderBy.Count; i++)
                {
                    if (i > 0)
                        this.Append(", ");
                    this.TranslateAsNonLogicalExpression(node.OrderBy[i].ColumnExpression);
                    this.Append(node.OrderBy[i].Direction == SortDirection.Ascending ? " ASC" : " DESC");
                }
            }
            if (node.Frame != null)
            {
                if (node.PartitionBy.Count > 0 || node.OrderBy.Count > 0)
                    this.Append(" ");
                this.TranslateWindowFrame(node.Frame);
            }
            this.Append(")");
        }

        /// <summary>
        ///     Translates the frame of an OVER clause: <c>ROWS BETWEEN 2 PRECEDING AND CURRENT ROW</c>. This is the standard
        ///     spelling every database shares; a provider overrides it to refuse a combination its database cannot run.
        /// </summary>
        protected virtual void TranslateWindowFrame(SqlWindowFrame frame)
        {
            this.Append(frame.Mode == SqlWindowFrameMode.Rows ? "ROWS " : "RANGE ");
            if (frame.End.HasValue)
            {
                this.Append("BETWEEN ");
                this.Append(GetWindowFrameBoundText(frame.Start, frame.StartOffset));
                this.Append(" AND ");
                this.Append(GetWindowFrameBoundText(frame.End.Value, frame.EndOffset));
            }
            else
            {
                this.Append(GetWindowFrameBoundText(frame.Start, frame.StartOffset));
            }
        }

        /// <summary>The SQL text of one frame bound, for example <c>2 PRECEDING</c>. The count is a whole number, written into the text.</summary>
        protected static string GetWindowFrameBoundText(WindowFrameBound bound, int? offset)
        {
            switch (bound)
            {
                case WindowFrameBound.UnboundedPreceding: return "UNBOUNDED PRECEDING";
                case WindowFrameBound.Preceding: return offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + " PRECEDING";
                case WindowFrameBound.CurrentRow: return "CURRENT ROW";
                case WindowFrameBound.Following: return offset.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + " FOLLOWING";
                case WindowFrameBound.UnboundedFollowing: return "UNBOUNDED FOLLOWING";
                default: throw new NotSupportedException($"Window frame bound '{bound}' is not supported.");
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates a function call expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateFunctionCall(SqlFunctionExpression node)
        {
            var arguments = node.Arguments?.ToList();
            var hasArgs = arguments != null && arguments.Count > 0;

            this.Append(node.FunctionName);
            this.Append("(");
            if (hasArgs)
            {
                for (var i = 0; i < arguments.Count; i++)
                {
                    if (i > 0)
                        this.Append(", ");
                    this.TranslateAsNonLogicalExpression(arguments[i]);
                }
            }
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates an aggregate function call. A count with no argument is written as <c>COUNT(1)</c>.
        ///     </para>
        /// </summary>
        protected virtual void TranslateAggregateFunction(SqlAggregateFunctionExpression node)
        {
            this.Append(this.GetAggregateFunctionName(node.Function));
            this.Append("(");
            if (node.Arguments.Count == 0 && (node.Function == SqlAggregateFunction.Count || node.Function == SqlAggregateFunction.CountBig))
            {
                this.Append("1");
            }
            else
            {
                for (var i = 0; i < node.Arguments.Count; i++)
                {
                    if (i > 0)
                        this.Append(", ");
                    this.TranslateAsNonLogicalExpression(node.Arguments[i]);
                }
            }
            this.Append(")");
        }

        /// <summary>The SQL name of an aggregate function. The SQL Server spellings are used unless a provider overrides this.</summary>
        protected virtual string GetAggregateFunctionName(SqlAggregateFunction function)
        {
            switch (function)
            {
                case SqlAggregateFunction.Count: return "Count";
                case SqlAggregateFunction.CountBig: return "Count_Big";
                case SqlAggregateFunction.Sum: return "Sum";
                case SqlAggregateFunction.Min: return "Min";
                case SqlAggregateFunction.Max: return "Max";
                case SqlAggregateFunction.Avg: return "Avg";
                default: throw new NotSupportedException($"Aggregate function '{function}' is not supported.");
            }
        }

        /// <summary>
        ///     Decides whether the first argument of a math function is wrapped in <c>cast(... as float)</c>.
        ///     The engine drops C# conversions such as <c>(double)x.Age</c>, so the database may see an integer
        ///     column and return an integer where C# returns a double. The default casts a <see cref="double"/>
        ///     first argument for functions whose result type follows the input type (<c>Abs</c>, <c>Ceiling</c>,
        ///     <c>Floor</c>, <c>Truncate</c>, <c>Round</c>, <c>Power</c>). Functions that always return float
        ///     in SQL Server (<c>Sqrt</c>, <c>Exp</c>, <c>Log</c>, trigonometry) need no cast.
        /// </summary>
        protected virtual bool RequiresFloatFirstArgument(SqlMathFunctionExpression node)
        {
            if (node.ArgumentTypes.Count == 0 || node.ArgumentTypes[0] != typeof(double))
                return false;

            switch (node.Function)
            {
                case SqlMathFunction.Abs:
                case SqlMathFunction.Ceiling:
                case SqlMathFunction.Floor:
                case SqlMathFunction.Truncate:
                case SqlMathFunction.Round:
                case SqlMathFunction.Power:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        ///     Translates a math operation using SQL Server-compatible syntax. Providers can override this method
        ///     when a function has a different name, argument order, type rule, or implementation in their dialect.
        /// </summary>
        protected virtual void TranslateMathFunction(SqlMathFunctionExpression node)
        {
            if (node.Function == SqlMathFunction.Round && node.RoundingMode != MidpointRounding.AwayFromZero)
                throw new NotSupportedException(
                    $"Math.Round with {node.RoundingMode} cannot be translated by the default SQL Server-compatible translator because " +
                    "SQL ROUND rounds midpoint values away from zero. Use MidpointRounding.AwayFromZero or override TranslateMathFunction in the provider.");

            void Argument(int index) => this.TranslateAsNonLogicalExpression(node.Arguments[index]);
            void FirstArgument()
            {
                var requiresFloat = this.RequiresFloatFirstArgument(node);
                if (requiresFloat)
                    this.Append("cast(");
                Argument(0);
                if (requiresFloat)
                    this.Append(" as float)");
            }

            if (node.Function == SqlMathFunction.Sign)
                this.Append("cast(");

            switch (node.Function)
            {
                case SqlMathFunction.Abs: this.Append("Abs("); break;
                case SqlMathFunction.Ceiling: this.Append("Ceiling("); break;
                case SqlMathFunction.Floor: this.Append("Floor("); break;
                case SqlMathFunction.Sign: this.Append("sign("); break;
                case SqlMathFunction.Truncate: this.Append("Round("); break;
                case SqlMathFunction.Round: this.Append("Round("); break;
                case SqlMathFunction.Sqrt: this.Append("Sqrt("); break;
                case SqlMathFunction.Power: this.Append("Power("); break;
                case SqlMathFunction.Exp: this.Append("Exp("); break;
                case SqlMathFunction.Log: this.Append("Log("); break;
                case SqlMathFunction.Log10: this.Append("Log10("); break;
                case SqlMathFunction.Sin: this.Append("Sin("); break;
                case SqlMathFunction.Cos: this.Append("Cos("); break;
                case SqlMathFunction.Tan: this.Append("Tan("); break;
                case SqlMathFunction.Asin: this.Append("Asin("); break;
                case SqlMathFunction.Acos: this.Append("Acos("); break;
                case SqlMathFunction.Atan: this.Append("Atan("); break;
                case SqlMathFunction.Atan2: this.Append("Atn2("); break;
                default: throw new NotSupportedException($"Math function '{node.Function}' is not supported.");
            }

            FirstArgument();
            if (node.Function == SqlMathFunction.Truncate)
            {
                this.Append(", 0, 1");
            }
            else if (node.Function == SqlMathFunction.Round && node.Arguments.Count == 1)
            {
                this.Append(", 0");
            }
            else
            {
                for (var i = 1; i < node.Arguments.Count; i++)
                {
                    this.Append(", ");
                    Argument(i);
                }
            }
            this.Append(")");

            if (node.Function == SqlMathFunction.Sign)
                this.Append(" as int)");
        }

        /// <summary>
        ///     Translates <c>new DateTime(...)</c> using SQL Server-compatible syntax: <c>DATEFROMPARTS</c> for
        ///     year/month/day, otherwise <c>DATETIME2FROMPARTS</c> (precision 0, or precision 3 when a millisecond
        ///     argument is given). Providers override this when their dialect builds the value differently.
        /// </summary>
        protected virtual void TranslateNewDateTime(SqlNewDateTimeExpression node)
        {
            if (node.Hour == null)
            {
                this.Append("DateFromParts(");
                this.TranslateAsNonLogicalExpression(node.Year);
                this.Append(", ");
                this.TranslateAsNonLogicalExpression(node.Month);
                this.Append(", ");
                this.TranslateAsNonLogicalExpression(node.Day);
                this.Append(")");
                return;
            }

            this.Append("DateTime2FromParts(");
            foreach (var part in new[] { node.Year, node.Month, node.Day, node.Hour, node.Minute, node.Second })
            {
                this.TranslateAsNonLogicalExpression(part);
                this.Append(", ");
            }
            if (node.Millisecond != null)
            {
                this.TranslateAsNonLogicalExpression(node.Millisecond);
                this.Append(", 3)");
            }
            else
            {
                this.Append("0, 0)");
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates a string function expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateStringFunction(SqlStringFunctionExpression node)
        {
            this.Append(node.StringFunction.ToString());
            this.Append("(");
            this.TranslateExpression(node.StringExpression);
            if (node.Arguments != null && node.Arguments.Count > 0)
            {
                for (var i = 0; i < node.Arguments.Count; i++)
                {
                    this.Append(", ");
                    this.TranslateExpression(node.Arguments[i]);
                }
            }
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a DATEADD expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateDateAdd(SqlDateAddExpression node)
        {
            this.Append($"DATEADD({node.DatePart}, ");
            this.TranslateExpression(node.Interval);
            this.Append(", ");
            this.TranslateExpression(node.DateExpression);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a DATEPART expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateDatePart(SqlDatePartExpression node)
        {
            this.Append($"DATEPART({node.DatePart}, ");
            this.TranslateExpression(node.DateExpression);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a date subtraction expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateDateSubtract(SqlDateSubtractExpression node)
        {
            this.Append($"DATEDIFF({node.DatePart}, ");
            this.TranslateExpression(node.StartDate);
            this.Append(", ");
            this.TranslateExpression(node.EndDate);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a NEWGUID expression.
        ///     </para>
        ///     <para>
        ///         Override this method for database-specific syntax.
        ///     </para>
        /// </summary>
        protected virtual void TranslateNewGuid(SqlNewGuidExpression node)
        {
            this.Append("NEWID()");
        }

        #endregion

        #region Logical Expression Translation

        /// <summary>
        ///     <para>
        ///         Translates an EXISTS expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateExists(SqlExistsExpression node)
        {
            this.Append("EXISTS");
            this.TranslateExpression(node.SubQuery);
        }

        /// <summary>
        ///     <para>
        ///         Translates a conditional (CASE WHEN) expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateConditional(SqlConditionalExpression node)
        {
            this.Append("CASE WHEN ");
            this.TranslateAsLogicalExpression(node.Test);
            this.Append(" THEN ");
            this.TranslateAsNonLogicalExpression(node.IfTrue);
            // A null IfFalse means "no ELSE": the CASE gives NULL when the test fails (used by COUNT(predicate)).
            if (node.IfFalse != null)
            {
                this.Append(" ELSE ");
                this.TranslateAsNonLogicalExpression(node.IfFalse);
            }
            this.Append(" END");
        }

        /// <summary>
        ///     <para>
        ///         Translates a NOT expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateNot(SqlNotExpression node)
        {
            this.Append("NOT ");
            this.TranslateAsLogicalExpression(node.Operand);
        }

        /// <summary>
        ///     <para>
        ///         Translates an optional predicate: a term that disappears from the statement when its guard
        ///         has no value at execution time.
        ///     </para>
        ///     <para>
        ///         Emitted as a self-anchored group - <c>(1 = 1</c>, then a skippable span holding
        ///         <c> AND &lt;predicate&gt;</c>, then <c>)</c>. The anchor is load-bearing, not cosmetic: it
        ///         makes the term valid boolean SQL whether or not it survives, so an inactive term is a pure
        ///         omission and the surrounding predicate composes through the ordinary binary translation
        ///         with no separator bookkeeping and no all-terms-dropped special case.
        ///     </para>
        ///     <para>
        ///         The guard gets a query parameter but no placeholder, and is deliberately <em>not</em> added
        ///         to <see cref="Parameters"/>: it is never written to the output, so it occupies no position
        ///         in the placeholder plan. Its value still resolves through the same resolver as every other
        ///         parameter, so it rebinds by identity on a cache hit.
        ///     </para>
        /// </summary>
        protected virtual void TranslateOptionalPredicate(SqlOptionalPredicateExpression node)
        {
            // A delimited guard is still one value; the delimiter travels with it so the fragment can tell a
            // string naming no values from one naming some. An inline constant guard is legal but frozen at
            // translation, so the term is permanently on or off for this compiled query - the caller's choice.
            var delimitedGuard = node.Guard as SqlDelimitedValuesExpression;
            var guardNode = delimitedGuard?.Values ?? node.Guard;

            if (!TryReadValueNode(guardNode, out var guardValue, out var guardIsLiteral))
                throw new InvalidOperationException(
                    $"An optional predicate's guard must be a value (a captured variable or a constant), but it " +
                    $"translated to '{guardNode.GetType().Name}'. A column cannot act as a guard: whether a term " +
                    $"appears in the statement is decided once per execution, before any row is read.");

            // One optional term inside another's predicate has no meaning - it would say "apply this filter
            // only when some unrelated value was also supplied" - and no sensible query reaches it: the only
            // way to write one is to pass a WhereBuilder call in a *column* position, which type-checks solely
            // when the outer term is itself over bool. It compiles, so it gets a named error rather than odd
            // SQL. This bars only optional-inside-optional; other spans nest freely.
            if (this.openOptionalPredicates > 0)
                throw new InvalidOperationException(
                    "An optional term cannot contain another optional term. Optional terms are joined with " +
                    "AND and sit beside each other; nesting one inside another's predicate has no meaning. " +
                    "This usually means a WhereBuilder call was passed where a column was expected.");

            var guard = this.CreateQueryParameter(guardValue, guardIsLiteral, guardNode);

            // The two branches are alternatives, not a prefix plus a suffix: the renderer emits exactly one of
            // them and never joins them, so no operator is split across the pair for it to reassemble.
            var whenAbsentFragments = new List<ICommandFragment> { new TextCommandFragment("1 = 1") };

            // The predicate translates exactly as it would anywhere else. A comparison inside it against a
            // nullable value still emits its own null switch, which is redundant here - this term only renders
            // when the guard has a value - but costs nothing at execution and needs no special case. Before
            // the switch existed this call had to suppress null folding, or a value that was null when the
            // query compiled would bake `IS NULL` into it for every later execution.
            IReadOnlyList<ICommandFragment> whenPresentFragments;
            this.openOptionalPredicates++;
            try
            {
                whenPresentFragments = this.TranslateFragments(node.Predicate, this.TranslateAsLogicalExpression);
            }
            finally
            {
                this.openOptionalPredicates--;
            }

            // The parentheses wrap the choice rather than sitting inside each branch: whichever branch wins is
            // one predicate term, and the caller joins terms with AND / OR around this group.
            this.Append("(");
            this.AppendFragment(new OptionalPredicateCommandFragment(guard, node.GuardKind, whenAbsentFragments, whenPresentFragments, delimitedGuard?.Delimiter));
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a negate (-) expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateNegate(SqlNegateExpression node)
        {
            this.Append("-");
            this.TranslateExpression(node.Operand);
        }

        /// <summary>
        ///     <para>
        ///         Self-contained SQL emitted in place of an empty collection's value list inside
        ///         <c>IN (...)</c>. No parameter is bound - an empty collection has no values.
        ///     </para>
        ///     <para>
        ///         An empty subquery is used rather than <c>IN (NULL)</c> because it also negates correctly:
        ///         <c>NOT IN</c> over an empty collection matches every row. Override for dialects that
        ///         require a FROM clause (Oracle: <c>SELECT NULL FROM DUAL WHERE 1 = 0</c>).
        ///     </para>
        /// </summary>
        protected virtual string EmptyValueListTemplate => "SELECT NULL WHERE 1 = 0";

        /// <summary>
        ///     <para>
        ///         Translates an IN VALUES expression. The parenthesised list is one value-list position, so
        ///         the whole of <see cref="SqlInValuesExpression.Values"/> goes to
        ///         <see cref="TranslateValueList"/> - which knows how to write a runtime collection and an
        ///         inline array alike.
        ///     </para>
        /// </summary>
        protected virtual void TranslateInValues(SqlInValuesExpression node)
        {
            this.TranslateExpression(node.Expression);
            this.Append(" IN (");
            this.TranslateValueList(node.Values, this.EmptyValueListTemplate);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         A delimited value list reached somewhere other than a value-list position. There is no SQL
        ///         for it: it is one value read as many, and only the positions that accept a list of values
        ///         know how to do that - the list inside <c>IN (...)</c>, a multi-value <c>LIKE</c>, and the
        ///         guard of the optional term around either.
        ///     </para>
        /// </summary>
        protected virtual void TranslateDelimitedValues(SqlDelimitedValuesExpression node)
        {
            throw new InvalidOperationException(
                $"{nameof(WhereBuilder)}.{nameof(WhereBuilder.Delimited)} can only be used where a list of " +
                $"values is expected - the values of In, NotIn, or one of the ...Any methods. Elsewhere it is " +
                $"just a string, and comparing against it directly is what the ordinary methods already do.");
        }

        /// <summary>
        ///     <para>
        ///         Translates a LIKE expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateLike(SqlLikeExpression node)
        {
            var matchMode = GetMatchMode(node.NodeType);

            this.Append("(");
            this.TranslateExpression(node.Expression);
            this.AppendLikePrefix(matchMode);
            this.TranslateExpression(node.Pattern);
            this.AppendLikeSuffix(matchMode);
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a multi-value LIKE: one <c>LIKE</c> per element of a collection, joined with
        ///         <c>OR</c>.
        ///     </para>
        ///     <para>
        ///         The term is emitted <em>once</em>, as a template ending up inside a
        ///         <see cref="RepeatingCommandFragment"/>; the renderer writes one copy per element at
        ///         execution time. Translating one copy per element instead would need the collection's
        ///         length, and a compiled query is re-executed with collections of every length - so the count
        ///         would freeze to whatever the first caller passed.
        ///     </para>
        ///     <para>
        ///         The collection's parameter appears once, inside the template, where it marks the element.
        ///         The renderer binds it per copy, which is what gives each copy its own placeholder.
        ///     </para>
        /// </summary>
        protected virtual void TranslateLikeAny(SqlLikeAnyExpression node)
        {
            // A delimited string is the same collection written differently: one value here, split into
            // elements by the renderer, so everything below is untouched but the delimiter it carries.
            var delimited = node.Values as SqlDelimitedValuesExpression;
            var valuesNode = delimited?.Values ?? node.Values;

            if (!(valuesNode is SqlParameterExpression valuesParameter))
                throw new InvalidOperationException(
                    $"A multi-value LIKE needs its values as a single collection value - normally a captured " +
                    $"variable - but they translated to '{valuesNode.GetType().Name}'. The term is repeated " +
                    $"once per element at execution time, so the collection has to stay whole through " +
                    $"translation rather than being spread across separate expressions.");

            this.BeginCapture();
            this.Append("(");
            this.TranslateExpression(node.Expression);
            this.AppendLikePrefix(node.MatchMode);
            // Emitted like any other parameter: it is the collection in the parameter plan, and the element
            // under consideration while a copy of the template is being rendered.
            var valuesQueryParameter = this.EmitParameter(valuesParameter.Value, isLiteral: false, source: valuesParameter);
            this.AppendLikeSuffix(node.MatchMode);
            this.Append(")");
            var template = this.EndCapture();

            // The parentheses wrap the whole disjunction, so however many copies render, the group joins the
            // surrounding predicate as a single term.
            this.Append("(");
            this.AppendFragment(new RepeatingCommandFragment(valuesQueryParameter, template, " OR ", this.EmptyRepetitionTemplate, delimited?.Delimiter));
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Self-contained SQL emitted when a repeated term has no elements to repeat over. A
        ///         disjunction of nothing matches nothing, hence <c>1 = 0</c>.
        ///     </para>
        ///     <para>
        ///         Not normally reached from <c>WhereBuilder</c>: an empty collection drops the optional term
        ///         around it first. It is what keeps the fragment valid on its own.
        ///     </para>
        /// </summary>
        protected virtual string EmptyRepetitionTemplate => "1 = 0";

        // The four LIKE forms differ only in decoration, and the single-value and multi-value paths must
        // decorate identically - so both go through the two methods below rather than each spelling it out.
        private static LikeMatchMode GetMatchMode(SqlExpressionType nodeType)
        {
            switch (nodeType)
            {
                case SqlExpressionType.LikeStartsWith:
                    return LikeMatchMode.StartsWith;
                case SqlExpressionType.LikeEndsWith:
                    return LikeMatchMode.EndsWith;
                case SqlExpressionType.LikePattern:
                    return LikeMatchMode.Pattern;
                default:
                    return LikeMatchMode.Contains;
            }
        }

        /// <summary>Writes the <c>LIKE</c> keyword and whatever wildcard precedes the value.</summary>
        protected virtual void AppendLikePrefix(LikeMatchMode matchMode)
        {
            // Pattern uses the caller's value verbatim, wildcards and all - no decoration either side.
            this.Append(matchMode == LikeMatchMode.Contains || matchMode == LikeMatchMode.EndsWith
                            ? " LIKE '%' + "
                            : " LIKE ");
        }

        /// <summary>Writes whatever wildcard follows the value.</summary>
        protected virtual void AppendLikeSuffix(LikeMatchMode matchMode)
        {
            if (matchMode == LikeMatchMode.Contains || matchMode == LikeMatchMode.StartsWith)
                this.Append(" + '%'");
        }

        /// <summary>
        ///     <para>
        ///         Translates a CAST expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateCast(SqlCastExpression node)
        {
            this.Append("CAST(");
            this.TranslateExpression(node.Expression);
            this.Append(" AS ");
            this.Append(this.TranslateDataType(node.SqlDataType));
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a SQL data type.
        ///     </para>
        /// </summary>
        protected virtual string TranslateDataType(ISqlDataType sqlDataType)
        {
            var length = string.Empty;
            if (sqlDataType.UseMaxLength)
            {
                length = "(MAX)";
            }
            else if (sqlDataType.Length != null)
            {
                length = $"({sqlDataType.Length})";
            }

            var decimalParams = string.Empty;
            if (sqlDataType.Precision != null && sqlDataType.Scale != null)
            {
                decimalParams = $"({sqlDataType.Precision}, {sqlDataType.Scale})";
            }

            return $"{this.TranslateDataTypeName(sqlDataType.DbType)}{length}{decimalParams}";
        }

        /// <summary>
        ///     <para>
        ///         The database's name for a data type. The engine uses neutral names (see
        ///         <see cref="SqlDataTypeNames"/>), which a dialect maps to its own; the default writes the name as it is.
        ///     </para>
        /// </summary>
        protected virtual string TranslateDataTypeName(string dbType) => dbType;

        #endregion

        #region Collection and Union Translation

        /// <summary>
        ///     <para>
        ///         Translates a collection expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateCollection(SqlCollectionExpression node)
        {
            var firstItem = true;
            foreach (var e in node.SqlExpressions)
            {
                if (!firstItem)
                    this.Append(", ");
                firstItem = false;
                this.TranslateExpression(e);
            }
        }

        /// <summary>
        ///     <para>
        ///         Translates a UNION query expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateUnionQuery(SqlUnionQueryExpression node)
        {
            // Top-level union (depth 1) is a complete statement; only nest subqueries in parentheses.
            var wrap = this.depth > 1 && !this.ConsumeSuppressParens();
            if (wrap)
                this.Append("(\r\n");

            var first = true;
            void Separator()
            {
                if (!first)
                    this.Append("\r\n");
                first = false;
            }

            for (var i = 0; i < node.Unions.Count; i++)
            {
                var unionItem = node.Unions[i];
                if (i > 0)
                {
                    Separator();
                    this.Append(unionItem.UnionType == SqlUnionType.UnionAll ? "UNION ALL" : "UNION");
                }
                Separator();
                // Each union member is emitted without its outer parentheses.
                this.suppressDerivedTableParens = true;
                this.TranslateExpression(unionItem.DerivedTable);
            }

            if (wrap)
                this.Append("\r\n)");
        }

        /// <summary>
        ///     <para>
        ///         Translates a standalone SELECT expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateStandaloneSelect(SqlStandaloneSelectExpression node)
        {
            this.Append("(SELECT ");
            this.TranslateSelectColumns(node.SelectList);
            this.Append(")");
        }

        #endregion

        #region DML Translation (UPDATE, DELETE, INSERT)

        /// <summary>
        ///     <para>
        ///         Translates an UPDATE expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateUpdate(SqlUpdateExpression node)
        {
            var alias = this.GetAlias(node.DataSource);
            this.Append("UPDATE ");
            this.Append(alias);
            this.Append("\r\nSET ");

            var count = Math.Min(node.Columns.Count, node.Values.Count);
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                    this.Append(",\r\n\t");
                this.Append(this.GetColumnName(node.Columns[i]));
                this.Append(" = ");
                this.TranslateExpression(node.Values[i]);
            }

            this.Append("\r\n");

            if (node.Outputs.Count > 0)
            {
                this.Append("OUTPUT ");
                for (var i = 0; i < node.Outputs.Count; i++)
                {
                    if (i > 0)
                        this.Append(", ");
                    this.TranslateExpression(node.Outputs[i].ColumnExpression);
                    this.Append(" AS ");
                    this.Append(this.GetColumnAlias(node.Outputs[i].Alias));
                }
                this.Append("\r\n");
            }

            // Source query is emitted bare (no outer parentheses).
            this.suppressDerivedTableParens = true;
            this.TranslateExpression(node.Source);
        }

        /// <summary>Translates a single-row INSERT ... VALUES statement.</summary>
        protected virtual void TranslateInsert(SqlInsertExpression node)
        {
            this.Append("INSERT INTO ");
            this.Append(this.GetQualifiedTableName(node.Table));
            this.Append(" (");
            this.Append(string.Join(", ", node.Columns.Select(this.GetColumnName)));
            this.Append(")\r\n");

            if (node.Outputs.Count > 0)
            {
                this.Append("OUTPUT ");
                for (var i = 0; i < node.Outputs.Count; i++)
                {
                    if (i > 0)
                        this.Append(", ");
                    this.TranslateExpression(node.Outputs[i].ColumnExpression);
                    this.Append(" AS ");
                    this.Append(this.GetColumnAlias(node.Outputs[i].Alias));
                }
                this.Append("\r\n");
            }

            this.Append("VALUES (");
            for (var i = 0; i < node.Values.Count; i++)
            {
                if (i > 0)
                    this.Append(", ");
                this.TranslateExpression(node.Values[i]);
            }
            this.Append(")");
        }

        /// <summary>
        ///     <para>
        ///         Translates a DELETE expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateDelete(SqlDeleteExpression node)
        {
            this.Append("DELETE ");
            this.Append(this.GetAlias(node.DataSourceAlias));
            this.Append("\r\n");
            // Source query is emitted bare (no outer parentheses).
            this.suppressDerivedTableParens = true;
            this.TranslateExpression(node.Source);
        }

        /// <summary>
        ///     <para>
        ///         Translates an INSERT INTO expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateInsertInto(SqlInsertIntoExpression node)
        {
            var selectColumns = node.SelectQuery.SelectColumnCollection.SelectColumns.ToList();
            var propertyWithDbColumnMap = (
                from tableCol in node.TableColumns
                join selectCol in selectColumns on tableCol.ModelPropertyName equals selectCol.Alias
                select new { selectCol.Alias, tableCol.DatabaseColumnName }
            ).ToDictionary(x => x.Alias, x => x.DatabaseColumnName);

            var columns = string.Join(", ", selectColumns.Select(c => this.GetColumnName(propertyWithDbColumnMap[c.Alias])));
            this.Append("INSERT INTO ");
            this.Append(this.GetQualifiedTableName(node.SqlTable));
            this.Append("(");
            this.Append(columns);
            this.Append(")\r\n");
            this.TranslateExpression(node.SelectQuery);
        }

        #endregion

        #region Miscellaneous Translation

        /// <summary>
        ///     <para>
        ///         Translates a SQL fragment expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateFragment(SqlFragmentExpression node)
        {
            this.Append(node.Fragment);
        }

        /// <summary>
        ///     <para>
        ///         Translates a queryable expression.
        ///     </para>
        /// </summary>
        protected virtual void TranslateQueryable(SqlQueryableExpression node)
        {
            this.Append("Queryable: {\r\n");
            this.TranslateExpression(node.Query);
            this.Append("\r\n}");
        }

        #endregion
    }
}
