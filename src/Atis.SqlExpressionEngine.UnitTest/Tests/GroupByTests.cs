using Atis.SqlExpressionEngine.UnitTest.Metadata;
using System;
using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class GroupByTests : TestBase
    {
        [TestMethod]
        public void GroupBy_on_multiple_columns()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .GroupBy(x => new { G1 = x.Address, G2 = x.Age })
            .Select(x => new
            {
                x.Key.G1,
                x.Key.G2,
                MaxStudentId = x.Max(y => y.StudentId),
                TotalLines = x.Count(),
                CL = db.CreateQuery<StudentGrade>().Where(y => y.StudentId == x.Max(z => z.StudentId)).Select(y => y.Grade).FirstOrDefault()
            }),
                @"
SELECT t1.Address AS G1, t1.Age AS G2, Max(t1.StudentId) AS MaxStudentId, Count(1) AS TotalLines, (
SELECT TOP (1) t2.Grade AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = Max(t1.StudentId))
) AS CL
FROM Student AS t1
GROUP BY t1.Address, t1.Age");
        }

        [TestMethod]
        public void GroupBy_on_single_column()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .GroupBy(x => x.Address)
            .Select(x => new { Add = x.Key, TotalLines = x.Count(), MaxLine = x.Max(y => y.StudentId) }),
                @"
SELECT t1.Address AS Add, Count(1) AS TotalLines, Max(t1.StudentId) AS MaxLine
FROM Student AS t1
GROUP BY t1.Address");
        }

        [TestMethod]
        public void Count_with_a_predicate_has_no_else_branch()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .GroupBy(x => x.Address)
            .Select(x => new { Add = x.Key, Adults = x.Count(y => y.Age > 5) }),
                @"
SELECT t1.Address AS Add, Count(CASE WHEN (t1.Age > @p0) THEN @p1 END) AS Adults
FROM Student AS t1
GROUP BY t1.Address");
        }

        [TestMethod]
        public void Average_and_LongCount_on_a_group()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .GroupBy(x => x.Address)
            .Select(x => new { Add = x.Key, Avg = x.Average(y => y.Age), Big = x.LongCount() }),
                @"
SELECT t1.Address AS Add, Avg(CAST(t1.Age AS float)) AS Avg, Count_Big(1) AS Big
FROM Student AS t1
GROUP BY t1.Address");
        }

        [TestMethod]
        public void Aggregate_without_selector_after_Select_on_a_group()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .GroupBy(x => x.Address)
            .Select(x => new { Add = x.Key, Total = x.Select(y => y.Age).Sum(), Hi = x.Select(y => y.Age).Max() }),
                @"
