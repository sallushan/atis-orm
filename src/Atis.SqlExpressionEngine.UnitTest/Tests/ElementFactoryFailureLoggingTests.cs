using System.Data;
using System.Linq.Expressions;

using Atis.Expressions;
using Atis.Orm.Abstractions;
using Atis.Orm.Preprocessing;
using Atis.Orm.Querying;
using Atis.Orm.Services;
using Atis.Orm.SqlServer;
using Atis.Orm.Translation;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.UnitTest.Converters;
using Microsoft.Extensions.Logging;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     When the element factory cannot be built, the SQL is already translated. The consumer must be able to
    ///     see it in the log instead of digging through the engine, and the original exception must still surface.
    /// </summary>
    [TestClass]
    public class ElementFactoryFailureLoggingTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        public void A_failing_element_factory_logs_the_generated_sql_and_rethrows()
        {
            var logger = new CapturingLogger();
            var compiler = CreateCompiler(new ThrowingElementFactoryBuilder(), logger);
            var department = "HR";
            var expression = new Queryable<Employee>(new QueryProvider()).Where(x => x.Department == department).Expression;

            var ex = Assert.ThrowsException<InvalidOperationException>(() => compiler.Compile(expression));

            Assert.AreEqual("boom", ex.Message, "The original exception must surface unchanged.");
            Assert.AreEqual(1, logger.Entries.Count);
            this.TestContext.WriteLine(logger.Entries[0].Message);
            Assert.AreEqual(LogLevel.Error, logger.Entries[0].Level);
            Assert.AreSame(ex, logger.Entries[0].Exception);
            StringAssert.Contains(logger.Entries[0].Message, "SELECT");
            StringAssert.Contains(logger.Entries[0].Message, "[Department]");
            Assert.IsFalse(logger.Entries[0].Message.Contains("HR"), "Parameter values must not be logged.");
        }

        [TestMethod]
        public void Without_a_logger_the_original_exception_still_surfaces()
        {
            var compiler = CreateCompiler(new ThrowingElementFactoryBuilder(), logger: null);
            var expression = new Queryable<Employee>(new QueryProvider()).Where(x => x.Department == "HR").Expression;

            var ex = Assert.ThrowsException<InvalidOperationException>(() => compiler.Compile(expression));
            Assert.AreEqual("boom", ex.Message);
        }

        private static QueryCompiler CreateCompiler(IElementFactoryBuilder elementFactoryBuilder, ILogger logger)
        {
            var expressionEvaluator = new ExpressionEvaluator();
            var reflectionService = new OrmReflectionService();
            var sqlFactory = new SqlExpressionFactory();
            var ormLogger = new Services.Logger();
            var model = new Services.Model(reflectionService);
            var serviceCollection = new object[] { new SqlDataTypeFactory(), sqlFactory, model, new LambdaParameterToDataSourceMapper(), reflectionService, ormLogger, expressionEvaluator };
            var converterServiceProvider = new ExpressionConverterDependencyProviderByCollection(serviceCollection);
            var factoryProvider = new LinqToSqlConverterFactoryProvider(reflectionService, expressionEvaluator, new VariableIdentityProvider(), userProvidedFactories: [new SqlFunctionConverterFactory()]);
            var treeConverter = new LinqToSqlExpressionTreeConverter(converterServiceProvider, factoryProvider);
            var preprocessor = new OrmExpressionPreprocessorProvider(new Services.TestOrmModel(model), reflectionService, expressionEvaluator, plugins: []);
            var linqToSqlConverter = new LinqToSqlConverter(treeConverter, new SqlExpressionPostprocessorProvider(postprocessors: []));
            var dbParameterFactory = new SqlDbParameterFactory(new SqlDbParameterNameGenerator());
            var queryTranslator = new QueryTranslator(preprocessor, linqToSqlConverter, new SqlServerSqlExpressionTranslator(), ormLogger);
            return new QueryCompiler(queryTranslator, new CommandRenderer(dbParameterFactory), dbParameterFactory, elementFactoryBuilder, logger);
        }

        private sealed class ThrowingElementFactoryBuilder : IElementFactoryBuilder
        {
            public Func<IDataReader, object> CreateElementFactory(Expression expression, SqlExpression sqlExpression)
                => throw new InvalidOperationException("boom");

            public ChildAwareElementFactory CreateChildAwareElementFactory(Expression expression, SqlDerivedTableExpression parentQuery, IReadOnlyList<ChildQuery> children)
                => throw new InvalidOperationException("boom");
        }

        private sealed class CapturingLogger : ILogger
        {
            public List<(LogLevel Level, Exception Exception, string Message)> Entries { get; } = new();

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
                => this.Entries.Add((logLevel, exception, formatter(state, exception)));
        }
    }
}
