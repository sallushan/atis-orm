namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class RecursiveQueryTests : TestBase
    {

        [TestMethod]
        public void Recursive_query_having_anchor_used_later_in_other_query()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .Where(x => x.ManagerId == null)
                .Select(x => new { x.EmployeeId, x.Name, x.ManagerId })
                .RecursiveUnion(
                anchorSource => employees
                .InnerJoin(anchorSource,
                (recursiveMember, anchorMember) => new { anchor = anchorMember, recursive = recursiveMember },
                newShape => newShape.anchor.EmployeeId == newShape.recursive.ManagerId)
                .Select(newShape => new { newShape.recursive.EmployeeId, newShape.recursive.Name, newShape.recursive.ManagerId }))
                ;
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.ManagerId AS ManagerId
FROM Employee AS t3
INNER JOIN cte1 AS t4 ON (t4.EmployeeId = t3.ManagerId)
)
SELECT t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.ManagerId AS ManagerId
FROM cte1 AS t5");
        }

        [TestMethod]
        public void Recursive_query_having_anchor_used_in_the_start_and_other_source_joined_to_anchor()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .Where(x => x.ManagerId == null)
                .Select(x => new { x.EmployeeId, x.Name, x.ManagerId })
                .RecursiveUnion(
                anchorSource => anchorSource
                .InnerJoin(employees,
                (anchorMember, recursiveMember) => new { anchor = anchorMember, recursive = recursiveMember },
                newShape => newShape.anchor.EmployeeId == newShape.recursive.ManagerId)
                .Select(newShape => new { newShape.recursive.EmployeeId, newShape.recursive.Name, newShape.recursive.ManagerId }))
                ;
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.ManagerId AS ManagerId
FROM cte1 AS t4
INNER JOIN Employee AS t3 ON (t4.EmployeeId = t3.ManagerId)
)
SELECT t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.ManagerId AS ManagerId
FROM cte1 AS t5");
        }

        [TestMethod]
        public void Recursive_query_having_anchor_used_as_exists_in_union()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .Where(x => x.ManagerId == null)
                .Select(x => new { x.EmployeeId, x.Name, x.ManagerId })
                .RecursiveUnion(
                anchorSource => employees
                .Where(o1 => anchorSource.Any(y => y.EmployeeId == o1.ManagerId))
                .Select(o2 => new { o2.EmployeeId, o2.Name, o2.ManagerId }))
                ;
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.ManagerId AS ManagerId
FROM Employee AS t3
WHERE EXISTS(
SELECT @p0 AS Col1
FROM cte1 AS t4
WHERE (t4.EmployeeId = t3.ManagerId)
)
)
SELECT t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.ManagerId AS ManagerId
FROM cte1 AS t5");
        }

        [TestMethod]
        public void Recursive_query_with_another_recursive_query_used_as_sub_query_in_projection()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = employees
                .Where(x => x.ManagerId == null)
                .Select(x => new { x.EmployeeId, x.Name, x.ManagerId })
                .RecursiveUnion(
                anchorSource => employees
                .Where(o1 => anchorSource.Any(y => y.EmployeeId == o1.ManagerId))
                .Select(o2 => new { o2.EmployeeId, o2.Name, o2.ManagerId }))
                //.Select(x => new { x.EmployeeId, x.Name, x.ManagerId })
                .InnerJoin(employeeDegrees, (emp, deg) => new { emp, deg }, j => j.emp.EmployeeId == j.deg.EmployeeId)
                .Select(x => new
                {
                x.emp.EmployeeId,
                x.emp.Name,
                x.emp.ManagerId,
                x.deg.Degree,
                x.deg.University,
                f = employees.Where(u1 => u1.ManagerId == null)
                .Select(u1 => new { u1.EmployeeId, u1.ManagerId })
                .RecursiveUnion(as1 => employees.InnerJoin(as1, (e1, as1) => new { anchor1 = as1, recursive1 = e1 }, j1 => j1.anchor1.EmployeeId == j1.recursive1.ManagerId)
                .Select(s1 => new { s1.recursive1.EmployeeId, s1.recursive1.ManagerId }))
                .Select(s2 => s2.ManagerId)
                .FirstOrDefault()
                })
                ;
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.ManagerId AS ManagerId
FROM Employee AS t3
WHERE EXISTS(
SELECT @p0 AS Col1
FROM cte1 AS t4
WHERE (t4.EmployeeId = t3.ManagerId)
)
), cte5 AS
(
SELECT t6.EmployeeId AS EmployeeId, t6.ManagerId AS ManagerId
FROM Employee AS t6
WHERE (t6.ManagerId IS NULL)
UNION ALL
SELECT t7.EmployeeId AS EmployeeId, t7.ManagerId AS ManagerId
FROM Employee AS t7
INNER JOIN cte5 AS t8 ON (t8.EmployeeId = t7.ManagerId)
)
SELECT t9.EmployeeId AS EmployeeId, t9.Name AS Name, t9.ManagerId AS ManagerId, t10.Degree AS Degree, t10.University AS University, (
SELECT TOP (1) t11.ManagerId AS Col1
FROM cte5 AS t11
) AS f
FROM cte1 AS t9
INNER JOIN EmployeeDegree AS t10 ON (t9.EmployeeId = t10.EmployeeId)");
        }

        [TestMethod]
        public void Recursive_query_with_query_syntax()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = (
                from manager in employees
                where manager.ManagerId == null
                select new { manager.EmployeeId, manager.Name, manager.ManagerId }
                )
                .RecursiveUnion(anchorSource => from subOrdinate in employees
                join anchorMember in anchorSource on subOrdinate.ManagerId equals anchorMember.EmployeeId
                select new { subOrdinate.EmployeeId, subOrdinate.Name, subOrdinate.ManagerId })
                .Select(outer => new { outer.EmployeeId, outer.Name, outer.ManagerId });
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.ManagerId AS ManagerId
FROM Employee AS t3
INNER JOIN cte1 AS t4 ON (t3.ManagerId = t4.EmployeeId)
)
SELECT t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.ManagerId AS ManagerId
FROM cte1 AS t5");
        }

        [TestMethod]
        public void Recursive_query_used_as_sub_query_using_query_syntax()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();


                var recursiveQuery = (
                from manager in employees
                where manager.ManagerId == null
                select new { manager.EmployeeId, manager.Name, manager.ManagerId }
                )
                .RecursiveUnion(anchorSource => from subordinate in employees
                join anchorMember in anchorSource on subordinate.ManagerId equals anchorMember.EmployeeId
                select new { subordinate.EmployeeId, subordinate.Name, subordinate.ManagerId })
                .Select(outer => new { outer.EmployeeId, outer.Name, outer.ManagerId });


                var q = from degree in employeeDegrees
                where recursiveQuery.Any(x => x.EmployeeId == degree.EmployeeId)
                select degree;
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.ManagerId AS ManagerId
FROM Employee AS t3
INNER JOIN cte1 AS t4 ON (t3.ManagerId = t4.EmployeeId)
)
SELECT t5.RowId AS RowId, t5.EmployeeId AS EmployeeId, t5.Degree AS Degree, t5.University AS University
FROM EmployeeDegree AS t5
WHERE EXISTS(
SELECT @p0 AS Col1
FROM (
SELECT t6.EmployeeId AS EmployeeId, t6.Name AS Name, t6.ManagerId AS ManagerId
FROM cte1 AS t6
) AS t7
WHERE (t7.EmployeeId = t5.EmployeeId)
)");
        }

        [TestMethod]
        public void Recursive_query_having_navigation_used_on_anchor_with_SelectMany()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();

                var q = employees
                .Where(x => x.ManagerId == null)
                .RecursiveUnion(anchor => anchor.SelectMany(anchorMember => anchorMember.NavSubOrdinates))
                .Select(x => new { x.EmployeeId, x.Name, x.ManagerId });
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.RowId AS RowId, t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.Department AS Department, t3.ManagerId AS ManagerId
FROM cte1 AS t4
INNER JOIN Employee AS t3 ON (t4.EmployeeId = t3.ManagerId)
)
SELECT t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.ManagerId AS ManagerId
FROM cte1 AS t5");
        }

        [TestMethod]
        public void Recursive_query_used_as_sub_query_with_outer_query_LambdaParameter_used_inside_with_navigation()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from employeeDegree in employeeDegrees
                where employeeDegree.EmployeeId == "123"
                select new
                {
                employeeDegree.EmployeeId,
                employeeDegree.NavEmployee().Name,
                FirstManagerStartsWithA = (
                from subOrdinate in employees
                where subOrdinate.EmployeeId == employeeDegree.NavEmployee().EmployeeId     // outer data source is being used within CTE part here
                select subOrdinate
                )
                .RecursiveUnion(anchorSource => from manager in employees
                join subOrdinate in anchorSource on manager.EmployeeId equals subOrdinate.ManagerId
                select manager)
                .Where(manager => manager.Name.StartsWith("A"))
                .Select(manager => manager.ManagerId)
                .FirstOrDefault(),

                };
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Degree AS Degree, t2.University AS University, t3.RowId AS RowId_1, t3.EmployeeId AS EmployeeId_1, t3.Name AS Name, t3.Department AS Department, t3.ManagerId AS ManagerId
FROM EmployeeDegree AS t2
INNER JOIN Employee AS t3 ON (t3.EmployeeId = t2.EmployeeId)
WHERE (t2.EmployeeId = @p0)
), cte4 AS
(
SELECT t5.RowId AS RowId, t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.Department AS Department, t5.ManagerId AS ManagerId
FROM Employee AS t5
CROSS JOIN cte1 AS t6
WHERE (t5.EmployeeId = t6.EmployeeId_1)
UNION ALL
SELECT t7.RowId AS RowId, t7.EmployeeId AS EmployeeId, t7.Name AS Name, t7.Department AS Department, t7.ManagerId AS ManagerId
FROM Employee AS t7
INNER JOIN cte4 AS t8 ON (t7.EmployeeId = t8.ManagerId)
)
SELECT t6.EmployeeId AS EmployeeId, t6.Name AS Name, (
SELECT TOP (1) t9.ManagerId AS Col1
FROM cte4 AS t9
WHERE (t9.Name LIKE @p1 + '%')
) AS FirstManagerStartsWithA
FROM cte1 AS t6");
        }

        [TestMethod]
        public void Recursive_query_used_as_sub_query_with_navigation_selected_on_anchor_using_SelectMany()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = from manager in employees
                where manager.EmployeeId == "123"       // picking specific manager
                select new
                {
                ManagerId = manager.EmployeeId,
                ManagerName = manager.Name,
                NestedCount = employees        // anchor
                .Where(immediateChild => immediateChild.ManagerId == manager.EmployeeId)
                .RecursiveUnion(anchor => anchor.SelectMany(anchorMember => anchorMember.NavSubOrdinates))
                .Count()
                };
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.EmployeeId = @p0)
), cte3 AS
(
SELECT t4.RowId AS RowId, t4.EmployeeId AS EmployeeId, t4.Name AS Name, t4.Department AS Department, t4.ManagerId AS ManagerId
FROM Employee AS t4
CROSS JOIN cte1 AS t5
WHERE (t4.ManagerId = t5.EmployeeId)
UNION ALL
SELECT t6.RowId AS RowId, t6.EmployeeId AS EmployeeId, t6.Name AS Name, t6.Department AS Department, t6.ManagerId AS ManagerId
FROM cte3 AS t7
INNER JOIN Employee AS t6 ON (t7.EmployeeId = t6.ManagerId)
)
SELECT t5.EmployeeId AS ManagerId, t5.Name AS ManagerName, (
SELECT Count(1) AS Col1
FROM cte3 AS t8
) AS NestedCount
FROM cte1 AS t5");
        }

        [TestMethod]
        public void Recursive_query_encapsulated_within_navigation_property()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = from manager in employees
                where manager.EmployeeId == "123"       // picking specific manager
                select new
                {
                ManagerId = manager.EmployeeId,
                ManagerName = manager.Name,
                FilteredNested = manager.NavNestedChildren.Where(x => x.NavEmployee().Department == "IT").Count(),
                };
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.EmployeeId = @p0)
), cte3 AS
(
SELECT t4.RowId AS RowId, t4.EmployeeId AS EmployeeId, t4.Name AS Name, t4.Department AS Department, t4.ManagerId AS ManagerId
FROM Employee AS t4
CROSS JOIN cte1 AS t5
WHERE (t5.EmployeeId = t4.ManagerId)
UNION ALL
SELECT t6.RowId AS RowId, t6.EmployeeId AS EmployeeId, t6.Name AS Name, t6.Department AS Department, t6.ManagerId AS ManagerId
FROM cte3 AS t7
INNER JOIN Employee AS t6 ON (t7.EmployeeId = t6.ManagerId)
)
SELECT t5.EmployeeId AS ManagerId, t5.Name AS ManagerName, (
SELECT Count(1) AS Col1
FROM (
SELECT t8.EmployeeId AS EmployeeId, t8.ManagerId AS ImmediateManagerId, t5.EmployeeId AS TopManagerId
FROM cte3 AS t8
) AS t9
INNER JOIN Employee AS NavEmployee10 ON (NavEmployee10.EmployeeId = t9.EmployeeId)
WHERE (t9.TopManagerId = t9.TopManagerId) AND (NavEmployee10.Department = @p1)
) AS FilteredNested
FROM cte1 AS t5");
        }


        [TestMethod]
        public void Recursive_query_with_auto_projection()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = employees
                .Where(x => x.ManagerId == null)
                .RecursiveUnion(
                anchorSource => employees.InnerJoin(
                anchorSource,
                (recursiveMember, anchorMember) => new { anchor = anchorMember, recursive = recursiveMember },
                newShape => newShape.anchor.EmployeeId == newShape.recursive.ManagerId
                )
                .Select(newShape => newShape.recursive))
                ;
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.RowId AS RowId, t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.Department AS Department, t3.ManagerId AS ManagerId
FROM Employee AS t3
INNER JOIN cte1 AS t4 ON (t4.EmployeeId = t3.ManagerId)
)
SELECT t5.RowId AS RowId, t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.Department AS Department, t5.ManagerId AS ManagerId
FROM cte1 AS t5");
        }


        [TestMethod]
        public void Recursive_in_From_method()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = db.Source().From(() => new
                {
                t1 = QueryExtensions.Table<EmployeeExtension>(),
                t2 = employees.Where(m1 => m1.ManagerId == null).RecursiveUnion(anchor => anchor.SelectMany(m2 => m2.NavSubOrdinates)).Schema(),
                });
                return q;
            },
                @"
WITH cte1 AS
(
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
WHERE (t2.ManagerId IS NULL)
UNION ALL
SELECT t3.RowId AS RowId, t3.EmployeeId AS EmployeeId, t3.Name AS Name, t3.Department AS Department, t3.ManagerId AS ManagerId
FROM cte1 AS t4
INNER JOIN Employee AS t3 ON (t4.EmployeeId = t3.ManagerId)
)
SELECT t5.Designation AS Designation, t5.RowId AS RowId, t5.EmployeeId AS EmployeeId, t5.Name AS Name, t5.Department AS Department, t5.ManagerId AS ManagerId, t6.RowId AS RowId_1, t6.EmployeeId AS EmployeeId_1, t6.Name AS Name_1, t6.Department AS Department_1, t6.ManagerId AS ManagerId_1
FROM EmployeeExtension AS t5
CROSS JOIN cte1 AS t6");
        }
    }
}
