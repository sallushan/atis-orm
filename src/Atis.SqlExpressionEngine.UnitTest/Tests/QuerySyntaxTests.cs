namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class QuerySyntaxTests : TestBase
    {

        [TestMethod]
        public void Query_syntax_with_multiple_children_navigation()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                from ed in e.NavDegrees
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)");
        }

        [TestMethod]
        public void Query_syntax_standard_join()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                join ed in employeeDegrees on new { e.RowId, e.EmployeeId } equals new { ed.RowId, ed.EmployeeId }
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON ((t1.RowId = t2.RowId) AND (t1.EmployeeId = t2.EmployeeId))");
        }


        [TestMethod]
        public void Query_syntax_standard_join_using_DefaultIfEmpty_should_translate_to_outer_join()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                join ed in employeeDegrees on new { e.RowId, e.EmployeeId } equals new { ed.RowId, ed.EmployeeId }
                into eds
                from ed2 in eds.DefaultIfEmpty()
                join m in employees on e.ManagerId equals m.EmployeeId
                into ms
                from m2 in ms.DefaultIfEmpty()
                select new { e.EmployeeId, e.Name, ed2.Degree, ed2.University, ManagerName = m2.Name }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University, t3.Name AS ManagerName
FROM Employee AS t1
LEFT JOIN EmployeeDegree AS t2 ON ((t1.RowId = t2.RowId) AND (t1.EmployeeId = t2.EmployeeId))
LEFT JOIN Employee AS t3 ON (t1.ManagerId = t3.EmployeeId)");
        }


        [TestMethod]
        public void Query_syntax_having_standard_join_with_projection()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                join ed in employeeDegrees on e.EmployeeId equals ed.EmployeeId
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)");
        }

        [TestMethod]
        public void Query_syntax_three_data_sources_selected_should_translate_to_cross_join_for_all_data_sources()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                IQueryable<Employee> managers = db.CreateQuery<Employee>();
                var q = from e in employees
                from ed in employeeDegrees
                from m in managers
                from m2 in managers
                from m3 in managers
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University, ManagerName = m.Name, Manager2Name = m2.Name, Manager3Name = m3.Name }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University, t3.Name AS ManagerName, t4.Name AS Manager2Name, t5.Name AS Manager3Name
FROM Employee AS t1
CROSS JOIN EmployeeDegree AS t2
CROSS JOIN Employee AS t3
CROSS JOIN Employee AS t4
CROSS JOIN Employee AS t5");
        }

        [TestMethod]
        public void Query_syntax_with_multiple_data_sources_added_using_children_navigation()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = from e in employees
                from ed in e.NavDegrees
                from ms in ed.NavMarksheets
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University, ms.Course, ms.Grade }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University, t3.Course AS Course, t3.Grade AS Grade
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)
INNER JOIN Marksheet AS t3 ON (t2.RowId = t3.EmployeeDegreeRowId)");
        }


        [TestMethod]
        public void Query_syntax_with_sub_query_having_Where_should_translate_to_inner_join()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                from ed in employeeDegrees.Where(x => x.EmployeeId == e.EmployeeId)
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t2.EmployeeId = t1.EmployeeId)");
        }

        [TestMethod]
        public void Query_syntax_with_sub_query_having_Where_with_outer_query_LambdaParameter_used_and_Take_should_translate_to_cross_apply()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                IQueryable<EmployeeDegree> employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                from ed in employeeDegrees.Where(x => x.EmployeeId == e.EmployeeId).Take(5)
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
CROSS APPLY (
SELECT TOP (5) t3.RowId AS RowId, t3.EmployeeId AS EmployeeId, t3.Degree AS Degree, t3.University AS University
FROM EmployeeDegree AS t3
WHERE (t3.EmployeeId = t1.EmployeeId)
) AS t2");
        }

        [TestMethod]
        public void Query_syntax_with_multiple_children_navigation_having_DefaultIfEmpty_applied_should_translate_to_outer_join()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = from e in employees
                from ed in e.NavDegrees.DefaultIfEmpty()
                from ms in ed.NavMarksheets
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University, ms.Course, ms.Grade }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University, t3.Course AS Course, t3.Grade AS Grade
FROM Employee AS t1
LEFT JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)
INNER JOIN Marksheet AS t3 ON (t2.RowId = t3.EmployeeDegreeRowId)");
        }

        [TestMethod]
        public void Query_syntax_with_sub_query_having_Where_applied_with_no_outer_query_LambdaParameter_used_should_translate_to_cross_join()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                from ed in employeeDegrees.Where(x => x.Degree == "123")
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
CROSS JOIN (
SELECT t3.RowId AS RowId, t3.EmployeeId AS EmployeeId, t3.Degree AS Degree, t3.University AS University
FROM EmployeeDegree AS t3
WHERE (t3.Degree = @p0)
) AS t2");
        }

        [TestMethod]
        public void Query_syntax_with_sub_query_having_Where_and_Select_applied_but_outer_query_LambdaParameter_used_in_Select_should_translate_to_cross_apply()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                from ed in employeeDegrees.Where(x => x.Degree == "123").Select(x => new { x.Degree, x.University, e.Department })
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
CROSS APPLY (
SELECT t3.Degree AS Degree, t3.University AS University, t1.Department AS Department
FROM EmployeeDegree AS t3
WHERE (t3.Degree = @p0)
) AS t2");
        }

        [TestMethod]
        public void Query_syntax_with_sub_query_having_Where_and_Select_applied_but_outer_query_LambdaParameter_used_in_Select_and_DefaultIfEmpty_applied_should_translate_to_outer_apply()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = from e in employees
                from ed in employeeDegrees.Where(x => x.Degree == "123").Select(x => new { x.Degree, x.University, e.Department }).DefaultIfEmpty()
                select new { e.EmployeeId, e.Name, ed.Degree, ed.University }
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
OUTER APPLY (
SELECT t3.Degree AS Degree, t3.University AS University, t1.Department AS Department
FROM EmployeeDegree AS t3
WHERE (t3.Degree = @p0)
) AS t2");
        }

        [TestMethod]
        public void Query_syntax_with_multiple_projections_should_translate_into_sub_queries()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q = from e in employees
                select new { e.EmployeeId, e.Name }
                into r1
                select new { Col1 = r1.EmployeeId, Col2 = r1.Name }
                into r2
                select new { r2.Col1, r2.Col2 }
                ;
                return q;
            },
                @"
