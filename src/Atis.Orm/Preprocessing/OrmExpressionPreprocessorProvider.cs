using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;

namespace Atis.Orm.Preprocessing
{
    public class OrmExpressionPreprocessorProvider : IExpressionPreprocessorProvider
    {

        private readonly int maxIterations;
        protected List<IExpressionPreprocessor> ExpressionPreprocessors { get; } = new List<IExpressionPreprocessor>();

        public OrmExpressionPreprocessorProvider(Atis.Orm.Abstractions.IOrmModel model, IReflectionService reflectionService, IExpressionEvaluator expressionEvaluator, IEnumerable<IExpressionPreprocessor> plugins, int maxIterations = 50) 
        {
            this.maxIterations = maxIterations;

            if (plugins != null && plugins.Any())
                this.ExpressionPreprocessors.AddRange(plugins);

            var navigateToManyPreprocessor = new NavigateToManyPreprocessor(model);
            var navigateToOnePreprocessor = new NavigateToOnePreprocessor(model);
            var queryVariablePreprocessor = new QueryVariableReplacementPreprocessor();
            var queryRootNormalizationPreprocessor = new QueryRootNormalizationPreprocessor();
            var calculatedPropertyReplacementPreprocessor = new OrmCalculatedPropertyPreprocessor(model);
            var specificationPreprocessor = new SpecificationCallRewriterPreprocessor(reflectionService, expressionEvaluator);
            var convertPreprocessor = new ConvertExpressionReplacementPreprocessor();
            var allToAnyRewriterPreprocessor = new AllToAnyRewriterPreprocessor();
            var groupLambdaRewriterPreprocessor = new GroupLambdaRewriterPreprocessor();
            var nullSafeNegationPreprocessor = new NullSafeNegationPreprocessor();
            var inValuesReplacementPreprocessor = new InValuesExpressionReplacementPreprocessor(expressionEvaluator);
            var methodInterfaceTypeReplacementPreprocessor = new QueryMethodGenericTypeReplacementPreprocessor(reflectionService);
            var navigationEqualityPreprocessor = new NavigationNullEqualityPreprocessor(model, reflectionService);
            var whereBuilderRewriterPreprocessor = new WhereBuilderRewriterPreprocessor();
            var contextualValuePreprocessor = new ContextualValueRewriterPreprocessor(model);
            var expressionMacroPreprocessor = new ExpressionMacroPreprocessor();
            var queryFilterPreprocessor = new QueryFilterPreprocessor(model);
            var spanContainsRewriterPreprocessor = new SpanContainsRewriterPreprocessor();

            this.ExpressionPreprocessors.AddRange(new IExpressionPreprocessor[]
            {
                // First: every later preprocessor then only sees the plain Enumerable.Contains shape (C# 14 span binding).
                spanContainsRewriterPreprocessor,
                queryVariablePreprocessor,
                queryRootNormalizationPreprocessor,
                expressionMacroPreprocessor,
                methodInterfaceTypeReplacementPreprocessor, 
                navigateToManyPreprocessor, 
                navigateToOnePreprocessor, 
                calculatedPropertyReplacementPreprocessor, 
                specificationPreprocessor, 
                convertPreprocessor, 
                allToAnyRewriterPreprocessor,
                // groups.Count(g => ...) -> groups.Where(g => ...).Count(), so g is read as a group
                groupLambdaRewriterPreprocessor,
                // !(x > 0) -> x <= 0 || x == null, so a negation keeps the NULL rows as C# does
                nullSafeNegationPreprocessor,
                inValuesReplacementPreprocessor,
                navigationEqualityPreprocessor,
                whereBuilderRewriterPreprocessor,
                contextualValuePreprocessor,
                // Last: it has to see the tables the navigation preprocessors above create, which only exist after their pass.
                queryFilterPreprocessor
            });
        }

        /// <inheritdoc />
        public Expression Preprocess(Expression expression)
        {
            bool expressionChanged;
            int iterations = 0;

            do
            {
                expressionChanged = false;

                foreach (var postProcessor in this.ExpressionPreprocessors)
                {
                    postProcessor.Initialize();
                    var newSqlExpression = postProcessor.Preprocess(expression);

                    if (newSqlExpression != expression)
                    {
                        expression = newSqlExpression;
                        expressionChanged = true;
                    }
                }

                iterations++;

                if (iterations >= this.maxIterations)
                {
                    throw new PreprocessingThresholdExceededException(this.maxIterations);
                }

            } while (expressionChanged);

            return expression;
        }
    }
}