SELECT t1.Address AS Add, (
SELECT Sum(t2.Col1) AS Col1
FROM (
SELECT t3.Age AS Col1
FROM Student AS t3
WHERE (t1.Address = t3.Address)
) AS t2
) AS Total, (
SELECT Max(t4.Col1) AS Col1
FROM (
SELECT t5.Age AS Col1
FROM Student AS t5
WHERE (t1.Address = t5.Address)
) AS t4
) AS Hi
FROM Student AS t1
GROUP BY t1.Address");
        }

        [TestMethod]
        public void GroupBy_on_single_column_then_join_the_result_with_other_table()
        {
            SqlAssert.Call(db => db.CreateQuery<StudentGrade>()
            .GroupBy(x => x.StudentId)
            .Select(x => x.Key)
            .LeftJoin(db.CreateQuery<Student>(), (g, s) => new { g, s }, j => j.g == j.s.StudentId),
                @"
SELECT t1.Col1 AS g, t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship
FROM (
SELECT t3.StudentId AS Col1
FROM StudentGrade AS t3
GROUP BY t3.StudentId
) AS t1
LEFT JOIN Student AS t2 ON (t1.Col1 = t2.StudentId)");
        }


        [TestMethod]
        public void GroupBy_on_single_column_then_join__the_result_with_other_table_and_perform_a_function_on_GroupBy_result_in_join_condition()
        {
            SqlAssert.Call(db => db.CreateQuery<StudentGrade>()
            .GroupBy(x => x.StudentId)
            .Select(x => x.Key)
            .LeftJoin(db.CreateQuery<Student>(), (g, s) => new { g, s }, j => j.g.Substring(0, 5) == j.s.StudentId),
                @"
SELECT t1.Col1 AS g, t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship
FROM (
SELECT t3.StudentId AS Col1
FROM StudentGrade AS t3
GROUP BY t3.StudentId
) AS t1
LEFT JOIN Student AS t2 ON (SubString(t1.Col1, @p0, @p1) = t2.StudentId)",
                sqlServer: @"
SELECT t1.Col1 AS g, t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship
FROM (
SELECT t3.StudentId AS Col1
FROM StudentGrade AS t3
GROUP BY t3.StudentId
) AS t1
LEFT JOIN Student AS t2 ON (SUBSTRING(t1.Col1, (@p0) + 1, @p1) = t2.StudentId)");
        }

        [TestMethod]
        public void Use_GroupBy_sub_query_in_From_query_method_data_source()
        {
            SqlAssert.Query(db => db.Source().From(() => new
            {
                g = db.CreateQuery<StudentGrade>().GroupBy(x => x.StudentId).Select(x => x.Key).Schema(),
                s = QueryExtensions.Table<Student>(),
            })
            .LeftJoin(x => x.s, x => x.g == x.s.StudentId),
                @"
SELECT t1.Col1 AS g, t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship
FROM (
SELECT t3.StudentId AS Col1
FROM StudentGrade AS t3
GROUP BY t3.StudentId
) AS t1
LEFT JOIN Student AS t2 ON (t1.Col1 = t2.StudentId)");
        }


        [TestMethod]
        public void Complex_GroupBy_with_Having_then_projection_with_multiple_aggregates()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.GroupBy(x => new { x.ManagerId, x.Department })
                .Having(x => x.Count() > 1)
                .Select(b => new { b.Key.ManagerId, b.Key.Department, TotalLines = b.Count(), MaxV = b.Max(y => y.EmployeeId) })
                .Select(c => c.MaxV)
                ;
                return q;
            },
                @"
SELECT t1.MaxV AS Col1
FROM (
SELECT t2.ManagerId AS ManagerId, t2.Department AS Department, Count(1) AS TotalLines, Max(t2.EmployeeId) AS MaxV
FROM Employee AS t2
GROUP BY t2.ManagerId, t2.Department
HAVING (Count(1) > @p0)
) AS t1");
        }

        [TestMethod]
        public void Complex_GroupBy_with_Having_then_Select_OrderBy_Where_then_again_Select()
        {
            var d = new DateTime(2020, 1, 1);
            // The Select before the OrderBy makes it a projection, so the Where after the OrderBy wraps the query.
            // An ORDER BY cannot stay inside that derived table without TOP, so the engine refuses it.
            SqlAssert.Fails<NotSupportedException>(db => db.CreateQuery<Student>()
                        .Where(x => x.StudentId == "123")
                        .Where(x => x.RecordCreateDate > d)
                        .GroupBy(x => new { x.CountryID, x.StudentType })
                        .Having(x => x.Count() > 1)
                        .Select(x => new { x.Key.CountryID, SType = x.Key.StudentType, MaxAdmDate = x.Max(y => y.AdmissionDate) })
                        .OrderBy(x => x.CountryID)
                        .Where(x => x.SType == "345")
                        .Select(x => x.CountryID),
                "OrderBy", "derived table");
        }

        [TestMethod]
        public void Where_on_GroupBy_should_translate_to_Having()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Student> s = db.CreateQuery<Student>();
                var q = s.Where(x => x.Address.Contains("City"))
                .GroupBy(x => x.Name)
                .Where(x => x.Max(y => y.Age) > 20)
                .Select(x => new { Name = x.Key, TotalLines = x.Count() })
                ;
                return q;
            },
                @"
SELECT t1.Name AS Name, Count(1) AS TotalLines
FROM Student AS t1
WHERE (t1.Address LIKE '%' + @p0 + '%')
GROUP BY t1.Name
HAVING (Max(t1.Age) > @p1)");
        }


        [TestMethod]
        public void SelectMany_GroupBy_on_single_column_without_Select_at_the_end()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Employee>();
                var q = students
                .SelectMany(s => s.NavDegrees)
                .GroupBy(c => c.University);
                return q;
            },
                @"
