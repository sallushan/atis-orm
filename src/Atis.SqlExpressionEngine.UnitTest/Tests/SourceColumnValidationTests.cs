using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    [DoNotParallelize]
    public class SourceColumnValidationTests
    {
        private readonly SqlExpressionFactory factory = new SqlExpressionFactory();
        private SelectValidationMode previousMode;

        [TestInitialize]
        public void EnableValidation()
        {
            this.previousMode = SqlSelectExpressionDiagnostics.Mode;
            SqlSelectExpressionDiagnostics.Mode = SelectValidationMode.Throw;
        }

        [TestCleanup]
        public void RestoreValidation()
        {
            SqlSelectExpressionDiagnostics.Mode = this.previousMode;
        }

        [TestMethod]
        [DataRow("EMP_ID", true)]
        [DataRow("EmployeeId", false)]
        public void Join_condition_uses_the_mapped_database_column(string columnName, bool valid)
        {
            var table = this.CreateTable();
            var query = this.factory.CreateSelectQuery(table);
            var joined = query.AddJoin(table, SqlJoinType.Inner);
            var predicate = Equal(Column(joined.DataSourceAlias, columnName), Column(query.DataSources.First().Alias, "EMP_ID"));

            if (valid)
                query.UpdateJoinCondition(joined.DataSourceAlias, predicate);
            else
                AssertUnknownColumn(() => query.UpdateJoinCondition(joined.DataSourceAlias, predicate), columnName);
        }

        [TestMethod]
        [DataRow("EmployeeNumber", true)]
        [DataRow("EMP_ID", false)]
        public void Derived_source_exposes_its_projection_alias(string columnName, bool valid)
        {
            var inner = this.factory.CreateSelectQuery(this.CreateTable());
            inner.ApplyProjection(new SqlMemberInitExpression(new[]
            {
                new SqlMemberAssignment("EmployeeNumber", Column(inner.DataSources.Single().Alias, "EMP_ID"))
            }));
            var outer = this.factory.CreateSelectQuery(this.CreateTable());
            var joined = outer.AddJoin(inner.ToDerivedTable(), SqlJoinType.Inner);
            var predicate = Equal(Column(joined.DataSourceAlias, columnName), Column(outer.DataSources.First().Alias, "EMP_ID"));

            if (valid)
                outer.UpdateJoinCondition(joined.DataSourceAlias, predicate);
            else
                AssertUnknownColumn(() => outer.UpdateJoinCondition(joined.DataSourceAlias, predicate), columnName);
        }

        [TestMethod]
        [DataRow("EMP_ID", true)]
        [DataRow("EmployeeId", false)]
        public void Correlated_column_is_checked_when_enclosing_alias_is_available(string columnName, bool valid)
        {
            var table = this.CreateTable();
            var outer = this.factory.CreateSelectQuery(table);
            var inner = this.factory.CreateSelectQuery(table);
            inner.ApplyWhere(
                Equal(Column(inner.DataSources.Single().Alias, "EMP_ID"), Column(outer.DataSources.Single().Alias, columnName)),
                useOrOperator: false);
            var exists = new SqlExistsExpression(inner.ToDerivedTable());

            if (valid)
                outer.ApplyWhere(exists, useOrOperator: false);
            else
                AssertUnknownColumn(() => outer.ApplyWhere(exists, useOrOperator: false), columnName);
        }

        private SqlTableExpression CreateTable()
            => this.factory.CreateTable(new SqlTable("Employee"), new[] { new TableColumn("EMP_ID", "EmployeeId") });

        private static SqlDataSourceColumnExpression Column(Guid alias, string columnName)
            => new SqlDataSourceColumnExpression(alias, columnName);

        private static SqlBinaryExpression Equal(SqlExpression left, SqlExpression right)
            => new SqlBinaryExpression(left, right, SqlExpressionType.Equal);

        private static void AssertUnknownColumn(Action action, string columnName)
        {
            var exception = Assert.Throws<InvalidOperationException>(action);
            StringAssert.Contains(exception.Message, "[R5-UnknownSourceColumn]");
            StringAssert.Contains(exception.Message, $"column '{columnName}'");
        }
    }
}
