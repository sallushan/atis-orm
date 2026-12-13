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
            Expression<Func<object>> q = () => queryProvider.DataSet<Student>().Single();
            Test("Single", q.Body, @"
select top (2) a_1.StudentId as StudentId, a_1.Name as Name, a_1.Address as Address, a_1.Age as Age, a_1.AdmissionDate as AdmissionDate, a_1.RecordCreateDate as RecordCreateDate, a_1.RecordUpdateDate as RecordUpdateDate, a_1.StudentType as StudentType, a_1.CountryID as CountryID, a_1.HasScholarship as HasScholarship
	from Student as a_1");
        }

        [TestMethod]
        public void Single_with_predicate_filters_then_takes_top_2()
        {
            Expression<Func<object>> q = () => queryProvider.DataSet<Student>().Single(x => x.StudentId == "5");
            Test("Single(pred)", q.Body, @"
select top (2) a_1.StudentId as StudentId, a_1.Name as Name, a_1.Address as Address, a_1.Age as Age, a_1.AdmissionDate as AdmissionDate, a_1.RecordCreateDate as RecordCreateDate, a_1.RecordUpdateDate as RecordUpdateDate, a_1.StudentType as StudentType, a_1.CountryID as CountryID, a_1.HasScholarship as HasScholarship
	from Student as a_1
	where (a_1.StudentId = '5')");
        }

        [TestMethod]
        public void SingleOrDefault_with_predicate_is_the_same_statement_as_Single()
        {
            Expression<Func<object>> q = () => queryProvider.DataSet<Student>().SingleOrDefault(x => x.StudentId == "5");
            Test("SingleOrDefault(pred)", q.Body, @"
select top (2) a_1.StudentId as StudentId, a_1.Name as Name, a_1.Address as Address, a_1.Age as Age, a_1.AdmissionDate as AdmissionDate, a_1.RecordCreateDate as RecordCreateDate, a_1.RecordUpdateDate as RecordUpdateDate, a_1.StudentType as StudentType, a_1.CountryID as CountryID, a_1.HasScholarship as HasScholarship
	from Student as a_1
	where (a_1.StudentId = '5')");
        }

        [TestMethod]
        public void Single_after_Select_reads_the_scalar_column()
        {
            Expression<Func<object>> q = () => queryProvider.DataSet<Student>().Select(x => x.StudentId).Single();
            Test("Single after Select", q.Body, @"
select top (2) a_1.StudentId as Col1
	from Student as a_1");
        }

        [TestMethod]
        public void Single_after_OrderBy_keeps_the_ordering()
        {
            Expression<Func<object>> q = () => queryProvider.DataSet<Student>().OrderBy(x => x.StudentId).Select(x => x.StudentId).Single();
            Test("Single after OrderBy", q.Body, @"
select top (2) a_1.StudentId as Col1
	from Student as a_1
	order by a_1.StudentId asc");
        }

        [TestMethod]
        public void First_after_OrderBy_takes_top_1()
        {
            Expression<Func<object>> q = () => queryProvider.DataSet<Student>().OrderBy(x => x.StudentId).Select(x => x.StudentId).First();
            Test("First after OrderBy", q.Body, @"
select top (1) a_1.StudentId as Col1
	from Student as a_1
	order by a_1.StudentId asc");
        }

        [TestMethod]
        public void Single_inside_a_sub_query_has_no_limit_so_the_server_enforces_it()
        {
            var q = queryProvider.DataSet<Student>().Select(x => new
            {
                Id = x.StudentId,
                Grd = queryProvider.DataSet<StudentGrade>().Where(y => y.StudentId == x.StudentId).Select(y => y.Grade).Single()
            });
            Test("Single in sub query", q.Expression, @"
select	a_1.StudentId as Id, (
		select	a_2.Grade as Col1
		from	StudentGrade as a_2
		where	(a_2.StudentId = a_1.StudentId)
	) as Grd
	from	Student as a_1");
        }

        [TestMethod]
        public void SingleOrDefault_inside_a_sub_query_has_no_limit_either()
        {
            var q = queryProvider.DataSet<Student>().Select(x => new
            {
                Id = x.StudentId,
                Grd = queryProvider.DataSet<StudentGrade>().Where(y => y.StudentId == x.StudentId).Select(y => y.Grade).SingleOrDefault()
            });
            Test("SingleOrDefault in sub query", q.Expression, @"
select	a_1.StudentId as Id, (
		select	a_2.Grade as Col1
		from	StudentGrade as a_2
		where	(a_2.StudentId = a_1.StudentId)
	) as Grd
	from	Student as a_1");
        }
    }
}