SELECT t1.University AS Col1
FROM Employee AS t2
INNER JOIN EmployeeDegree AS t1 ON (t2.EmployeeId = t1.EmployeeId)
GROUP BY t1.University");
        }


        [TestMethod]
        public void SelectMany_GroupBy_on_multiple_columns_without_Select_at_the_end()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Employee>();
                var q = students
                .SelectMany(s => s.NavDegrees)
                .GroupBy(c => new { g1 = c.University, g2 = c.Degree } );
                return q;
            },
                @"
SELECT t1.University AS g1, t1.Degree AS g2
FROM Employee AS t2
INNER JOIN EmployeeDegree AS t1 ON (t2.EmployeeId = t1.EmployeeId)
GROUP BY t1.University, t1.Degree");
        }

        [TestMethod]
        public void GroupBy_Aggregate_Then_Filter_Test()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();

                var q = employees
                .GroupBy(s => s.Department)
                .Select(g => new { Department = g.Key, Count = g.Count() })
                .Where(x => x.Count > 2);
                return q;
            },
                @"
SELECT t1.Department AS Department, t1.Count AS Count
FROM (
SELECT t2.Department AS Department, Count(1) AS Count
FROM Employee AS t2
GROUP BY t2.Department
) AS t1
WHERE (t1.Count > @p0)");
        }

        [TestMethod]
        public void Where_Select_GroupBy_Select_Test()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();

                var q = employees
                .Where(e => e.Department != null)
                .Select(e => new { e.Name, e.Department })
                .GroupBy(x => x.Department)
                .Select(g => new { Department = g.Key, Count = g.Count() });
                return q;
            },
                @"
SELECT t1.Department AS Department, Count(1) AS Count
FROM (
SELECT t2.Name AS Name, t2.Department AS Department
FROM Employee AS t2
WHERE (t2.Department IS NOT NULL)
) AS t1
GROUP BY t1.Department");
        }

        [TestMethod]
        public void GroupBy_MultipleKeys_With_MultipleAggregates_Test()
        {
            SqlAssert.Query(db =>
            {
                var invoiceDetails = db.CreateQuery<InvoiceDetail>();

                var q = invoiceDetails
                .GroupBy(i => new { i.InvoiceId, i.ItemId })
                .Select(g => new
                {
                g.Key.InvoiceId,
                g.Key.ItemId,
                TotalQty = g.Sum(x => x.Quantity),
                TotalAmount = g.Sum(x => x.UnitPrice * x.Quantity)
                });
                return q;
            },
                @"
SELECT t1.InvoiceId AS InvoiceId, t1.ItemId AS ItemId, Sum(t1.Quantity) AS TotalQty, Sum((t1.UnitPrice * t1.Quantity)) AS TotalAmount
FROM InvoiceDetail AS t1
GROUP BY t1.InvoiceId, t1.ItemId");
        }

        [TestMethod]
        public void Select_Nested_GroupBy_In_SubQuery_Test()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();

                // although we don't recommend IQueryable<> to be selected within projection,
                // however, engine translates these sub-queries as outer apply

                var q = employees
                .Select(e => new
                {
                e.Name,
                DegreeGroups = e.NavDegrees                                     // this sub-query will be translated to outer-apply
                .GroupBy(d => d.University)
                .Select(g => new { University = g.Key, TotalDegrees = g.Count() })
                .FirstOrDefault()
                });
                return q;
            },
                @"
