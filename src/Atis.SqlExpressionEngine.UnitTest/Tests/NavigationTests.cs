using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class NavigationTests : TestBase
    {

        [TestMethod]
        public void Single_navigation_property_multiple_times_used()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
            .Where(x => x.NavItem().UnitPrice > 500)
            .Select(x => new { x.NavItem().ItemId, x.NavItem().UnitPrice, x.EquipId }),
                @"
SELECT t1.ItemId AS ItemId, t1.UnitPrice AS UnitPrice, t2.EquipId AS EquipId
FROM Equipment AS t2
LEFT JOIN ItemExtension AS t1 ON (t1.ItemId = t2.ItemId)
WHERE (t1.UnitPrice > @p0)");
        }

        [TestMethod]
        public void Navigation_property_joining_custom_DTO_rather_normal_table()
        {
            SqlAssert.Query(db =>
            {
                var inventoryTransactions = db.CreateQuery<ItemInventoryTransaction>();
                var q = inventoryTransactions.Select(x => new { x.TransactionId, x.ItemId, x.NavSummaryLine().TotalCapturedQty, x.NavSummaryLine().TotalQtyGained, x.NavSummaryLine().TotalQtyLost });
                return q;
            },
                @"
SELECT t1.TransactionId AS TransactionId, t1.ItemId AS ItemId, t2.TotalCapturedQty AS TotalCapturedQty, t2.TotalQtyGained AS TotalQtyGained, t2.TotalQtyLost AS TotalQtyLost
FROM ItemInventoryTransaction AS t1
LEFT JOIN (
SELECT t3.TransactionRowId AS TransactionRowId, Sum(t3.CapturedQty) AS TotalCapturedQty, Sum(CASE WHEN (t3.NewQty > t3.CapturedQty) THEN (t3.NewQty - t3.CapturedQty) ELSE @p0 END) AS TotalQtyGained, Sum(CASE WHEN (t3.CapturedQty > t3.NewQty) THEN (t3.CapturedQty - t3.NewQty) ELSE @p1 END) AS TotalQtyLost
FROM ItemInventoryTransactionDetail AS t3
GROUP BY t3.TransactionRowId
) AS t2 ON (t1.RowId = t2.TransactionRowId)");
        }

        [TestMethod]
        public void NavigationLink_attribute_test()
        {
            SqlAssert.Query(db =>
            {
                var inventoryTransactionLines = db.CreateQuery<ItemInventoryTransactionDetail>();
                var q = inventoryTransactionLines.Select(x => new { x.NavParentTransaction().TransactionId, x.NavParentTransaction().ItemId, x.CapturedQty, x.NewQty, x.LineStatus });
                return q;
            },
                @"
SELECT t1.TransactionId AS TransactionId, t1.ItemId AS ItemId, t2.CapturedQty AS CapturedQty, t2.NewQty AS NewQty, t2.LineStatus AS LineStatus
FROM ItemInventoryTransactionDetail AS t2
INNER JOIN ItemInventoryTransaction AS t1 ON (t1.RowId = t2.TransactionRowId)");
        }

        [TestMethod]
        public void Selecting_whole_entity_wrapping_under_sub_query_then_using_navigation_property_over_sub_query()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
            .Take(50)
            .Select(x => new { x.NavItem().ItemId }),
                @"
SELECT t1.ItemId AS ItemId
FROM (
SELECT TOP (50) t2.EquipId AS EquipId, t2.Model AS Model, t2.ItemId AS ItemId
FROM Equipment AS t2
) AS t3
LEFT JOIN ItemExtension AS t1 ON (t1.ItemId = t3.ItemId)");
        }

        [TestMethod]
        public void Selecting_navigation_property_in_projection()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
            .Select(x => x.NavItem()),
                @"
SELECT t1.ItemId AS ItemId, t1.UnitPrice AS UnitPrice
FROM Equipment AS t2
LEFT JOIN ItemExtension AS t1 ON (t1.ItemId = t2.ItemId)");
        }

        [TestMethod]
        public void Selecting_navigation_property_then_selecting_single_column_from_wrapped_sub_query()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
            .Select(x => x.NavItem())
            .Select(x => x.UnitPrice),
                @"
