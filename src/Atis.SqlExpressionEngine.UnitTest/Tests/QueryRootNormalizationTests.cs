using Atis.Expressions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Preprocessors;
using Atis.SqlExpressionEngine.UnitTest.Services;
using System.Linq.Expressions;
using Model = Atis.SqlExpressionEngine.UnitTest.Services.Model;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     After preprocessing, a query root is a <see cref="QueryRootExpression"/> and nothing else: no
    ///     <c>DataSet</c> call, no <c>Table</c> call, no constant queryable.
    /// </summary>
    [TestClass]
    public class QueryRootNormalizationTests : TestBase
    {
        private sealed class RootCensus : ExpressionVisitor
        {
            public int QueryRoots;
            public int LeftoverDataSetCalls;
            public int LeftoverTableCalls;
            public int LeftoverQueryableConstants;

            protected override Expression VisitExtension(Expression node)
            {
                if (node is QueryRootExpression)
                {
                    this.QueryRoots++;
                    return node;
                }
                return base.VisitExtension(node);
            }

            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                if (node.Method.DeclaringType == typeof(QueryExtensions))
                {
                    if (node.Method.Name == nameof(QueryExtensions.DataSet)) this.LeftoverDataSetCalls++;
                    if (node.Method.Name == nameof(QueryExtensions.Table)) this.LeftoverTableCalls++;
                }
                return base.VisitMethodCall(node);
            }

            protected override Expression VisitConstant(ConstantExpression node)
            {
                if (node.Value is IQueryable) this.LeftoverQueryableConstants++;
                return base.VisitConstant(node);
            }
        }

        private RootCensus CountRoots(Expression expression)
        {
            var model = new Model(new ReflectionService());
            var preprocessed = this.PreprocessExpression(expression, model);
            var census = new RootCensus();
            census.Visit(preprocessed);
            return census;
        }

        private static void AssertOnlyQueryRoots(RootCensus census, int expectedRoots)
        {
            Assert.AreEqual(expectedRoots, census.QueryRoots, "query roots");
            Assert.AreEqual(0, census.LeftoverDataSetCalls, "DataSet calls left");
            Assert.AreEqual(0, census.LeftoverTableCalls, "Table calls left");
            Assert.AreEqual(0, census.LeftoverQueryableConstants, "queryable constants left");
        }

        [TestMethod]
        public void DataSet_call_becomes_a_query_root()
        {
            var q = queryProvider.DataSet<Employee>().Where(x => x.Name == "a");
            AssertOnlyQueryRoots(this.CountRoots(q.Expression), 1);
        }

        [TestMethod]
        public void Queryable_object_becomes_a_query_root()
        {
            var q = new Queryable<Employee>(queryProvider).Where(x => x.Name == "a");
            AssertOnlyQueryRoots(this.CountRoots(q.Expression), 1);
        }

        [TestMethod]
        public void Queryable_held_in_a_property_becomes_a_query_root()
        {
            var q = dataContext.Invoices.Where(x => x.InvoiceId != null);
            AssertOnlyQueryRoots(this.CountRoots(q.Expression), 1);
        }

        [TestMethod]
        public void Table_sources_in_From_become_query_roots()
        {
            var q = queryProvider.From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() });
            AssertOnlyQueryRoots(this.CountRoots(q.Expression), 2);
        }

        [TestMethod]
        public void Sources_in_a_join_and_in_a_subquery_are_all_normalized()
        {
            var degrees = queryProvider.DataSet<EmployeeDegree>();
            var q = queryProvider.DataSet<Employee>()
                .Where(e => queryProvider.DataSet<EmployeeDegree>().Any(d => d.EmployeeId == e.EmployeeId))
                .LeftJoin(degrees, (e, d) => new { e, d }, j => j.e.EmployeeId == j.d.EmployeeId);
            AssertOnlyQueryRoots(this.CountRoots(q.Expression), 3);
        }

        [TestMethod]
        public void Normalizing_twice_changes_nothing()
        {
            var q = queryProvider.From(() => new { e = QueryExtensions.Table<Employee>(), d = queryProvider.DataSet<EmployeeDegree>().Schema() });
            var once = new QueryRootNormalizationPreprocessor().Preprocess(q.Expression);
            var twice = new QueryRootNormalizationPreprocessor().Preprocess(once);
            Assert.AreSame(once, twice);
        }

        [TestMethod]
        public void Table_form_and_DataSet_Schema_form_give_the_same_sql()
        {
            // Both spellings of "these two tables side by side" have to give the same SQL.
            SqlAssert.Query(db => db.Source().From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() }),
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId, t2.RowId AS RowId_1, t2.EmployeeId AS EmployeeId_1, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
CROSS JOIN EmployeeDegree AS t2");
            SqlAssert.Query(db => db.Source().From(() => new { e = db.CreateQuery<Employee>().Schema(), ed = db.CreateQuery<EmployeeDegree>().Schema() }),
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId, t2.RowId AS RowId_1, t2.EmployeeId AS EmployeeId_1, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
CROSS JOIN EmployeeDegree AS t2");
        }
    }
}