SELECT t1.Name AS Name, t2.University AS University, t2.TotalDegrees AS TotalDegrees
FROM Employee AS t1
OUTER APPLY (
SELECT TOP (1) t3.University AS University, Count(1) AS TotalDegrees
FROM EmployeeDegree AS t3
WHERE (t1.EmployeeId = t3.EmployeeId)
GROUP BY t3.University
) AS t2");
        }

        [TestMethod]
        public void GroupBy_with_Having()
        {
            SqlAssert.Query(db =>
            {
                var studentAttendance = db.CreateQuery<StudentAttendance>();
                var q = studentAttendance
                .GroupBy(x => new { x.AttendanceDate.Value.Year, x.AttendanceDate.Value.Day })
                .Having(a => a.Count() > 1)
                .Select(b => new { b.Key.Year, b.Key.Day, TotalLines = b.Count(), MaxDate = b.Max(y => y.AttendanceDate) })
                .Select(c => c.MaxDate)
                ;
                return q;
            },
                @"
SELECT t1.MaxDate AS Col1
FROM (
SELECT DATEPART(Year, t2.AttendanceDate) AS Year, DATEPART(Day, t2.AttendanceDate) AS Day, Count(1) AS TotalLines, Max(t2.AttendanceDate) AS MaxDate
FROM StudentAttendance AS t2
GROUP BY DATEPART(Year, t2.AttendanceDate), DATEPART(Day, t2.AttendanceDate)
HAVING (Count(1) > @p0)
) AS t1");
        }

        [TestMethod]
        public void GroupBy_with_Having_then_Select_OrderBy_Where_Select()
        {
            var d = new DateTime(2020, 1, 1);
            // The Select before the OrderBy makes it a projection, so the Where after the OrderBy wraps the query.
            // An ORDER BY cannot stay inside that derived table without TOP, so the engine refuses it.
            SqlAssert.Fails<NotSupportedException>(db => db.CreateQuery<Student>()
                        .Where(x => x.StudentId == "123")
                        .Where(x => x.RecordCreateDate > d)
                        .GroupBy(x => new { x.CountryID, x.StudentType })
                        .Having(x => x.Count() > 1)
                        .Select(x => new { x.Key.CountryID, SType = x.Key.StudentType, MaxAdmDate = x.Max(y => y.AdmissionDate) })
                        .OrderBy(x => x.CountryID)
                        .Where(x => x.SType == "345")
                        .Select(x => x.CountryID),
                "OrderBy", "derived table");
        }

        [TestMethod]
        public void GroupBy_on_year_month()
        {
            SqlAssert.Query(db =>
            {
                var studentAttendances = db.CreateQuery<StudentAttendance>();
                var q = studentAttendances
                .GroupBy(x => new { x.AttendanceDate.Value.Year, x.AttendanceDate.Value.Month })
                .Select(x => new { x.Key.Year, x.Key.Month, TotalLines = x.Count() })
                ;
                return q;
            },
                @"
SELECT DATEPART(Year, t1.AttendanceDate) AS Year, DATEPART(Month, t1.AttendanceDate) AS Month, Count(1) AS TotalLines
FROM StudentAttendance AS t1
GROUP BY DATEPART(Year, t1.AttendanceDate), DATEPART(Month, t1.AttendanceDate)");
        }

        [TestMethod]
        public void GroupBy_on_fields_select_all_fields_then_again_group_by_on_1_field_then_having_and_select()
        {
            SqlAssert.Query(db =>
            {
                var studentAttendances = db.CreateQuery<StudentAttendance>();
                var q = studentAttendances
                .GroupBy(x => new { x.StudentId, x.AttendanceDate.Value.Year, x.AttendanceDate.Value.Month })
                .Select(x => new { x.Key.StudentId, x.Key.Year, x.Key.Month })
                .GroupBy(x => new { x.StudentId })
                .Where(x => x.Min(y => y.Year) == 2002)
                .Select(x => new { ID = x.Key.StudentId, TotalLines = x.Count() })
                ;
                return q;
            },
                @"
SELECT t1.StudentId AS ID, Count(1) AS TotalLines
FROM (
SELECT t2.StudentId AS StudentId, DATEPART(Year, t2.AttendanceDate) AS Year, DATEPART(Month, t2.AttendanceDate) AS Month
FROM StudentAttendance AS t2
GROUP BY t2.StudentId, DATEPART(Year, t2.AttendanceDate), DATEPART(Month, t2.AttendanceDate)
) AS t1
GROUP BY t1.StudentId
HAVING (Min(t1.Year) = @p0)");
        }

        [TestMethod]
        public void Full_Key_anonymous_object_selection()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.GroupBy(x => new { x.StudentType, x.CountryID })
                .Select(x => x.Key)
                .OrderBy(x => x.CountryID);
                return q;
            },
                @"
SELECT t1.StudentType AS StudentType, t1.CountryID AS CountryID
FROM Student AS t1
GROUP BY t1.StudentType, t1.CountryID
ORDER BY CountryID ASC");
        }

        [TestMethod]
        public void GroupBy_select_non_grouped_field_using_String_Join()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students
                .GroupBy(x => x.CountryID)
                .Select(g => new { CountryId = g.Key, StudentTypes = string.Join(", ", g.Select(y => y.StudentType)) });
                return q;
            },
                @"
