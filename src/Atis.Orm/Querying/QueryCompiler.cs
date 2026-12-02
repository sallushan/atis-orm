using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Linq.Expressions;

using Atis.Orm.Abstractions;
using Atis.Orm.Services;
using Atis.Orm.Translation;
using Microsoft.Extensions.Logging;
namespace Atis.Orm.Querying
{
    public class QueryCompiler : IQueryCompiler
    {
        private readonly IQueryTranslator queryTranslator;
        private readonly ICommandRenderer commandRenderer;
        private readonly IDbParameterFactory dbParameterFactory;
        private readonly IElementFactoryBuilder elementFactoryBuilder;
        private readonly ILogger logger;

        public QueryCompiler(IQueryTranslator queryTranslator, ICommandRenderer commandRenderer, IDbParameterFactory dbParameterFactory, IElementFactoryBuilder elementFactoryBuilder, ILogger logger = null)
        {
            this.logger = logger;
            this.queryTranslator = queryTranslator;
            this.commandRenderer = commandRenderer;
            this.dbParameterFactory = dbParameterFactory;
            this.elementFactoryBuilder = elementFactoryBuilder;
        }

        public ICompiledQuery Compile(Expression expression)
        {
            if (expression is null)
                throw new ArgumentNullException(nameof(expression));

            // On the ORIGINAL tree — the one values are re-extracted from on a cache hit — and once per cache
            // miss rather than per execution. Without it a duplicated parameter name compiles and returns
            // correct rows the first time (each node keeps its own translation-time value) and only throws
            // once the query is served from cache.
            NamedParameterValidator.Validate(expression);


            var queryTranslationResult = this.queryTranslator.Translate(expression);
            if (queryTranslationResult.Children.Count > 0)
                return this.CompileWithChildren(expression, queryTranslationResult);

            var isNonQuery = (queryTranslationResult.SqlExpression is SqlUpdateExpression sqlUpdate && sqlUpdate.Outputs.Count == 0)
                                || (queryTranslationResult.SqlExpression is SqlInsertExpression sqlInsert && sqlInsert.Outputs.Count == 0)
                                || queryTranslationResult.SqlExpression is SqlInsertIntoExpression
                                || queryTranslationResult.SqlExpression is SqlDeleteExpression;
            Func<IDataReader, object> elementFactory = null;
            if (!isNonQuery)
                elementFactory = this.CreateElementFactory(expression, queryTranslationResult);
            return this.CreateCompiledQuery(queryTranslationResult.SqlTranslation, isNonQuery, elementFactory);
        }

        private ICompiledQuery CreateCompiledQuery(SqlTranslationResult translation, bool isNonQuery, Func<IDataReader, object> elementFactory)
        {
            // The shape is decided once, here: a query whose SQL text depends on the values (an expandable
            // collection, an optional term that can be dropped, or a comparison against a value that could be
            // null) must re-render per execution; everything else renders its SQL a single time and only
            // rebinds parameters.
            ICompiledQuery compiledQuery = translation.RequiresPerExecutionRendering
                ? new ExpandableCompiledQuery(translation, this.commandRenderer, isNonQuery, elementFactory)
                : (ICompiledQuery)new SimpleCompiledQuery(translation, this.commandRenderer, this.dbParameterFactory, isNonQuery, elementFactory);
            return compiledQuery;
        }

        /// <summary>
        ///     A query with child collections is several statements: the main query and one query per child collection.
        ///     Each is compiled like any other query, the child ones with a factory that reads a child row.
        /// </summary>
        private ICompiledQuery CompileWithChildren(Expression expression, QueryTranslationResult queryTranslationResult)
        {
            var parentQuery = queryTranslationResult.SqlExpression as SqlDerivedTableExpression
                                ??
                                throw new InvalidOperationException($"A query with child collections must be a {nameof(SqlDerivedTableExpression)}, but it is '{queryTranslationResult.SqlExpression.GetType().Name}'.");
            var childQueries = queryTranslationResult.Children.Select(x => x.ChildQuery).ToArray();
            ChildAwareElementFactory factory;
            try
            {
                factory = this.elementFactoryBuilder.CreateChildAwareElementFactory(expression, parentQuery, childQueries);
            }
            catch (Exception ex)
            {
                var all = new[] { queryTranslationResult.SqlTranslation }
                            .Concat(queryTranslationResult.Children.Select(x => x.Translation))
                            .ToArray();
                this.LogElementFactoryFailure(ex, all);
                throw;
            }

            var parent = this.CreateCompiledQuery(queryTranslationResult.SqlTranslation, isNonQuery: false, elementFactory: null);
            var children = new ICompiledQuery[childQueries.Length];
            for (var i = 0; i < children.Length; i++)
            {
                var rowFactory = factory.ChildRowFactories[i];
                children[i] = rowFactory is null
                                ? null
                                : this.CreateCompiledQuery(queryTranslationResult.Children[i].Translation, isNonQuery: false, elementFactory: rowFactory);
            }
            return new ChildAwareCompiledQuery(parent, children, factory.ParentFactory);
        }

        private Func<IDataReader, object> CreateElementFactory(Expression expression, QueryTranslationResult queryTranslationResult)
        {
            var sqlExpression = queryTranslationResult.SqlExpression;
            try
            {
                return this.elementFactoryBuilder.CreateElementFactory(expression, sqlExpression);
            }
            catch (Exception ex)
            {
                this.LogElementFactoryFailure(ex, queryTranslationResult.SqlTranslation);
                throw;
            }
        }

        /// <summary>
        ///     The SQL was already produced when the element factory failed, and it is the first thing needed to
        ///     understand why: without it the consumer has to dig through the engine to see what was generated.
        ///     Uses a plain text join of the fragments - not the renderer - so a renderer problem cannot hide it.
        ///     Parameter values are left out.
        /// </summary>
        private void LogElementFactoryFailure(Exception ex, params SqlTranslationResult[] translations)
        {
            if (this.logger is null || !this.logger.IsEnabled(LogLevel.Error))
                return;
            try
            {
                var sql = string.Join(Environment.NewLine + "-- next statement --" + Environment.NewLine,
                                      translations.Select(x => FragmentDiagnosticText.Describe(x.Fragments)));
                this.logger.LogError(ex, "Could not create the element factory (the SQL itself was translated). Generated SQL:{NewLine}{Sql}", Environment.NewLine, sql);
            }
            catch
            {
                // Logging must never replace the real exception.
            }
        }
    }
}
