namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class ComplexProjectionTests : TestBase
    {

        [TestMethod]
        public void Multiple_data_sources_with_full_data_source_selected_in_nested_anonymous_type_along_with_normal_columns()
        {
            SqlAssert.Query(db => db.Source().From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() })
                            .LeftJoin(x => x.ed, x => x.e.EmployeeId == x.ed.EmployeeId)
                            .LeftJoin(db.CreateQuery<Employee>(), (o, j) => new { o, m = j }, n => n.o.e.ManagerId == n.m.EmployeeId)
                            .Select(x => new { FullDetail = new { Employee = x.o.e, x.o.e.Name }, x.o.ed.RowId, x.m })
                            .Select(x => new { x.FullDetail.Employee.RowId, x.FullDetail.Employee.Name, EmployeeDegreeRowId = x.RowId, ManagerName = x.m.Name }),
                @"
SELECT t1.RowId AS RowId, t1.Name AS Name, t1.RowId_1 AS EmployeeDegreeRowId, t1.Name_2 AS ManagerName
FROM (
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId, t2.Name AS Name_1, t3.RowId AS RowId_1, t4.RowId AS RowId_2, t4.EmployeeId AS EmployeeId_1, t4.Name AS Name_2, t4.Department AS Department_1, t4.ManagerId AS ManagerId_1
FROM Employee AS t2
LEFT JOIN EmployeeDegree AS t3 ON (t2.EmployeeId = t3.EmployeeId)
LEFT JOIN Employee AS t4 ON (t2.ManagerId = t4.EmployeeId)
) AS t1");
        }

        private class MultiLevelResult
        {
            public Employee Employee { get; set; }
            public EmployeeDegree EmployeeDegree { get; set; }
        }

        [TestMethod]
        public void Multiple_data_sources_with_full_data_source_selected_using_DTO_type_then_again_selected_fields_from_DTO()
        {
            SqlAssert.Query(db => db.Source().From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() })
                            .LeftJoin(x => x.ed, x => x.e.EmployeeId == x.ed.EmployeeId)
                            .LeftJoin(db.CreateQuery<Employee>(), (o, j) => new { o, m = j }, n => n.o.e.ManagerId == n.m.EmployeeId)
                            .Select(x => new MultiLevelResult { Employee = x.o.e, EmployeeDegree = x.o.ed })
                            .Select(x => new { EmployeeRowId = x.Employee.RowId, DegreeRowId = x.EmployeeDegree.RowId, x.Employee.Name }),
                @"