SELECT t1.CountryID AS CountryId, JoinAggregate(t1.StudentType, @p0) AS StudentTypes
FROM Student AS t1
GROUP BY t1.CountryID",
                sqlServer: @"
SELECT t1.CountryID AS CountryId, STRING_AGG(t1.StudentType, @p0) AS StudentTypes
FROM Student AS t1
GROUP BY t1.CountryID");
        }

        [TestMethod]
        public void GroupBy_with_String_Agg()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students
                .GroupBy(x => x.CountryID)
                .Select(g => new { CountryId = g.Key, StudentTypes = Atis.Orm.SqlServer.SqlServerFunctions.String_Agg(g.SelectField(y => y.StudentType), ", ") });
                return q;
            },
                @"
SELECT t1.CountryID AS CountryId, String_Agg(t1.StudentType, @p0) AS StudentTypes
FROM Student AS t1
GROUP BY t1.CountryID");
        }


        [TestMethod]
        public void String_Concat_on_GroupBy()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students
                .GroupBy(x => x.CountryID)
                .Select(g => new { CountryId = g.Key, StudentTypes = string.Concat(g.Select(y => y.StudentType)) });
                return q;
            },
                @"
SELECT t1.CountryID AS CountryId, ConcatAggregate(t1.StudentType) AS StudentTypes
FROM Student AS t1
GROUP BY t1.CountryID",
                sqlServer: @"
