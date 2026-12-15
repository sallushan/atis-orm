using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class StringFunctionTests : TestBase
    {
        [TestMethod]
        public void String_Concat_method_test()
        {
            SqlAssert.Query(db => db.Source().Select(() => new { C1 = string.Concat(new object[] { "1", 2, "3" }), C2 = string.Concat("abc", "def") }),
                @"
SELECT t1.C1 AS C1, t1.C2 AS C2
FROM (SELECT Concat(@p0, @p1, @p2) AS C1, Concat(@p3, @p4) AS C2) AS t1",
                sqlServer: @"
SELECT t1.C1 AS C1, t1.C2 AS C2
FROM (SELECT CONCAT(@p0, @p1, @p2) AS C1, CONCAT(@p3, @p4) AS C2) AS t1");
        }

        [TestMethod]
        public void String_Join_method_test()
        {
            SqlAssert.Query(db => db.Source().Select(() => new { C1 = string.Join(", ", new object[] { "1", 2, "3" }), C2 = string.Join(", ", new string[] { "abc", "def" }) }),
                @"
SELECT t1.C1 AS C1, t1.C2 AS C2
FROM (SELECT Join(@p0, @p1, @p2, @p3) AS C1, Join(@p4, @p5, @p6) AS C2) AS t1",
                sqlServer: @"
SELECT t1.C1 AS C1, t1.C2 AS C2
FROM (SELECT CONCAT_WS(@p0, @p1, @p2, @p3) AS C1, CONCAT_WS(@p4, @p5, @p6) AS C2) AS t1");
        }

        [TestMethod]
        public void ToString_method_should_translate_to_cast_test()
        {
            SqlAssert.Query(db => db.Source().Select(() => new { C1 = 123.ToString(), C2 = 123.456.ToString() }),
                @"
SELECT t1.C1 AS C1, t1.C2 AS C2
FROM (SELECT CAST(@p0 AS NonUnicodeString(MAX)) AS C1, CAST(@p1 AS NonUnicodeString(MAX)) AS C2) AS t1");
        }

        [TestMethod]
        public void String_compare()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Where(x => string.Compare(x.Name, "A") > 0);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.Name > @p0)");
        }

        [TestMethod]
        public void String_CompareTo()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Where(x => x.Name.CompareTo("A") >= 0);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.Name >= @p0)");
        }

        [TestMethod]
        public void String_different_method_calls()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => new
                {
                C1 = x.Name.Trim(),
                C2 = x.Name.TrimStart(),
                C3 = x.Name.TrimEnd(),
                C4 = x.Name.IndexOf("a"),
                C5 = x.Name.Length,
                C6 = x.Name.Replace("a", "b"),
                C7 = x.Name.ToUpper(),
                C8 = x.Name.ToLower(),
                C9 = x.Name.Substring(4),
                C10 = x.Name.Substring(6, 3),
                });
                return q;
            },
                @"
SELECT Trim(t1.Name) AS C1, TrimStart(t1.Name) AS C2, TrimEnd(t1.Name) AS C3, CharIndex(t1.Name, @p0) AS C4, CharLength(t1.Name) AS C5, Replace(t1.Name, @p1, @p2) AS C6, ToUpper(t1.Name) AS C7, ToLower(t1.Name) AS C8, SubString(t1.Name, @p3) AS C9, SubString(t1.Name, @p4, @p5) AS C10
FROM Student AS t1",
                sqlServer: @"
SELECT TRIM(t1.Name) AS C1, LTRIM(t1.Name) AS C2, RTRIM(t1.Name) AS C3, CHARINDEX(@p0, t1.Name) - 1 AS C4, LEN(t1.Name) AS C5, REPLACE(t1.Name, @p1, @p2) AS C6, UPPER(t1.Name) AS C7, LOWER(t1.Name) AS C8, SUBSTRING(t1.Name, (@p3) + 1, LEN(t1.Name)) AS C9, SUBSTRING(t1.Name, (@p4) + 1, @p5) AS C10
FROM Student AS t1");
        }

        [TestMethod]
        public void String_Aggregate_function_test()
        {
            SqlAssert.Query(db => from e in db.CreateQuery<Employee>()
                    join ed in db.CreateQuery<EmployeeDegree>()
                                    .GroupBy(x => x.EmployeeId)
                                    .Select(x => new { EmployeeId = x.Key, Degrees = string.Join(", ", x.Select(y => y.Degree)) })
                                    on e.EmployeeId equals ed.EmployeeId
                    select new { e.EmployeeId, e.Name, ed.Degrees }, @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degrees AS Degrees
FROM Employee AS t1
INNER JOIN (
SELECT t3.EmployeeId AS EmployeeId, JoinAggregate(t3.Degree, @p0) AS Degrees
FROM EmployeeDegree AS t3
GROUP BY t3.EmployeeId
) AS t2 ON (t1.EmployeeId = t2.EmployeeId)",
                sqlServer: @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degrees AS Degrees
FROM Employee AS t1
INNER JOIN (
SELECT t3.EmployeeId AS EmployeeId, STRING_AGG(t3.Degree, @p0) AS Degrees
FROM EmployeeDegree AS t3
GROUP BY t3.EmployeeId
) AS t2 ON (t1.EmployeeId = t2.EmployeeId)");
        }
    }
}
