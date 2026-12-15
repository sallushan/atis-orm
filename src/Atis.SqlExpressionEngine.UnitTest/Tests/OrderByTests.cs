using Atis.SqlExpressionEngine.Exceptions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class OrderByTests : TestBase
    {

        [TestMethod]
        public void LambdaParameter_in_OrderBy()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>().Select(x => x.StudentId).OrderBy(t => t).OrderBy(u => u + "123"),
                @"
SELECT t1.StudentId AS Col1
FROM Student AS t1
ORDER BY Col1 ASC, (t1.StudentId + @p0) ASC");
        }

        [TestMethod]
        public void Multiple_OrderBy_calls_with_LambdaParameter()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>()
                                    .Select(x => x.StudentId)
                                    .Where(x => x == "5")
                                    .OrderBy(x => x + "3")
                                    .OrderByDescending(x => x)
                                    .Take(5),
                @"
SELECT TOP (5) t1.Col1 AS Col1
FROM (
SELECT t2.StudentId AS Col1
FROM Student AS t2
) AS t1
WHERE (t1.Col1 = @p0)
ORDER BY (t1.Col1 + @p1) ASC, t1.Col1 DESC");
        }


        [TestMethod]
        public void Expression_in_OrderBy()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>()
                .Select(x => new { Id = x.StudentId })
                .OrderBy(x => x.Id + "3")
                .OrderByDescending(x => x.Id)
                .Take(5),
                @"
SELECT TOP (5) t1.StudentId AS Id
FROM Student AS t1
ORDER BY (t1.StudentId + @p0) ASC, Id DESC");
        }

        [TestMethod]
        public void ComputedColumn_Select_Then_OrderBy_Test()
        {
            SqlAssert.Query(db =>
            {
                var invoiceDetails = db.CreateQuery<InvoiceDetail>();

                var q = invoiceDetails
                .Select(e => new { e.InvoiceId, LineTotal = e.UnitPrice * e.Quantity })
                .OrderBy(x => x.LineTotal);
                return q;
            },
                @"
SELECT t1.InvoiceId AS InvoiceId, (t1.UnitPrice * t1.Quantity) AS LineTotal
FROM InvoiceDetail AS t1
ORDER BY LineTotal ASC");
        }

        [TestMethod]
        public void OrderBy_Value_for_nullable_column()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => x.Age).OrderBy(x => x.Value + 5);
                return q;
            },
                @"
SELECT t1.Age AS Col1
FROM Student AS t1
ORDER BY (t1.Age + @p0) ASC");
        }

        [TestMethod]
        public void OrderBy_Value_for_nullable_column_with_function()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => x.RecordUpdateDate).OrderBy(x => x.Value.AddDays(3));
                return q;
            },
                @"
SELECT t1.RecordUpdateDate AS Col1
FROM Student AS t1
ORDER BY DATEADD(Day, @p0, t1.RecordUpdateDate) ASC");
        }

        [TestMethod]
        public void OrderBy_nullable_scalar_column_selection_as_lambda_parameter()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => x.Age).OrderBy(x => x);
                return q;
            },
                @"
SELECT t1.Age AS Col1
FROM Student AS t1
ORDER BY Col1 ASC");
        }

        [TestMethod]
        public void OrderBy_nullable_with_GetValueOrDefault()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => x.Age).OrderBy(x => x.GetValueOrDefault());
                return q;
            },
                @"
SELECT t1.Age AS Col1
FROM Student AS t1
ORDER BY COALESCE(t1.Age, @p0) ASC");
        }

        [TestMethod]
        public void OrderBy_member_not_selected_in_Select_should_throw_exception()
        {
            SqlAssert.Fails<UnresolvedMemberAccessException>(db => db.CreateQuery<Student>()
                .Select(x => new Student() { StudentId = x.StudentId, Name = x.Name })
                .OrderBy(x => x.Address));
        }

    }
}