SELECT t1.CountryID AS CountryId, STRING_AGG(t1.StudentType, '') AS StudentTypes
FROM Student AS t1
GROUP BY t1.CountryID");
        }




        [TestMethod]
        public void Queryable_Selecting_Grouped_row()
        {
            SqlAssert.Query(db =>
            {
                var people = db.CreateQuery<Person>();
                var q = people
                .GroupBy(e => e.FirstName)
                .Select(
                g => g.OrderBy(e => e.FirstName)
                .ThenBy(e => e.LastName)
                .FirstOrDefault())
                ;
                //.SelectMany(e => e.Select(z => z.GoodsSerial));
                return q;
            },
                @"
SELECT t1.Id AS Id, t1.Age AS Age, t1.FirstName AS FirstName, t1.LastName AS LastName, t1.MiddleInitial AS MiddleInitial
FROM (
SELECT t2.FRST_NM AS Col1
FROM dbo.Person AS t2
GROUP BY t2.FRST_NM
) AS t3
OUTER APPLY (
SELECT TOP (1) t4.ID AS Id, t4.AGE AS Age, t4.FRST_NM AS FirstName, t4.LAST_NM AS LastName, t4.MID_INIT AS MiddleInitial
FROM dbo.Person AS t4
WHERE (t3.Col1 = t4.FRST_NM)
ORDER BY t4.FRST_NM ASC, t4.LAST_NM ASC
) AS t1");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_1()
        {
            SqlAssert.Query(db =>
            {
                var people = db.CreateQuery<Person>();
                var q = people
                .Select(
                p => new
                {
                p.FirstName,
                FullName = p.FirstName + " " + p.MiddleInitial + " " + p.LastName
                })
                .GroupBy(p => p.FirstName)
                .Select(g => g.First())
                .Take(1);
                return q;
            },
                @"
SELECT TOP (1) t1.FirstName AS FirstName, t1.FullName AS FullName
FROM (
SELECT t2.FirstName AS Col1
FROM (
SELECT t3.FRST_NM AS FirstName, ((((t3.FRST_NM + @p0) + t3.MID_INIT) + @p1) + t3.LAST_NM) AS FullName
FROM dbo.Person AS t3
) AS t2
GROUP BY t2.FirstName
) AS t4
OUTER APPLY (
SELECT TOP (1) t5.FirstName AS FirstName, t5.FullName AS FullName
FROM (
SELECT t3.FRST_NM AS FirstName, ((((t3.FRST_NM + @p2) + t3.MID_INIT) + @p3) + t3.LAST_NM) AS FullName
FROM dbo.Person AS t3
) AS t5
WHERE (t4.Col1 = t5.FirstName)
) AS t1");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_2()
        {
            SqlAssert.Query(db =>
            {
                var people = db.CreateQuery<Person>();
                var q = people
                .Where(e => e.MiddleInitial == "Q" && e.Age == 20)
                .Select(p1 => new { p1.LastName, CP = new { p1.FirstName, p1.Id } })
                .GroupBy(e => e.LastName)
                .Select(g => g.First().CP.FirstName)
                .OrderBy(e => e.Length);
                return q;
            },
                @"
SELECT (
SELECT TOP (1) t1.FirstName AS Col1
FROM (
SELECT t2.FirstName AS FirstName, t2.Id AS Id
FROM (
SELECT t3.LAST_NM AS LastName, t3.FRST_NM AS FirstName, t3.ID AS Id
FROM dbo.Person AS t3
WHERE ((t3.MID_INIT = @p0) AND (t3.AGE = @p1))
) AS t2
WHERE (t4.LastName = t2.LastName)
) AS t1
) AS Col1
FROM (
SELECT t3.LAST_NM AS LastName, t3.FRST_NM AS FirstName, t3.ID AS Id
FROM dbo.Person AS t3
WHERE ((t3.MID_INIT = @p2) AND (t3.AGE = @p3))
) AS t4
GROUP BY t4.LastName
ORDER BY CharLength((
SELECT TOP (1) t1.FirstName AS Col1
FROM (
SELECT t2.FirstName AS FirstName, t2.Id AS Id
FROM (
SELECT t3.LAST_NM AS LastName, t3.FRST_NM AS FirstName, t3.ID AS Id
FROM dbo.Person AS t3
WHERE ((t3.MID_INIT = @p4) AND (t3.AGE = @p5))
) AS t2
WHERE (t4.LastName = t2.LastName)
) AS t1
)) ASC",
                sqlServer: @"
SELECT (
SELECT TOP (1) t1.FirstName AS Col1
FROM (
SELECT t2.FirstName AS FirstName, t2.Id AS Id
FROM (
SELECT t3.LAST_NM AS LastName, t3.FRST_NM AS FirstName, t3.ID AS Id
FROM dbo.Person AS t3
WHERE ((t3.MID_INIT = @p0) AND (t3.AGE = @p1))
) AS t2
WHERE (t4.LastName = t2.LastName)
) AS t1
) AS Col1
FROM (
SELECT t3.LAST_NM AS LastName, t3.FRST_NM AS FirstName, t3.ID AS Id
FROM dbo.Person AS t3
WHERE ((t3.MID_INIT = @p2) AND (t3.AGE = @p3))
) AS t4
GROUP BY t4.LastName
ORDER BY LEN((
SELECT TOP (1) t1.FirstName AS Col1
FROM (
SELECT t2.FirstName AS FirstName, t2.Id AS Id
FROM (
SELECT t3.LAST_NM AS LastName, t3.FRST_NM AS FirstName, t3.ID AS Id
FROM dbo.Person AS t3
WHERE ((t3.MID_INIT = @p4) AND (t3.AGE = @p5))
) AS t2
WHERE (t4.LastName = t2.LastName)
) AS t1
)) ASC");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_3()
        {
            SqlAssert.Query(db =>
            {
                var peopleList = db.CreateQuery<Person>();
                var shoeList = db.CreateQuery<Shoes>();
                var q = (from person in peopleList
                join shoes in shoeList on person.Age equals shoes.Age
                group shoes by shoes.Style
                into people
                select new
                {
                people.Key,
                Style = people.Select(p => p.Style).FirstOrDefault(),
                Count = people.Count()
                });
                return q;
            },
                @"
SELECT t1.Style AS Key, (
SELECT TOP (1) t2.Style AS Col1
FROM (
SELECT t3.Id AS Id, t3.Age AS Age, t3.Style AS Style, t3.PersonId AS PersonId
FROM dbo.Person AS t4
INNER JOIN Shoes AS t3 ON (t4.AGE = t3.Age)
WHERE (t1.Style = t3.Style)
) AS t2
) AS Style, Count(1) AS Count
FROM dbo.Person AS t5
INNER JOIN Shoes AS t1 ON (t5.AGE = t1.Age)
GROUP BY t1.Style");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_4()
        {
            SqlAssert.Query(db =>
            {
                var people = db.CreateQuery<Person>();
                var q = people
                .GroupBy(e => e.FirstName)
                .Select(g => g.First().LastName)
                .OrderBy(e => e);
                return q;
            },
                @"
SELECT (
SELECT TOP (1) t1.LAST_NM AS Col1
FROM dbo.Person AS t1
WHERE (t2.FRST_NM = t1.FRST_NM)
) AS Col1
FROM dbo.Person AS t2
GROUP BY t2.FRST_NM
ORDER BY Col1 ASC");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_5()
        {
            SqlAssert.Query(db =>
            {
                var people = db.CreateQuery<Person>();
                var q = people
                .Where(e => e.Age == 20)
                .GroupBy(e => e.Id)
                .Select(g => g.First().MiddleInitial)
                .OrderBy(e => e);
                return q;
            },
                @"
SELECT (
SELECT TOP (1) t1.MID_INIT AS Col1
FROM dbo.Person AS t1
WHERE (t1.AGE = @p0) AND (t2.ID = t1.ID)
) AS Col1
FROM dbo.Person AS t2
WHERE (t2.AGE = @p1)
GROUP BY t2.ID
ORDER BY Col1 ASC");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_6()
        {
            SqlAssert.Query(db =>
            {
                var people = db.CreateQuery<Person>();
                var size = 11;
                var q = people
                .Where(
                p1 => p1.NavFeet().Size == size
                && p1.MiddleInitial != null
                && p1.NavFeet().Id != 1)
                .GroupBy(
                p2 => new
                {
                p2.NavFeet().Size,
                p2.NavFeet().Person.LastName
                })
                .Select(
                g => new
                {
                g.Key.LastName,
                g.Key.Size,
                Min = g.Min(p3 => p3.NavFeet().Size),
                });
                return q;
            },
                @"
SELECT t1.LAST_NM AS LastName, t2.Size AS Size, Min(t2.Size) AS Min
FROM dbo.Person AS t3
LEFT JOIN Feet AS t2 ON (t3.ID = t2.PersonId)
LEFT JOIN dbo.Person AS t1 ON (t1.ID = t2.Id)
WHERE (((t2.Size = @p0) AND (t3.MID_INIT IS NOT NULL)) AND (t2.Id <> @p1))
GROUP BY t2.Size, t1.LAST_NM");
        }

        [TestMethod]
        public void Queryable_Selecting_Grouped_9()
        {
            SqlAssert.Fails<NotSupportedException>(db =>
            {
                var peopleList = db.CreateQuery<Person>();
                var shoesList = db.CreateQuery<Shoes>();
                var q = from Person person1
                      in from Person person2
                             in peopleList
                     select person2
                    join Shoes shoes
                        in shoesList
                        on person1.Age equals shoes.Age
                    group shoes by
                        new
                        {
                            person1.Id,
                            shoes.Style,
                            shoes.Age
                        }
                    into temp
                    select
                        new
                        {
                            temp.Key.Id,
                            temp.Key.Age,
                            temp.Key.Style,
                            Values = from t
                                            in temp
                                     select
                                             new
                                             {
                                                 t.Id,
                                                 t.Style,
                                                 t.Age,
                                             }
                        };

                return q;
            },
                "projection of a grouped query", "cannot be loaded as a separate query");
        }
    }
}