SELECT t1.UnitPrice AS Col1
FROM (
SELECT t2.ItemId AS ItemId, t2.UnitPrice AS UnitPrice
FROM Equipment AS t3
LEFT JOIN ItemExtension AS t2 ON (t2.ItemId = t3.ItemId)
) AS t1");
        }

        [TestMethod]
        public void Navigation_property_defined_as_left_outer_join_should_force_subsequent_inner_join_navigations_to_form_left_outer_join()
        {
            SqlAssert.Query(db =>
            {
                // in this test we are seeing that NavItem in Equipment entity is parent optional
                // so the join will be left join, then we see that from NavItem to NavItemBase is
                // 1 to 1 relation but parent NOT optional, which should create inner join but
                // since the first join is left, so later joins will be left join as well

                var equipmentList = db.CreateQuery<Equipment>();
                var q = equipmentList
                .Where(x => x.NavItem().UnitPrice > 500)
                .Where(x => x.NavItem().NavItemBase().NavItemMoreInfo().TrackingType == "SRN")
                .Select(x => new
                {
                x.NavItem().NavItemBase().NavItemMoreInfo().TrackingType,
                x.NavItem().NavItemBase().NavItemMoreInfo().ItemId,
                x.NavItem().NavItemBase().ItemDescription
                })
                ;
                return q;
            },
                @"
SELECT t1.TrackingType AS TrackingType, t1.ItemId AS ItemId, t2.ItemDescription AS ItemDescription
FROM Equipment AS t3
LEFT JOIN ItemExtension AS NavItem4 ON (NavItem4.ItemId = t3.ItemId)
LEFT JOIN ItemBase AS t2 ON (t2.ItemId = NavItem4.ItemId)
LEFT JOIN ItemMoreInfo AS t1 ON (t2.ItemId = t1.ItemId)
WHERE (NavItem4.UnitPrice > @p0) AND (t1.TrackingType = @p1)");
        }

        [TestMethod]
        public void Navigation_properties_used_along_with_join_extension_methods()
        {
            SqlAssert.Call(db => db.CreateQuery<Component>()
            .LeftJoin(db.CreateQuery<ItemBase>(), (c, i) => new { c, i }, j => j.c.ItemId == j.i.ItemId)
            .LeftJoin(db.CreateQuery<Equipment>(), (ds, e) => new { ds, e }, j => j.ds.c.EquipId == j.e.EquipId)
            .Select(x => new { x.ds.c.CompId, CompItem = x.ds.c.ItemId, x.ds.c.NavItem.UnitPrice, x.ds.c.EquipId, x.e.Model, EquipItemDesc = x.e.NavItem().NavItemBase().ItemDescription }),
                @"
SELECT t1.CompId AS CompId, t1.ItemId AS CompItem, t2.UnitPrice AS UnitPrice, t1.EquipId AS EquipId, t3.Model AS Model, t4.ItemDescription AS EquipItemDesc
FROM Component AS t1
LEFT JOIN ItemBase AS t5 ON (t1.ItemId = t5.ItemId)
LEFT JOIN Equipment AS t3 ON (t1.EquipId = t3.EquipId)
INNER JOIN ItemExtension AS t2 ON (t2.ItemId = t1.ItemId)
LEFT JOIN ItemExtension AS NavItem6 ON (NavItem6.ItemId = t3.ItemId)
LEFT JOIN ItemBase AS t4 ON (t4.ItemId = NavItem6.ItemId)");
        }


        [TestMethod]
        public void ToMultipleChildren_navigation_property_test()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<StudentGrade> studentGrades = db.CreateQuery<StudentGrade>();
                var q = studentGrades.Where(x => x.NavStudentGradeDetails.Any(y => y.MarksGained > 50));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.StudentId AS StudentId, t1.Grade AS Grade
FROM StudentGrade AS t1
WHERE EXISTS(
SELECT @p0 AS Col1
FROM StudentGradeDetail AS t2
WHERE (t1.RowId = t2.StudentGradeRowId) AND (t2.MarksGained > @p1)
)");
        }

        [TestMethod]
        public void ToSingleChild_then_ToMultipleChildren_navigation_test()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<ItemBase> items = db.CreateQuery<ItemBase>();
                var q = items.Where(x => x.NavItemExt().NavParts.Any(y => y.PartNumber == "123"));
                return q;
            },
                @"
