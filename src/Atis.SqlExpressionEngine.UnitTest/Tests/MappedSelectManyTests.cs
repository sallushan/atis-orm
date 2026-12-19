using Atis.Orm.Annotations;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class MappedSelectManyTests : TestBase
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void SelectMany_navigation_joins_on_the_mapped_employee_id(bool projectKey)
        {
            var employees = new Queryable<EmployeeWithMappedDegrees>(this.queryProvider);
            IQueryable query = projectKey
                ? employees.SelectMany(employee => employee.Degrees.Select(degree => new { ForeignKey = degree.EmployeeId }))
                : employees.SelectMany(employee => employee.Degrees);

            var result = (SqlDerivedTableExpression)this.ConvertExpressionToSqlExpression(query.Expression, out _);
            var join = result.Joins.Single();
            Assert.AreEqual(SqlJoinType.Inner, join.JoinType);
            var predicate = (SqlBinaryExpression)join.JoinCondition;
            Assert.AreEqual(SqlExpressionType.Equal, predicate.NodeType);
            var employeeKey = (SqlDataSourceColumnExpression)predicate.Left;
            Assert.AreEqual(result.FromSource.Alias, employeeKey.DataSourceAlias);
            Assert.AreEqual("EmployeeId", employeeKey.ColumnName);
            var degreeKey = (SqlDataSourceColumnExpression)predicate.Right;
            Assert.AreEqual(join.Alias, degreeKey.DataSourceAlias);

            if (projectKey)
            {
                var derived = (SqlDerivedTableExpression)join.QuerySource;
                Assert.AreEqual("ForeignKey", degreeKey.ColumnName);
                var projection = derived.SelectColumnCollection.SelectColumns.Single(column => column.Alias == degreeKey.ColumnName);
                degreeKey = (SqlDataSourceColumnExpression)projection.ColumnExpression;
                Assert.AreEqual(derived.FromSource.Alias, degreeKey.DataSourceAlias);
                Assert.IsInstanceOfType<SqlTableExpression>(derived.FromSource.QuerySource);
            }
            else
            {
                Assert.IsInstanceOfType<SqlTableExpression>(join.QuerySource);
            }

            Assert.AreEqual("EMP_ID", degreeKey.ColumnName);
        }

        [DbTable]
        public class EmployeeWithMappedDegrees
        {
            public string EmployeeId { get; set; }

            [NavigationLink(NavigationType.ToChildren, nameof(EmployeeId), nameof(EmployeeDegreeWithMapping.EmployeeId))]
            public IQueryable<EmployeeDegreeWithMapping> Degrees { get; set; }
        }

        [DbTable]
        public class EmployeeDegreeWithMapping
        {
            [DbColumn("EMP_ID")]
            public string EmployeeId { get; set; }
        }
    }
}
