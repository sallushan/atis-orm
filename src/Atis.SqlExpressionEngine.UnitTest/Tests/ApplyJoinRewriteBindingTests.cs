using Atis.Orm.Translation;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class ApplyJoinRewriteBindingTests
    {
        [TestMethod]
        public void Rewritten_apply_keeps_the_column_alias_used_by_the_parent()
        {
            var factory = new SqlExpressionFactory();
            var table = factory.CreateTable(new SqlTable("Employee"),
                new[] { new TableColumn("EMP_ID", "EmployeeId") });
            var outer = factory.CreateSelectQuery(table);
            var inner = factory.CreateSelectQuery(table);
            var outerKey = new SqlDataSourceColumnExpression(outer.DataSources.Single().Alias, "EMP_ID");
            var innerKey = new SqlDataSourceColumnExpression(inner.DataSources.Single().Alias, "EMP_ID");
            inner.ApplyWhere(new SqlBinaryExpression(innerKey, outerKey, SqlExpressionType.Equal), useOrOperator: false);

            var apply = outer.AddJoin(inner.ToDerivedTable(), SqlJoinType.OuterApply);
            outer.ApplyProjection(new SqlDataSourceColumnExpression(apply.DataSourceAlias, "EmployeeId"));
            var parent = outer.ToDerivedTable();

            var rewritten = new ApplyJoinRewriter().Rewrite(parent, parent.Joins.Single());

            Assert.AreEqual(SqlJoinType.Left, rewritten.JoinType);
            var derived = (SqlDerivedTableExpression)rewritten.QuerySource;
            var projection = derived.SelectColumnCollection.SelectColumns.Single();
            Assert.AreEqual("EmployeeId", projection.Alias);
            Assert.AreEqual("EMP_ID", ((SqlDataSourceColumnExpression)projection.ColumnExpression).ColumnName);
            var joinKey = (SqlDataSourceColumnExpression)((SqlBinaryExpression)rewritten.JoinCondition).Left;
            Assert.AreEqual(rewritten.Alias, joinKey.DataSourceAlias);
            Assert.AreEqual(projection.Alias, joinKey.ColumnName);
            Assert.AreEqual(joinKey, parent.SelectColumnCollection.SelectColumns.Single().ColumnExpression);
        }
    }
}