SELECT t1.ItemId AS ItemId, t1.ItemDescription AS ItemDescription
FROM ItemBase AS t1
LEFT JOIN ItemExtension AS NavItemExt2 ON (t1.ItemId = NavItemExt2.ItemId)
WHERE EXISTS(
SELECT @p0 AS Col1
FROM ItemPart AS t3
WHERE (NavItemExt2.ItemId = t3.ItemId) AND (t3.PartNumber = @p1)
)");
        }


        [TestMethod]
        public void Navigation_children_property_selected_in_projection_with_Count()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Select(x => new
                {
                x.EmployeeId,
                x.Name,
                DegreeCount = x.NavDegrees.Count()
                });
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, (
SELECT Count(1) AS Col1
FROM EmployeeDegree AS t2
WHERE (t1.EmployeeId = t2.EmployeeId)
) AS DegreeCount
FROM Employee AS t1");
        }

        [TestMethod]
        public void Navigation_children_selected_with_GroupBy_Select_Count()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Select(x => new
                {
                x.EmployeeId,
                x.Name,
                DegreeCount = x.NavDegrees.GroupBy(y => y.EmployeeId).Select(y => new { E_ID = y.Key, MaxDeg = y.Max(z => z.Degree) }).Count()
                });
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, (
SELECT Count(1) AS Col1
FROM (
SELECT t2.EmployeeId AS E_ID, Max(t2.Degree) AS MaxDeg
FROM EmployeeDegree AS t2
WHERE (t1.EmployeeId = t2.EmployeeId)
GROUP BY t2.EmployeeId
) AS t3
) AS DegreeCount
FROM Employee AS t1");
        }

        [TestMethod]
        public void Navigation_children_selected_with_SelectMany_then_sub_navigation_children_selected_and_then_Count()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Select(x => new
                {
                x.EmployeeId,
                x.Name,
                DegreeCount = x.NavDegrees.SelectMany(y => y.NavMarksheets).Count()
                });
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, (
SELECT Count(1) AS Col1
FROM EmployeeDegree AS t2
INNER JOIN Marksheet AS NavMarksheets3 ON (t2.RowId = NavMarksheets3.EmployeeDegreeRowId)
WHERE (t1.EmployeeId = t2.EmployeeId)
) AS DegreeCount
FROM Employee AS t1");
        }


        [TestMethod]
        public void Navigation_children_in_Where_with_nested_navigation_children_exists()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees
                .Where(x => x.NavDegrees.Where(y => y.NavMarksheets.Any(z => z.TotalMarks > 50)).Any())
                .Select(x => new
                {
                x.EmployeeId,
                x.Name,
                });
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name
FROM Employee AS t1
WHERE EXISTS(
SELECT @p0 AS Col1
FROM EmployeeDegree AS t2
WHERE (t1.EmployeeId = t2.EmployeeId) AND EXISTS(
SELECT @p1 AS Col1
FROM Marksheet AS t3
WHERE (t2.RowId = t3.EmployeeDegreeRowId) AND (t3.TotalMarks > @p2)
)
)");
        }


        [TestMethod]
        public void Navigation_property_that_translates_to_outer_apply_with_1_line_in_return()
        {
            SqlAssert.Query(db =>
            {
                var invoice = db.CreateQuery<Invoice>();

                var q = invoice.Select(
                x => new {
                x.InvoiceId,
                Item = x.NavFirstLine().ItemId,
                x.NavFirstLine().NavItem().ItemDescription,
                x.NavFirstLine().UnitPrice
                });
                return q;
            },
                @"
SELECT t1.InvoiceId AS InvoiceId, t2.ItemId AS Item, t3.ItemDescription AS ItemDescription, t2.UnitPrice AS UnitPrice
FROM Invoice AS t1
OUTER APPLY (
SELECT TOP (1) t4.RowId AS RowId, t4.InvoiceId AS InvoiceId, t4.ItemId AS ItemId, t4.UnitPrice AS UnitPrice, t4.Quantity AS Quantity, t4.LineTotal AS LineTotal
FROM InvoiceDetail AS t4
WHERE (t1.RowId = t4.InvoiceId)
) AS t2
LEFT JOIN ItemBase AS t3 ON (t3.ItemId = t2.ItemId)");
        }

        [TestMethod]
        public void Navigation_property_that_translates_to_outer_apply_with_multiple_lines_in_return()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                var invoiceDetails = db.CreateQuery<InvoiceDetail>();
                var q = invoices.Select(x => new { x.InvoiceId, x.NavTop2Lines().ItemId, x.NavTop2Lines().UnitPrice });
                return q;
            },
                @"