SELECT t1.Col1 AS Col1, t1.Col2 AS Col2
FROM (
SELECT t2.EmployeeId AS Col1, t2.Name AS Col2
FROM (
SELECT t3.EmployeeId AS EmployeeId, t3.Name AS Name
FROM Employee AS t3
) AS t2
) AS t1");
        }

        [TestMethod]
        public void Query_syntax_multiple_children_navigation_added_with_multiple_projection_should_translate_to_inner_join_and_wrapped_sub_queries()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Employee> employees = db.CreateQuery<Employee>();
                var q =
                from e in employees
                from ed in e.NavDegrees
                from subOrdinate in e.NavSubOrdinates
                from subOrdinateDegree in subOrdinate.NavDegrees
                select new { e.EmployeeId, e.Name, ed.Degree, SubOrdinate = new { n1 = new { n1 = subOrdinate }, f2 = subOrdinate.EmployeeId }, SubOrdinateDegree = subOrdinateDegree.Degree }
                into final
                select new { z = final.SubOrdinate.n1 }
                into next
                select new { y = next.z.n1.ManagerId }
                ;
                return q;
            },
                @"
SELECT t1.ManagerId AS y
FROM (
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t3
INNER JOIN EmployeeDegree AS NavDegrees4 ON (t3.EmployeeId = NavDegrees4.EmployeeId)
INNER JOIN Employee AS t2 ON (t3.EmployeeId = t2.ManagerId)
INNER JOIN EmployeeDegree AS NavDegrees5 ON (t2.EmployeeId = NavDegrees5.EmployeeId)
) AS t1");
        }


        [TestMethod]
        public void Query_syntax_multiple_data_sources_selected_in_projection()
        {
            SqlAssert.Query(db =>
            {
                var assets = db.CreateQuery<Asset>();
                var items = db.CreateQuery<ItemBase>();

                var q = from asset in assets
                join item in items on asset.ItemId equals item.ItemId
                where asset.SerialNumber == "123"
                select new { asset, item };
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.Description AS Description, t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber, t2.ItemId AS ItemId_1, t2.ItemDescription AS ItemDescription
FROM Asset AS t1
INNER JOIN ItemBase AS t2 ON (t1.ItemId = t2.ItemId)
WHERE (t1.SerialNumber = @p0)");
        }


        [TestMethod]
        public void GroupJoin_sub_query_should_translate_as_sub_query_on_every_instance()
        {
            SqlAssert.Query(db =>
            {
                var orders = db.CreateQuery<Order>();
                var orderDetails = db.CreateQuery<OrderDetail>();
                var customers = db.CreateQuery<Customer>();

                // GroupJoin => (IQueryable<T>, IQueryable<O>, T.Key, O.Key, (T, IQueryable<O>, R) => new { p1 = T, p2 = IQueryable<O> })
                var q = from o in orders
                join od in orderDetails on o.OrderID equals od.OrderID
                join c in customers on o.CustomerId equals c.CustomerId into g
                where g.Count() > 0
                select new { o.OrderID, o.OrderDate, od.Quantity, od.UnitPrice, Count = g.Where(y => y.CustomerName.StartsWith("TT")).Count() };
                return q;
            },
                @"
SELECT t1.OrderID AS OrderID, t1.OrderDate AS OrderDate, t2.Quantity AS Quantity, t2.UnitPrice AS UnitPrice, (
SELECT Count(1) AS Col1
FROM Customer AS t3
WHERE (t1.CustomerId = t3.CustomerId) AND (t3.CustomerName LIKE @p0 + '%')
) AS Count
FROM Order AS t1
INNER JOIN OrderDetail AS t2 ON (t1.OrderID = t2.OrderID)
WHERE ((
SELECT Count(1) AS Col1
FROM Customer AS t4
WHERE (t1.CustomerId = t4.CustomerId)
) > @p1)");
        }

        [TestMethod]
        public void GroupJoin_sub_query_selected_in_projection()
        {
            SqlAssert.Query(db =>
            {
                var orders = db.CreateQuery<Order>();
                var orderDetails = db.CreateQuery<OrderDetail>();
                var customers = db.CreateQuery<Customer>();

                // GroupJoin => (IQueryable<T>, IQueryable<O>, T.Key, O.Key, (T, IQueryable<O>, R) => new { p1 = T, p2 = IQueryable<O> })
                var q = from o in orders
                join od in orderDetails on o.OrderID equals od.OrderID
                join c in customers on o.CustomerId equals c.CustomerId into g          // g could be 4th parameter, but below select is modifying the
                select new { o, od, g = g.Where(z => z.CustomerId == "123") } into t    // 4th parameter of GroupJoin
                // if we don't use select new after 2nd join, the new anonymous type would be auto
                // and below we didn't had to use the "t" variable, and would have used "g" directly
                // but since we defined the anonymous type manually, there now we have to use the "t" variable
                where t.g.Where(r => r.CustomerName.Contains("abc")).Count() > 0
                select new { t.o.OrderID, t.o.OrderDate, t.od.Quantity, t.od.UnitPrice, Count = t.g.Where(y => y.CustomerName.StartsWith("TT")).Count() };
                return q;
            },
                @"
SELECT t1.OrderID AS OrderID, t1.OrderDate AS OrderDate, t1.Quantity AS Quantity, t1.UnitPrice AS UnitPrice, (
SELECT Count(1) AS Col1
FROM Customer AS t2
WHERE (t1.CustomerId = t2.CustomerId) AND (t2.CustomerId = @p0) AND (t2.CustomerName LIKE @p1 + '%')
) AS Count
FROM (
SELECT t3.OrderID AS OrderID, t3.CustomerId AS CustomerId, t3.OrderDate AS OrderDate, t4.OrderID AS OrderID_1, t4.Quantity AS Quantity, t4.UnitPrice AS UnitPrice
FROM Order AS t3
INNER JOIN OrderDetail AS t4 ON (t3.OrderID = t4.OrderID)
) AS t1
WHERE ((
SELECT Count(1) AS Col1
FROM Customer AS t5
WHERE (t1.CustomerId = t5.CustomerId) AND (t5.CustomerId = @p2) AND (t5.CustomerName LIKE '%' + @p3 + '%')
) > @p4)");
        }

        [TestMethod]
        public void Join_Select_Where_OrderBy_Test()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();

                var q =
                from e in employees
                join d in employeeDegrees on e.EmployeeId equals d.EmployeeId
                let result = new { EmpName = e.Name, DegreeName = d.Degree }
                where result.DegreeName.StartsWith("H")
                orderby result.EmpName
                select result;
                return q;
            },
                @"
SELECT t1.Name AS EmpName, t2.Degree AS DegreeName
FROM Employee AS t1
INNER JOIN EmployeeDegree AS t2 ON (t1.EmployeeId = t2.EmployeeId)
WHERE (t2.Degree LIKE @p0 + '%')
ORDER BY t1.Name ASC");
        }

    }
}
