namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class SelectManyTests : TestBase
    {

        [TestMethod]
        public void SelectMany_simple_should_translate_cross_join()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = employees
                .SelectMany(e => employeeDegrees)
                ;
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Degree AS Degree, t1.University AS University
FROM Employee AS t2
CROSS JOIN EmployeeDegree AS t1");
        }

        [TestMethod]
        public void SelectMany_with_sub_query_having_custom_projection_should_translate_to_cross_apply_on_sub_query()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = employees
                .SelectMany(e => employeeDegrees.Where(x => x.EmployeeId == e.EmployeeId).Select(x => new { x.EmployeeId, x.Degree }))
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Degree AS Degree
FROM Employee AS t2
INNER JOIN (
SELECT t3.EmployeeId AS EmployeeId, t3.Degree AS Degree
FROM EmployeeDegree AS t3
) AS t1 ON (t1.EmployeeId = t2.EmployeeId)");
        }

        [TestMethod]
        public void SelectMany_with_multiple_children_navigation_selected_should_translate_to_inner_join()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .SelectMany(e => e.NavDegrees)
                ;
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Degree AS Degree, t1.University AS University
FROM Employee AS t2
INNER JOIN EmployeeDegree AS t1 ON (t2.EmployeeId = t1.EmployeeId)");
        }

        [TestMethod]
        public void SelectMany_children_navigation_selected_then_Where_OrderBy_Select_should_translate_into_inner_join_with_later_operations_applied_on_child()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .SelectMany(e => e.NavDegrees)
                .Where(x => x.Degree == "!23")
                .OrderBy(x => x.University)
                .Select(x => new { x.Degree, x.University })
                ;
                return q;
            },
                @"
SELECT t1.Degree AS Degree, t1.University AS University
FROM Employee AS t2
INNER JOIN EmployeeDegree AS t1 ON (t2.EmployeeId = t1.EmployeeId)
WHERE (t1.Degree = @p0)
ORDER BY t1.University ASC");
        }

        [TestMethod]
        public void SelectMany_children_navigation_selected_with_projection_parameter_used_should_translate_into_inner_join_with_custom_projection()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .SelectMany(e => e.NavDegrees, (e, ed) => new { e.EmployeeId, e.Name, ed.Degree, ed.University })
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)");
        }

        [TestMethod]
        public void SelectMany_with_sub_query_having_Where_and_custom_projection_parameter_used_should_translate_into_inner_join_with_custom_projection()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();

                var q = employees
                .SelectMany(e => employeeDegrees.Where(x => x.EmployeeId == e.EmployeeId), (e, ed) => new { e.EmployeeId, e.Name, ed.Degree, ed.University })
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t2.EmployeeId = t1.EmployeeId)");
        }

    }
}
