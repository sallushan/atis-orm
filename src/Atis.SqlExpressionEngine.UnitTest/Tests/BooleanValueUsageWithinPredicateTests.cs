using Atis.SqlExpressionEngine.UnitTest.Metadata;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class BooleanValueUsageWithinPredicateTests : TestBase
    {
        [TestMethod]
        public void Not_operator_on_boolean_field_in_where()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions
                .Where(x => !x.IsDeleted && !(x.HasScholarship ?? false))
                .Select(x => new { x.StudentId, x.Name });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name
FROM StudentExtension AS t1
WHERE (NOT (t1.IsDeleted = 1) AND NOT (COALESCE(t1.HasScholarship, @p0) = 1))");
        }


        [TestMethod]
        public void Direct_boolean_field_selected_in_Where_predicate()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Where(x => x.HasScholarship ?? false).Select(x => new { x.StudentId, x.Name });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name
FROM Student AS t1
WHERE (COALESCE(t1.HasScholarship, @p0) = 1)");
        }

        [TestMethod]
        public void Sql_function_usage_within_linq_expression()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students
                .Where(x => x.CountryID == "123" && IsAsianCountry(x.CountryID, x.Age > 18))
                .Select(x => new { x.StudentId, x.Name, IsAsianCountry = IsAsianCountry(x.CountryID, !(x.Age > 18)) });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, dbo.FUNC_IS_ASIAN_COUNTRY(t1.CountryID, CASE WHEN NOT (t1.Age > @p0) THEN 1 ELSE 0 END) AS IsAsianCountry
FROM Student AS t1
WHERE ((t1.CountryID = @p1) AND (dbo.FUNC_IS_ASIAN_COUNTRY(t1.CountryID, CASE WHEN (t1.Age > @p2) THEN 1 ELSE 0 END) = 1))",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, dbo.FUNC_IS_ASIAN_COUNTRY(t1.CountryID, CASE WHEN NOT (t1.Age > @p0) THEN cast(1 as bit) ELSE cast(0 as bit) END) AS IsAsianCountry
FROM Student AS t1
WHERE ((t1.CountryID = @p1) AND (dbo.FUNC_IS_ASIAN_COUNTRY(t1.CountryID, CASE WHEN (t1.Age > @p2) THEN cast(1 as bit) ELSE cast(0 as bit) END) = 1))");
        }

        [SqlFunction("dbo.FUNC_IS_ASIAN_COUNTRY")]
        [Atis.Orm.Annotations.SqlFunction(FunctionName = "dbo.FUNC_IS_ASIAN_COUNTRY")]
        public static bool IsAsianCountry(string countryId, bool useDefault)
        {
            throw new NotImplementedException();
        }


        [TestMethod]
        public void Where_clause_rewrites_nullable_bool_to_equal_true()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();            
                var q = studentExtensions.Where(x => x.HasScholarship ?? false).Select(x=> new { x.StudentId, x.Name });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name
FROM StudentExtension AS t1
WHERE (COALESCE(t1.HasScholarship, @p0) = 1)");
        }


        [TestMethod]
        public void OrElse_expression_rewrites_left_side()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions.Where(x => (x.HasScholarship ?? false) || x.IsDeleted == false).Select(x => new { x.StudentId, x.Name });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name
FROM StudentExtension AS t1
WHERE ((COALESCE(t1.HasScholarship, @p0) = 1) OR (t1.IsDeleted = @p1))");
        }

        [TestMethod]
        public void Select_projection_does_not_rewrite()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions.Select(x => new { Flag = x.IsDeleted });
                return q;
            },
                @"
SELECT t1.IsDeleted AS Flag
FROM StudentExtension AS t1");
        }


        [TestMethod]
        public void OrderBy_does_not_rewrite()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions.OrderBy(x => x.HasScholarship).Select(x => new { x.StudentId, x.Name, x.IsDeleted }).OrderBy(x => x.IsDeleted);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.IsDeleted AS IsDeleted
FROM StudentExtension AS t1
ORDER BY t1.HasScholarship ASC, IsDeleted ASC");
        }


        [TestMethod]
        public void GroupBy_does_not_rewrite()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions.GroupBy(x => x.IsDeleted);
                return q;
            },
                @"
SELECT t1.IsDeleted AS Col1
FROM StudentExtension AS t1
GROUP BY t1.IsDeleted");
        }

        // `Any()` alone becomes a bare `exists(...)` predicate, but comparing it with a bool
        // makes it a *value*, so it is wrapped in a `case when ... then 1 else 0 end` first
        // and only then compared.
        // NOTE: the bool variable shows up as 1/0 only because this test translator prints
        // parameter values inline (see SqlExpressionTranslator.TranslateSqlParameterExpression).
        // It is a real SqlParameterExpression -- the ORM renders it as @p, see
        // AtisOrmTests.Sub_query_Any_compared_with_bool_variable_parameterizes_the_variable.
        [TestMethod]
        public void Sub_query_Any_compared_with_bool_variable()
        {
            SqlAssert.Query(db =>
            {
                var flag = true;
                var students = db.CreateQuery<Student>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = students.Where(x => studentGrades.Where(y => y.StudentId == x.StudentId).Any() == flag);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN 1 ELSE 0 END = @p1)",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN cast(1 as bit) ELSE cast(0 as bit) END = @p1)");
        }

        [TestMethod]
        public void Sub_query_Any_with_predicate_compared_with_false_bool_variable()
        {
            SqlAssert.Query(db =>
            {
                var flag = false;
                var students = db.CreateQuery<Student>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = students.Where(x => studentGrades.Any(y => y.StudentId == x.StudentId) == flag);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN 1 ELSE 0 END = @p1)",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN cast(1 as bit) ELSE cast(0 as bit) END = @p1)");
        }

        [TestMethod]
        public void Sub_query_Any_not_equal_bool_variable()
        {
            SqlAssert.Query(db =>
            {
                var flag = true;
                var students = db.CreateQuery<Student>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = students.Where(x => studentGrades.Any(y => y.StudentId == x.StudentId) != flag);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN 1 ELSE 0 END <> @p1)",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN cast(1 as bit) ELSE cast(0 as bit) END <> @p1)");
        }

        // In a projection the comparison itself is also a value, so there are two nested
        // `case when` wrappers: the inner one turns `exists` into 1/0, the outer one turns
        // the resulting comparison into 1/0.
        [TestMethod]
        public void Sub_query_Any_compared_with_bool_variable_in_projection()
        {
            SqlAssert.Query(db =>
            {
                var flag = true;
                var students = db.CreateQuery<Student>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = students.Select(x => new
                {
                x.StudentId,
                HasGrades = studentGrades.Any(y => y.StudentId == x.StudentId) == flag
                });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, CASE WHEN (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN 1 ELSE 0 END = @p1) THEN 1 ELSE 0 END AS HasGrades
FROM Student AS t1",
                sqlServer: @"
SELECT t1.StudentId AS StudentId, CASE WHEN (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) THEN cast(1 as bit) ELSE cast(0 as bit) END = @p1) THEN cast(1 as bit) ELSE cast(0 as bit) END AS HasGrades
FROM Student AS t1");
        }

        [TestMethod]
        public void ConditionalExpression_test_is_rewritten()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions.Select(x => new { x.StudentId, x.Name, IsDeleted = x.IsDeleted ? "Valid" : "Invalid" });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, CASE WHEN (t1.IsDeleted = 1) THEN @p0 ELSE @p1 END AS IsDeleted
FROM StudentExtension AS t1");
        }
    }
}
