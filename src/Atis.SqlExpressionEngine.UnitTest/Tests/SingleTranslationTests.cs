using System.Linq.Expressions;
using Atis.SqlExpressionEngine.UnitTest.Metadata;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     The SQL text for <c>Single</c> / <c>SingleOrDefault</c>, next to the matching <c>First</c> cases.
    ///     At the top level <c>Single</c> asks for <c>TOP 2</c> (one row is the answer, a second proves it was
    ///     not single); inside another query it asks for no limit at all, so SQL Server's own
    ///     "Subquery returned more than 1 value" error stays visible. Running them is covered in
    ///     <see cref="SingleExecutionTests"/>.
    /// </summary>
    [TestClass]
    public class SingleTranslationTests : TestBase
    {
        [TestMethod]
        public void Single_takes_top_2()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().Single(),
                @"
SELECT TOP (2) t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1");
        }

        [TestMethod]
        public void Single_with_predicate_filters_then_takes_top_2()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().Single(x => x.StudentId == "5"),
                @"
SELECT TOP (2) t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void SingleOrDefault_with_predicate_is_the_same_statement_as_Single()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().SingleOrDefault(x => x.StudentId == "5"),
                @"
SELECT TOP (2) t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void Single_after_Select_reads_the_scalar_column()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().Select(x => x.StudentId).Single(),
                @"
SELECT TOP (2) t1.StudentId AS Col1
FROM Student AS t1");
        }

        [TestMethod]
        public void Single_after_OrderBy_keeps_the_ordering()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().OrderBy(x => x.StudentId).Select(x => x.StudentId).Single(),
                @"
SELECT TOP (2) t1.StudentId AS Col1
FROM Student AS t1
ORDER BY t1.StudentId ASC");
        }

        [TestMethod]
        public void First_after_OrderBy_takes_top_1()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().OrderBy(x => x.StudentId).Select(x => x.StudentId).First(),
                @"
SELECT TOP (1) t1.StudentId AS Col1
FROM Student AS t1
ORDER BY t1.StudentId ASC");
        }

        [TestMethod]
        public void Single_inside_a_sub_query_is_refused()
        {
            var q = queryProvider.DataSet<Student>().Select(x => new
            {
                Id = x.StudentId,
                Grd = queryProvider.DataSet<StudentGrade>().Where(y => y.StudentId == x.StudentId).Select(y => y.Grade).Single()
            });
            var ex = Assert.Throws<NotSupportedException>(() => ConvertExpressionToSqlExpression(q.Expression, out _));
            StringAssert.Contains(ex.Message, "outermost");
        }

        [TestMethod]
        public void SingleOrDefault_inside_a_sub_query_is_refused()
        {
            var q = queryProvider.DataSet<Student>().Select(x => new
            {
                Id = x.StudentId,
                Grd = queryProvider.DataSet<StudentGrade>().Where(y => y.StudentId == x.StudentId).Select(y => y.Grade).SingleOrDefault()
            });
            Assert.Throws<NotSupportedException>(() => ConvertExpressionToSqlExpression(q.Expression, out _));
        }
    }
}
