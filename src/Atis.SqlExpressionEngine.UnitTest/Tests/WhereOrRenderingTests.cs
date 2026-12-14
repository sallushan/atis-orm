using Atis.Orm;
using Atis.SqlExpressionEngine;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    using Employee = Atis.SqlExpressionEngine.UnitTest.TestEntities.Employee;

    /// <summary>
    ///     How the real SQL writer groups <c>WhereOr</c>. The conditions are ANDed together except that each
    ///     <c>WhereOr</c> joins the condition before it, so a run of them is one parenthesised group. AND binds
    ///     tighter than OR, so without the group <c>a AND b OR c AND d</c> would mean <c>(a AND b) OR (c AND d)</c>
    ///     and return the wrong rows. No database is touched: only the SQL text is read.
    /// </summary>
    [TestClass]
    public class WhereOrRenderingTests
    {
        private static string Sql(Func<OrmDbContext, IQueryable<int>> query)
        {
            using var db = new OrmDbContext();
            return System.Text.RegularExpressions.Regex.Replace(db.TranslateToSql(query(db)), @"\s+", " ").Replace("[", "").Replace("]", "").Trim();
        }

        [TestMethod]
        public void A_run_of_WhereOr_is_one_group_inside_the_surrounding_ANDs()
        {
            var sql = Sql(db => db.CreateQuery<Employee>()
                                  .Where(x => x.IsActive)
                                  .Where(x => x.DepartmentId == 1)
                                  .WhereOr(x => x.DepartmentId == 2)
                                  .WhereOr(x => x.DepartmentId == 3)
                                  .Where(x => x.Salary > 0)
                                  .Select(x => x.EmployeeId));

            StringAssert.Contains(sql,
                "WHERE (t1.IsActive = 1) AND ((t1.DepartmentId = @p0) OR (t1.DepartmentId = @p1) OR (t1.DepartmentId = @p2)) AND (t1.Salary > @p3)");
        }

        [TestMethod]
        public void A_WhereOr_right_after_the_first_condition_groups_those_two()
        {
            var sql = Sql(db => db.CreateQuery<Employee>()
                                  .Where(x => x.DepartmentId == 1)
                                  .WhereOr(x => x.DepartmentId == 2)
                                  .Select(x => x.EmployeeId));

            StringAssert.Contains(sql, "WHERE ((t1.DepartmentId = @p0) OR (t1.DepartmentId = @p1))");
        }

        [TestMethod]
        public void Without_WhereOr_the_conditions_are_plain_ANDs()
        {
            var sql = Sql(db => db.CreateQuery<Employee>()
                                  .Where(x => x.DepartmentId == 1)
                                  .Where(x => x.IsActive)
                                  .Select(x => x.EmployeeId));

            StringAssert.Contains(sql, "WHERE (t1.DepartmentId = @p0) AND (t1.IsActive = 1)");
        }
    }
}
