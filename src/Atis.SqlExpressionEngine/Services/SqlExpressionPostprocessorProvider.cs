using Atis.Expressions;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.Exceptions;
using Atis.SqlExpressionEngine.SqlExpressions;
using System.Collections.Generic;

namespace Atis.SqlExpressionEngine.Services
{
    public class SqlExpressionPostprocessorProvider : ISqlExpressionPostprocessorProvider
    {
        private readonly int maxIterations;
        protected List<ISqlExpressionPostprocessor> PostProcessors { get; } = new List<ISqlExpressionPostprocessor>();
        public SqlExpressionPostprocessorProvider(IEnumerable<ISqlExpressionPostprocessor> postprocessors, int maxIterations = 50)
        {
            if (postprocessors != null)
                this.PostProcessors.AddRange(postprocessors);
            //this.PostProcessors.Add(new CteFixPostprocessor());
            //this.PostProcessors.Add(new CteCrossJoinPostprocessor(sqlFactory));
            this.maxIterations = maxIterations;
        }

        /// <summary>
        ///     Runs every postprocessor again and again until a whole pass changes nothing.
        /// </summary>
        /// <remarks>
        ///     <c>maxIterations</c> is the number of passes allowed, the last quiet pass included: with 3,
        ///     two changing passes and a third that changes nothing succeed. The limit is only hit when a pass
        ///     still changed the expression and no pass is left to confirm that it settled.
        /// </remarks>
        public SqlExpression Postprocess(SqlExpression sqlExpression)
        {
            bool expressionChanged;
            int iterations = 0;

            while (true)
            {
                expressionChanged = false;

                foreach (var postProcessor in this.PostProcessors)
                {
                    postProcessor.Initialize();
                    var newSqlExpression = postProcessor.Postprocess(sqlExpression);

                    if (newSqlExpression != sqlExpression)
                    {
                        sqlExpression = newSqlExpression;
                        expressionChanged = true;
                    }
                }

                iterations++;

                // Check "settled" first: a quiet pass is the success case, even when it is the last one allowed.
                if (!expressionChanged)
                {
                    return sqlExpression;
                }

                if (iterations >= this.maxIterations)
                {
                    throw new PostprocessingThresholdExceededException(this.maxIterations);
                }
            }
        }
    }
}
