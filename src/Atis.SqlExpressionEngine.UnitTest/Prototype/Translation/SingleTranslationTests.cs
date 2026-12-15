using Atis.SqlExpressionEngine;

namespace Atis.SqlExpressionEngine.UnitTest.Prototype
{
    using Employee = Atis.SqlExpressionEngine.UnitTest.TestEntities.Employee;

    /// <summary>
    ///     Layer 1 prototype: the same behaviours as the old <c>SingleTranslationTests</c>, written with
    ///     <see cref="SqlAssert"/> instead of <c>TestBase</c> + the test-only translator.
    /// </summary>
    [TestClass]
    public class SingleTranslationTests
    {
        private const string AllEmployeeColumns =
            "t1.EmployeeId AS EmployeeId, t1.FirstName AS FirstName, t1.LastName AS LastName, t1.Email AS Email, " +
            "t1.HireDate AS HireDate, t1.Salary AS Salary, t1.DepartmentId AS DepartmentId, t1.ManagerId AS ManagerId, " +
            "t1.IsActive AS IsActive, t1.CreatedDate AS CreatedDate, t1.ModifiedDate AS ModifiedDate";

        [TestMethod]
        public void Take_limits_the_rows()
        {
            SqlAssert.Query(db => db.CreateQuery<Employee>().Take(5),
                $"SELECT TOP (5) {AllEmployeeColumns} FROM Employee AS t1");
        }

        [TestMethod]
        public void Single_takes_top_2()
        {
            SqlAssert.Call(db => db.CreateQuery<Employee>().Single(),
                $"SELECT TOP (2) {AllEmployeeColumns} FROM Employee AS t1");
        }

        [TestMethod]
        public void Single_with_predicate_filters_then_takes_top_2()
        {
            SqlAssert.Call(db => db.CreateQuery<Employee>().Single(x => x.EmployeeId == 5),
                $"SELECT TOP (2) {AllEmployeeColumns} FROM Employee AS t1 WHERE (t1.EmployeeId = @p0)");
        }

        [TestMethod]
        public void SingleOrDefault_is_the_same_statement_as_Single()
        {
            SqlAssert.Call(db => db.CreateQuery<Employee>().SingleOrDefault(x => x.EmployeeId == 5),
                $"SELECT TOP (2) {AllEmployeeColumns} FROM Employee AS t1 WHERE (t1.EmployeeId = @p0)");
        }

        [TestMethod]
        public void Single_after_Select_reads_the_scalar_column()
        {
            SqlAssert.Call(db => db.CreateQuery<Employee>().Select(x => x.EmployeeId).Single(),
                "SELECT TOP (2) t1.EmployeeId AS Col1 FROM Employee AS t1");
        }

        [TestMethod]
        public void First_after_OrderBy_takes_top_1()
        {
            SqlAssert.Call(db => db.CreateQuery<Employee>().OrderBy(x => x.EmployeeId).Select(x => x.EmployeeId).First(),
                "SELECT TOP (1) t1.EmployeeId AS Col1 FROM Employee AS t1 ORDER BY t1.EmployeeId ASC");
        }


        [TestMethod]
        public void A_boolean_expression_is_where_SQL_Server_differs_from_the_base_dialect()
        {
            SqlAssert.Query(db => db.CreateQuery<Employee>().Select(x => new { x.EmployeeId, Big = x.Salary > 100 }),
                "SELECT t1.EmployeeId AS EmployeeId, CASE WHEN (t1.Salary > @p0) THEN 1 ELSE 0 END AS Big FROM Employee AS t1",
                sqlServer: "SELECT t1.EmployeeId AS EmployeeId, CASE WHEN (t1.Salary > @p0) THEN cast(1 as bit) ELSE cast(0 as bit) END AS Big FROM Employee AS t1");
        }


        [TestMethod]
        public void WhereOr_groups_its_run_so_the_AND_conditions_around_it_stay_outside()
        {
            // AND binds tighter than OR. Without the group this would read: a AND b OR c OR d AND e.
            SqlAssert.Query(db => db.CreateQuery<Employee>()
                               .Where(x => x.FirstName.StartsWith("A"))
                               .Where(x => x.DepartmentId == 1)
                               .WhereOr(x => x.DepartmentId == 2)
                               .WhereOr(x => x.DepartmentId == 3)
                               .Where(x => x.IsActive)
                               .Select(x => x.EmployeeId),
                "SELECT t1.EmployeeId AS Col1 FROM Employee AS t1 " +
                "WHERE (t1.FirstName LIKE @p0 + '%') AND ((t1.DepartmentId = @p1) OR (t1.DepartmentId = @p2) OR (t1.DepartmentId = @p3)) AND (t1.IsActive = 1)");
        }

        [TestMethod]
        public void A_wrong_expectation_names_the_dialect_that_failed()
        {
            // Proves the failure message is usable: both dialects are wrong here, and both are reported.
            var ex = Assert.Throws<AssertFailedException>(() =>
                SqlAssert.Query(db => db.CreateQuery<Employee>().Take(5), "SELECT 1"));
            StringAssert.Contains(ex.Message, "[Base]");
            StringAssert.Contains(ex.Message, "[SqlServer]");
        }
    }
}
