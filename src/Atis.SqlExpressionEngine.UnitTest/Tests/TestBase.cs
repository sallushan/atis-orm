using Atis.Expressions;
using Atis.Orm;
using Atis.SqlExpressionEngine.Abstractions;
using Atis.SqlExpressionEngine.ExpressionConverters;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.UnitTest.Converters;

//using Atis.SqlExpressionEngine.UnitTest.Converters;
using Atis.SqlExpressionEngine.UnitTest.Preprocessors;
using Atis.SqlExpressionEngine.UnitTest.Services;
using System.Diagnostics;


//using Atis.SqlExpressionEngine.UnitTest.Services;
using System.Linq.Expressions;
using Model = Atis.SqlExpressionEngine.UnitTest.Services.Model;

using Atis.Orm.Preprocessing;
using Atis.Orm.Services;
namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    public class DataContext
    {
        public IQueryable<Invoice> Invoices { get; } = new Queryable<Invoice>(new QueryProvider());
    }

    public abstract class TestBase
    {
        protected readonly IQueryProvider queryProvider = new QueryProvider();
        protected readonly DataContext dataContext = new();
        protected readonly Stopwatch stopwatch = new Stopwatch();

        #region base methods
        protected void Test(string testHeading, Expression queryExpression, string expectedResult)
        {
            SqlExpression? result = null;
            Expression updatedQueryExpression = queryExpression;

            try
            {
                result = ConvertExpressionToSqlExpression(queryExpression, out updatedQueryExpression);
            }
            catch
            {
                printExpressions();
                throw;
            }

            //var toStringResult = ObjectGraphVisualizer.Dump(result);
            //Console.WriteLine(toStringResult);

            string resultQuery = null;
            if (result != null)
            {
                var translator = new SqlExpressionTranslator();
                try
                {
                    //if (result is SqlDerivedTableExpression derivedTable)
                    //{
                    //    var sqlQueryShapePrinter = new SqlQueryShapePrinter();
                    //    var shapeInString = sqlQueryShapePrinter.PrintShape(derivedTable.QueryShape, derivedTable.SelectColumnCollection.SelectColumns);
                    //    Console.WriteLine(shapeInString);
                    //}

                    resultQuery = translator.Translate(result);
                }
                catch
                {
                    printExpressions();
                    throw;
                }
                Console.WriteLine($"+++++++++++++++++++++++++ {testHeading} ++++++++++++++++++++++++");
                Console.WriteLine(resultQuery);
                Console.WriteLine("-----------------------------------------------------------------");
            }

            RecordSideBySide(expectedResult, resultQuery, result);
            printExpressions();

            if (expectedResult != null && resultQuery != null)
            {
                ValidateQueryResults(resultQuery, expectedResult);
            }


            void printExpressions()
            {
                Console.WriteLine("Original Expression:");
                Console.WriteLine(ExpressionPrinter.PrintExpression(queryExpression));
                Console.WriteLine("Expression after Preprocessing:");
                Console.WriteLine(ExpressionPrinter.PrintExpression(updatedQueryExpression));
            }

        }

        protected SqlExpression? ConvertExpressionToSqlExpression(Expression queryExpression, out Expression updatedQueryExpression)
        {
            var model = new Model(new ReflectionService());
            updatedQueryExpression = PreprocessExpression(queryExpression, model);
            var sqlDataTypeFactory = new SqlDataTypeFactory();
            var reflectionService = new ReflectionService();
            var parameterMapper = new LambdaParameterToDataSourceMapper();
            var sqlFactory = new SqlExpressionFactory();
            var expressionEvaluator = new ExpressionEvaluator();
            var logger = new Services.Logger();
            var serviceCollection = new object[] { sqlDataTypeFactory, sqlFactory, model, parameterMapper, reflectionService, logger, expressionEvaluator };
            var converterServiceProvider = new ExpressionConverterDependencyProviderByCollection(serviceCollection);
            var factoryProvider = new LinqToSqlConverterFactoryProvider(reflectionService, expressionEvaluator, new VariableIdentityProvider(), userProvidedFactories: [new SqlFunctionConverterFactory(), new Atis.Orm.Functions.SqlWindowConverterFactory(), new Atis.Orm.Functions.SqlFunctionTemplateConverterFactory(), new Atis.Orm.Functions.SqlFunctionConverterFactory()]);
            var treeConverter = new LinqToSqlExpressionTreeConverter(converterServiceProvider, factoryProvider);
            var postProcessorProvider = new SqlExpressionPostprocessorProvider(postprocessors: []);
            var linqToSqlConverter = new LinqToSqlConverter(treeConverter, postProcessorProvider);

            return linqToSqlConverter.Convert(updatedQueryExpression); // Let exception bubble up
        }


        protected Expression PreprocessExpression(Expression expression, IModel model)
        {
            var expressionEvaluator = new ExpressionEvaluator();
            var reflectionService = new ReflectionService();
            var preprocessor = new OrmExpressionPreprocessorProvider(new Services.TestOrmModel(model), reflectionService, expressionEvaluator, plugins: null);
            expression = preprocessor.Preprocess(expression);
            return expression;
        }


        // TEMPORARY (migration): records the old renderer's SQL next to the ORM translators' SQL so the two can be compared.
        private static readonly object RecordLock = new object();
        private static void RecordSideBySide(string expectedOld, string oldRendered, SqlExpression sql)
        {
            var path = Environment.GetEnvironmentVariable("ATIS_RECORD");
            if (string.IsNullOrEmpty(path))
                return;
            string key = "?";
            foreach (var frame in new System.Diagnostics.StackTrace(false).GetFrames() ?? Array.Empty<System.Diagnostics.StackFrame>())
            {
                var m = frame.GetMethod();
                if (m != null && m.GetCustomAttributes(typeof(TestMethodAttribute), true).Length > 0) { key = m.DeclaringType?.Name + "." + m.Name; break; }
            }
            static string FormatParam(object v) => v switch
            {
                null => "null",
                DBNull => "null",
                string s => "'" + s + "'",
                DateTime d => "'" + d.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "'",
                Guid g => "'" + g.ToString() + "'",
                bool b => b ? "1" : "0",
                _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
            };
            string Render(Atis.Orm.Translation.SqlExpressionTranslatorBase t, out string pars)
            {
                try
                {
                    var r = t.Translate(sql);
                    var rendered = new Atis.Orm.Translation.CommandRenderer(new Atis.Orm.SqlServer.SqlDbParameterFactory(new Atis.Orm.SqlServer.SqlDbParameterNameGenerator()))
                        .Render(r.Fragments, p => p.InitialValue);
                    pars = string.Join(";", rendered.DbParameters.Select(p => p.ParameterName + "=" + FormatParam(p.Value)));
                    return rendered.Sql;
                }
                catch (Exception ex) { pars = ""; return "ERROR " + ex.GetType().Name + ": " + ex.Message; }
            }
            var baseSql = Render(new Atis.Orm.Translation.SqlExpressionTranslatorBase(), out var baseParams);
            var msSql = Render(new Atis.Orm.SqlServer.SqlServerSqlExpressionTranslator(new Atis.Orm.SqlServer.SqlServerNaming()), out _);
            string E(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
            lock (RecordLock)
                File.AppendAllText(path, string.Join("\t", key, E(expectedOld), E(oldRendered), E(baseSql), E(baseParams), E(msSql)) + "\n");
        }

        public static void ValidateQueryResults(string convertedQuery, string expectedQuery)
        {
            convertedQuery = SimplifyQuery(convertedQuery);
            expectedQuery = SimplifyQuery(expectedQuery);
            if (string.Compare(convertedQuery, expectedQuery, true) != 0)
            {
                Console.ForegroundColor = ConsoleColor.White;
                Console.BackgroundColor = ConsoleColor.Red;
                Console.Error.WriteLine("ERROR: Converted query is not as expected.");
                Console.ResetColor();
                Assert.Fail("Query is not matching");
            }
        }

        private static string SimplifyQuery(string query)
        {
            query = query.Trim();
            if (query.StartsWith("("))
                query = query.Substring(1, query.Length - 2);
            query = query.Trim();
            query = query.Replace("\r\n", "").Replace("\r", "").Replace("\n", " ").Replace("\t", "").Replace(" ", "").ToLower();
            //while (query.Contains("  "))
            //{
            //    query = query.Replace("  ", " ");
            //}
            return query;
        }
        #endregion
    }
}
