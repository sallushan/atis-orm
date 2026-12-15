namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class PagingTests : TestBase
    {

        [TestMethod]
        public void Paging_query_extension_method_test()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Student> students = db.CreateQuery<Student>();

                var q = students.Where(x => x.Address.Contains("City"))
                .OrderBy(x => x.Name)
                .Select(x => new { x.Name, Id = x.StudentId })
                .Paging(2, 10);
                return q;
            },
                @"
SELECT t1.Name AS Name, t1.StudentId AS Id
FROM Student AS t1
WHERE (t1.Address LIKE '%' + @p0 + '%')
ORDER BY t1.Name ASC
OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY");
        }

        [TestMethod]
        public void Paging_using_Skip_and_Take_methods()
        {
            SqlAssert.Query(db =>
            {
                int pageNumber = 5;
                int pageSize = 10;
                IQueryable<Student> s = db.CreateQuery<Student>();
                var q = s.Where(x => x.Address.Contains("City"))
                .OrderBy(x => x.Name)
                .Select(x => new { x.Name, Id = x.StudentId })
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                ;
                return q;
            },
                @"
SELECT t1.Name AS Name, t1.StudentId AS Id
FROM Student AS t1
WHERE (t1.Address LIKE '%' + @p0 + '%')
ORDER BY t1.Name ASC
OFFSET 40 ROWS FETCH NEXT 10 ROWS ONLY");
        }

        [TestMethod]
        public void Paging_query_extension_method_without_OrderBy_test()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Student> s = db.CreateQuery<Student>();
                var q = s.Where(x => x.Address.Contains("City"))
                .Select(x => new { x.Name, Id = x.StudentId })
                .Paging(2, 10)
                ;
                return q;
            },
                @"
SELECT t1.Name AS Name, t1.StudentId AS Id
FROM Student AS t1
WHERE (t1.Address LIKE '%' + @p0 + '%')
ORDER BY @p1 ASC
OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY");
        }

    }
}