namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class CalculatedPropertyTests : TestBase
    {

        [TestMethod]
        public void Calculated_property_defined_on_interface_with_query_performed_on_interface()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                IQueryable<IFullName> q1 = employees;
                var q = q1.Where(x => x.CalcFullName.Contains("Abc"));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE (t1.Name LIKE '%' + @p0 + '%')");
        }


        [TestMethod]
        public void Calculated_property_in_Where_test()
        {
            SqlAssert.Query(db =>
            {
                var marksheets = db.CreateQuery<Marksheet>();

                var q = marksheets.Where(x => x.CalcPercentage > 50).Select(x => new { x.Course, x.Grade });
                return q;
            },
                @"
SELECT t1.Course AS Course, t1.Grade AS Grade
FROM Marksheet AS t1
WHERE (CASE WHEN (t1.TotalMarks > @p0) THEN ((t1.MarksGained / t1.TotalMarks) * @p1) ELSE @p2 END > @p3)");
        }

        [TestMethod]
        public void Multiple_children_navigation_used_in_calculated_property()
        {
            SqlAssert.Query(db =>
            {
                var invoices = db.CreateQuery<Invoice>();
                // below Calculated property contains multiple children navigation
                var q = invoices.Where(x => x.CalcInvoiceTotal > 100).Select(x => new { x.InvoiceId, x.InvoiceDate });
                return q;
            },
                @"
SELECT t1.InvoiceId AS InvoiceId, t1.InvoiceDate AS InvoiceDate
FROM Invoice AS t1
WHERE ((
SELECT Sum(t2.LineTotal) AS Col1
FROM InvoiceDetail AS t2
WHERE (t1.RowId = t2.InvoiceId)
) > @p0)");
        }

        [TestMethod]
        public void Calculated_property_on_sub_query_level_with_parent_full_select()
        {
            SqlAssert.Query(db => db.CreateQuery<Employee>().Select(x => x).Select(x => new { x.CalcFullName }), @"
SELECT t1.Name AS CalcFullName
FROM (
SELECT t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
) AS t1");
        }


        [TestMethod]
        public void Calculated_property_on_sub_query_level_with_calc_sub_query_select()
        {
            SqlAssert.Query(db => db.CreateQuery<Invoice>().Select(x => x).Select(x => new { x.CalcInvoiceTotal }), @"
SELECT (
SELECT Sum(t1.LineTotal) AS Col1
FROM InvoiceDetail AS t1
WHERE (t2.RowId = t1.InvoiceId)
) AS CalcInvoiceTotal
FROM (
SELECT t3.RowId AS RowId, t3.InvoiceId AS InvoiceId, t3.InvoiceDate AS InvoiceDate, t3.Description AS Description, t3.CustomerId AS CustomerId, t3.DueDate AS DueDate
FROM Invoice AS t3
) AS t2");
        }

    }
}