SELECT t1.InvoiceId AS InvoiceId, t2.ItemId AS ItemId, t2.UnitPrice AS UnitPrice
FROM Invoice AS t1
OUTER APPLY (
SELECT TOP (2) t3.RowId AS RowId, t3.InvoiceId AS InvoiceId, t3.ItemId AS ItemId, t3.UnitPrice AS UnitPrice, t3.Quantity AS Quantity, t3.LineTotal AS LineTotal
FROM InvoiceDetail AS t3
WHERE (t1.RowId = t3.InvoiceId)
) AS t2");
        }


        [TestMethod]
        public void Navigation_is_not_null()
        {
            SqlAssert.Query(db =>
            {
                var employee = db.CreateQuery<Employee>();
                var q = employee.Where(x => x.NavManager() != null);
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
INNER JOIN Employee AS NavManager2 ON (NavManager2.EmployeeId = t1.ManagerId)
WHERE (NavManager2.RowId IS NOT NULL)");
        }

        [TestMethod]
        public void Navigation_outer_apply_not_null()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                var q = invoices.Where(x => x.NavFirstLine() != null);
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.InvoiceId AS InvoiceId, t1.InvoiceDate AS InvoiceDate, t1.Description AS Description, t1.CustomerId AS CustomerId, t1.DueDate AS DueDate
FROM Invoice AS t1
OUTER APPLY (
SELECT TOP (1) t2.RowId AS RowId, t2.InvoiceId AS InvoiceId, t2.ItemId AS ItemId, t2.UnitPrice AS UnitPrice, t2.Quantity AS Quantity, t2.LineTotal AS LineTotal
FROM InvoiceDetail AS t2
WHERE (t1.RowId = t2.InvoiceId)
) AS NavFirstLine3
WHERE (NavFirstLine3.RowId IS NOT NULL)");
        }

        [TestMethod]
        public void Navigation_in_condition_checking_for_null()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                var q = invoices.Select(x => new { InvoiceFirstLineRowId = x.NavFirstLine() != null ? (Guid?)x.NavFirstLine().RowId : null });
                return q;
            },
                @"
SELECT t1.RowId AS InvoiceFirstLineRowId
FROM Invoice AS t2
OUTER APPLY (
SELECT TOP (1) t3.RowId AS RowId, t3.InvoiceId AS InvoiceId, t3.ItemId AS ItemId, t3.UnitPrice AS UnitPrice, t3.Quantity AS Quantity, t3.LineTotal AS LineTotal
FROM InvoiceDetail AS t3
WHERE (t2.RowId = t3.InvoiceId)
) AS t1");
        }

        [TestMethod]
        public void Navigation_selected_full_object_then_used_in_sub_query()
        {
            SqlAssert.Query(db => db.CreateQuery<Invoice>().Select(x => x).Select(x => new { x.NavCustomer().CustomerId }), @"
SELECT t1.CustomerId AS CustomerId
FROM (
SELECT t2.RowId AS RowId, t2.InvoiceId AS InvoiceId, t2.InvoiceDate AS InvoiceDate, t2.Description AS Description, t2.CustomerId AS CustomerId, t2.DueDate AS DueDate
FROM Invoice AS t2
) AS t3
INNER JOIN Customer AS t1 ON (t1.RowId = t3.CustomerId)");
        }
    }
}
