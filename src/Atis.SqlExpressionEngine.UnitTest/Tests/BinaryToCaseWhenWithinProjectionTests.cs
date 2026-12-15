using Atis.SqlExpressionEngine.UnitTest.Metadata;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class BinaryToCaseWhenWithinProjectionTests : TestBase
    {
        [TestMethod]
        public void Not_operator_in_projection_expression()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions
                .Select(x => new { x.StudentId, IsActive = !x.IsDeleted, NoScholarship = !x.HasScholarship });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, CASE WHEN NOT (t1.IsDeleted = 1) THEN 1 ELSE 0 END AS IsActive, CASE WHEN NOT (t1.HasScholarship = 1) THEN 1 ELSE 0 END AS NoScholarship
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, CASE WHEN NOT (t1.IsDeleted = 1) THEN cast(1 as bit) ELSE cast(0 as bit) END AS IsActive, CASE WHEN NOT (t1.HasScholarship = 1) THEN cast(1 as bit) ELSE cast(0 as bit) END AS NoScholarship
FROM StudentExtension AS t1");
        }

        [TestMethod]
        public void Select_direct_binary_expression()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<StudentExtension>();
                var q = students.Select(x => x.Age > 18);
                return q;
            },
                @"
SELECT CASE WHEN (t1.Age > @p0) THEN 1 ELSE 0 END AS Col1
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT CASE WHEN (t1.Age > @p0) THEN cast(1 as bit) ELSE cast(0 as bit) END AS Col1
FROM StudentExtension AS t1");
        }

        [TestMethod]
        public void Select_projection_rewrites_binary_comparison()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => new
                {
                x.StudentId,
                IsAdult = x.Age >= 18
                });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, CASE WHEN (t1.Age >= @p0) THEN 1 ELSE 0 END AS IsAdult
FROM Student AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, CASE WHEN (t1.Age >= @p0) THEN cast(1 as bit) ELSE cast(0 as bit) END AS IsAdult
FROM Student AS t1");
        }

        [TestMethod]
        public void Select_projection_with_logical_and_and_binary_subexpr()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<StudentExtension>();
                var q = students.Select(x => new
                {
                x.StudentId,
                IsAllowed = x.Age > 18 && (x.HasScholarship ?? false)
                });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, CASE WHEN ((t1.Age > @p0) AND (COALESCE(t1.HasScholarship, @p1) = 1)) THEN 1 ELSE 0 END AS IsAllowed
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, CASE WHEN ((t1.Age > @p0) AND (COALESCE(t1.HasScholarship, @p1) = 1)) THEN cast(1 as bit) ELSE cast(0 as bit) END AS IsAllowed
FROM StudentExtension AS t1");
        }

        [TestMethod]
        public void Nested_ternary_with_binary_comparisons_is_handled()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<StudentExtension>();
                var q = students.Select(x => new
                {
                x.StudentId,
                Flag = x.StudentType == "Open" ? x.Age > 18 : x.Age > 10
                });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, CASE WHEN (t1.StudentType = @p0) THEN CASE WHEN (t1.Age > @p1) THEN 1 ELSE 0 END ELSE CASE WHEN (t1.Age > @p2) THEN 1 ELSE 0 END END AS Flag
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, CASE WHEN (t1.StudentType = @p0) THEN CASE WHEN (t1.Age > @p1) THEN cast(1 as bit) ELSE cast(0 as bit) END ELSE CASE WHEN (t1.Age > @p2) THEN cast(1 as bit) ELSE cast(0 as bit) END END AS Flag
FROM StudentExtension AS t1");
        }

        [TestMethod]
        public void Coalesce_expression_wraps_inner_binary_correctly()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<StudentExtension>();
                bool? outsideVariable = null;
                var q = students.Select(x => new
                {
                x.StudentId,
                Flag = outsideVariable ?? (x.HasScholarship ?? (x.Age > 10))
                });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, COALESCE(@p0, COALESCE(t1.HasScholarship, CASE WHEN (t1.Age > @p1) THEN 1 ELSE 0 END)) AS Flag
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, COALESCE(@p0, COALESCE(t1.HasScholarship, CASE WHEN (t1.Age > @p1) THEN cast(1 as bit) ELSE cast(0 as bit) END)) AS Flag
FROM StudentExtension AS t1");
        }

        [TestMethod]
        public void String_in_compare_with_boolean_variable_should_translate_to_case_when()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => new { Flag = new[] { "Type1", "Type2" }.Contains(x.StudentType) == true });
                return q;
            },
                @"
SELECT CASE WHEN (CASE WHEN t1.StudentType IN (@p0, @p1) THEN 1 ELSE 0 END = @p2) THEN 1 ELSE 0 END AS Flag
FROM Student AS t1",
                sqlServer: @"
SELECT CASE WHEN (CASE WHEN t1.StudentType IN (@p0, @p1) THEN cast(1 as bit) ELSE cast(0 as bit) END = @p2) THEN cast(1 as bit) ELSE cast(0 as bit) END AS Flag
FROM Student AS t1");
        }

        [TestMethod]
        public void Not_on_string_in_used_in_Select()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Select(x => new { Flag = !(new[] { "Type1", "Type2" }.Contains(x.StudentType)) });
                return q;
            },
                @"
SELECT CASE WHEN NOT t1.StudentType IN (@p0, @p1) THEN 1 ELSE 0 END AS Flag
FROM Student AS t1",
                sqlServer: @"
SELECT CASE WHEN NOT t1.StudentType IN (@p0, @p1) THEN cast(1 as bit) ELSE cast(0 as bit) END AS Flag
FROM Student AS t1");
        }

        [TestMethod()]
        public void Logical_expression_compared_with_true_false_in_projection_should_remove_true_false()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<StudentExtension>();
                var q = students.Select(x => new { x.StudentId, x.Name, NotEndsWith123 = x.Name.EndsWith("123") == false });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, CASE WHEN (CASE WHEN (t1.Name LIKE '%' + @p0) THEN 1 ELSE 0 END = @p1) THEN 1 ELSE 0 END AS NotEndsWith123
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, CASE WHEN (CASE WHEN (t1.Name LIKE '%' + @p0) THEN cast(1 as bit) ELSE cast(0 as bit) END = @p1) THEN cast(1 as bit) ELSE cast(0 as bit) END AS NotEndsWith123
FROM StudentExtension AS t1");
        }

        [TestMethod]
        public void Any_equal_to_other_boolean_field()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<StudentExtension>();
                var studentAttendance = db.CreateQuery<StudentAttendance>();
                var q = students.Select(x => new { x.StudentId, Flag = studentAttendance.Where(y => y.StudentId == x.StudentId).Any() == x.IsDeleted });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, CASE WHEN (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentAttendance AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN 1 ELSE 0 END = t1.IsDeleted) THEN 1 ELSE 0 END AS Flag
FROM StudentExtension AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, CASE WHEN (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentAttendance AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN cast(1 as bit) ELSE cast(0 as bit) END = t1.IsDeleted) THEN cast(1 as bit) ELSE cast(0 as bit) END AS Flag
FROM StudentExtension AS t1");
        }
    }
}