SELECT t1.RowId AS EmployeeRowId, t1.RowId_1 AS DegreeRowId, t1.Name AS Name
FROM (
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId, t3.RowId AS RowId_1, t3.EmployeeId AS EmployeeId_1, t3.Degree AS Degree, t3.University AS University
FROM Employee AS t2
LEFT JOIN EmployeeDegree AS t3 ON (t2.EmployeeId = t3.EmployeeId)
LEFT JOIN Employee AS t4 ON (t2.ManagerId = t4.EmployeeId)
) AS t1");
        }


        [TestMethod]
        public void Fields_from_multiple_data_sources_selected_then_again_selected_few_field_on_top_of_that()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = employees
                .LeftJoin(employeeDegrees, (e, ed) => new { e, ed }, j => j.e.EmployeeId == j.ed.EmployeeId)
                .Select(x => new { x.e.EmployeeId, x.e.Name, x.ed.Degree })
                .Select(x => new { x.EmployeeId, x.Name })
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name
FROM (
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t3.Degree AS Degree
FROM Employee AS t2
LEFT JOIN EmployeeDegree AS t3 ON (t2.EmployeeId = t3.EmployeeId)
) AS t1");
        }


        [TestMethod]
        public void Multiple_data_sources_selected_in_1_property_and_then_that_1_property_selected_in_projection_in_anonymous_type_should_select_all_the_columns_of_all_the_data_sources_under_that_1_property()
        {
            SqlAssert.Query(db => db.CreateQuery<Employee>()
                    .LeftJoin(db.CreateQuery<EmployeeDegree>(), (e, ed) => new { e, ed }, j => j.e.EmployeeId == j.ed.EmployeeId)
                    .LeftJoin(db.CreateQuery<Employee>(), (o, m) => new { o, m }, n => n.o.e.ManagerId == n.m.EmployeeId)
                    .Select(x => new { t = x.o }),
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId, t2.RowId AS RowId_1, t2.EmployeeId AS EmployeeId_1, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
LEFT JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)
LEFT JOIN Employee AS t3 ON (t1.ManagerId = t3.EmployeeId)");
        }

        [TestMethod]
        public void Multiple_data_sources_selected_in_1_property_and_then_that_1_property_selected_in_projection_should_select_all_the_columns_of_all_the_data_sources_under_that_1_property()
        {
            SqlAssert.Query(db => db.CreateQuery<Employee>()
                    .LeftJoin(db.CreateQuery<EmployeeDegree>(), (e, ed) => new { e, ed }, j => j.e.EmployeeId == j.ed.EmployeeId)
                    .LeftJoin(db.CreateQuery<Employee>(), (o, m) => new { o, m }, n => n.o.e.ManagerId == n.m.EmployeeId)
                    .Select(x => x.o),
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId, t2.RowId AS RowId_1, t2.EmployeeId AS EmployeeId_1, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
LEFT JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)
LEFT JOIN Employee AS t3 ON (t1.ManagerId = t3.EmployeeId)");
        }


        [TestMethod]
        public void Full_query_selected_using_LambdaParameter_in_Select_then_navigation_used_later_in_another_Select_should_translate_to_sub_query_and_then_inner_join_on_sub_query()
        {
            SqlAssert.Query(db =>
            {
                var assets = db.CreateQuery<Asset>();
                var q = assets.Where(p1 => p1.NavItem().ItemId == "333" || p1.NavItem().ItemId == "111").Select(p2 => p2).Select(p3 => new { p3.NavItem().ItemId, p3.NavItem().ItemDescription });
                return q;
            },
                @"
SELECT t1.ItemId AS ItemId, t1.ItemDescription AS ItemDescription
FROM (
SELECT t2.RowId AS RowId, t2.Description AS Description, t2.ItemId AS ItemId, t2.SerialNumber AS SerialNumber
FROM Asset AS t2
INNER JOIN ItemBase AS NavItem3 ON (NavItem3.ItemId = t2.ItemId)
WHERE ((NavItem3.ItemId = @p0) OR (NavItem3.ItemId = @p1))
) AS t4
INNER JOIN ItemBase AS t1 ON (t1.ItemId = t4.ItemId)");
        }

        [TestMethod]
        public void Single_sub_query_selected_as_column_should_not_select_the_whole_query_in_outer_query()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = employees.Select(x => new { C1 = employeeDegrees.Count() })
                .Where(x => x.C1 > 5)
                .Select(x => new { x.C1 })
                ;
                return q;
            },
                @"
SELECT t1.C1 AS C1
FROM (
SELECT (
SELECT Count(1) AS Col1
FROM EmployeeDegree AS t2
) AS C1
FROM Employee AS t3
) AS t1
WHERE (t1.C1 > @p0)");
        }

        [TestMethod]
        public void Multiple_data_sources_with_full_data_source_selected_in_nested_anonymous_type_along_with_normal_columns_2()
        {
            SqlAssert.Query(db => db.Source().From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() })
                            .LeftJoin(x => x.ed, x => x.e.EmployeeId == x.ed.EmployeeId)
                            .LeftJoin(db.CreateQuery<Employee>(), (o, j) => new { o, m = j }, n => n.o.e.ManagerId == n.m.EmployeeId)
                            .Select(x => new { FullDetail = new { Employee = x.o.e, x.o.e.Name }, x.o.ed.RowId, x.m }),
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId, t1.Name AS Name_1, t2.RowId AS RowId_1, t3.RowId AS RowId_2, t3.EmployeeId AS EmployeeId_1, t3.Name AS Name_2, t3.Department AS Department_1, t3.ManagerId AS ManagerId_1
FROM Employee AS t1
LEFT JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)
LEFT JOIN Employee AS t3 ON (t1.ManagerId = t3.EmployeeId)");
        }
    }
}
