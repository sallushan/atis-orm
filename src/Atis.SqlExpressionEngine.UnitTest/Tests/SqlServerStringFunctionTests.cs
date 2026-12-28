using System.Linq;
using System.Linq.Expressions;

using Atis.Orm.SqlServer;
using Atis.Orm.Translation;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class SqlServerStringFunctionTests : TestBase
    {
        private string TranslateForSqlServer(Expression expression)
        {
            var sqlExpression = ConvertExpressionToSqlExpression(expression, out _);
            Assert.IsNotNull(sqlExpression, "Expected a non-null SqlExpression.");
            var translation = new SqlServerSqlExpressionTranslator().Translate(sqlExpression);
            var nameGenerator = new SqlDbParameterNameGenerator();
            var renderer = new CommandRenderer(new SqlDbParameterFactory(nameGenerator));
            var sql = renderer.Render(translation.Fragments, p => p.InitialValue).Sql;
            System.Console.WriteLine(sql);
            return sql;
        }

        [TestMethod]
        public void Scalar_string_Join_translates_to_CONCAT_WS()
        {
            var q = queryProvider.Select(() => new { C1 = string.Join(", ", new object[] { "1", 2, "3" }) });
            var sql = TranslateForSqlServer(q.Expression);
            StringAssert.Contains(sql, "CONCAT_WS(");
        }

        [TestMethod]
        public void Scalar_string_Concat_translates_to_CONCAT()
        {
            var q = queryProvider.Select(() => new { C1 = string.Concat("abc", "def") });
            var sql = TranslateForSqlServer(q.Expression);
            StringAssert.Contains(sql, "CONCAT(");
        }

        [TestMethod]
        public void Aggregate_string_Join_translates_to_STRING_AGG()
        {
            var employees = new Queryable<Employee>(queryProvider);
            var employeeDegrees = new Queryable<EmployeeDegree>(queryProvider);
            var q = from e in employees
                    join ed in employeeDegrees
                                    .GroupBy(x => x.EmployeeId)
                                    .Select(x => new { EmployeeId = x.Key, Degrees = string.Join(", ", x.Select(y => y.Degree)) })
                                    on e.EmployeeId equals ed.EmployeeId
                    select new { e.EmployeeId, e.Name, ed.Degrees };
            var sql = TranslateForSqlServer(q.Expression);
            StringAssert.Contains(sql, "STRING_AGG(");
        }

        [TestMethod]
        public void Ordered_aggregate_string_Join_translates_to_STRING_AGG_WITHIN_GROUP()
        {
            var employeeDegrees = new Queryable<EmployeeDegree>(queryProvider);
            var q = employeeDegrees
                        .GroupBy(x => x.EmployeeId)
                        .Select(g => new
                        {
                            EmployeeId = g.Key,
                            Degrees = string.Join(", ", g.OrderByDescending(y => y.Degree).ThenBy(y => y.EmployeeId).Select(y => y.Degree)),
                            Joined = string.Concat(g.OrderBy(y => y.Degree).Select(y => y.Degree)),
                            Plain = string.Join("/", g.Select(y => y.Degree)),
                        });
            var sql = TranslateForSqlServer(q.Expression);

            StringAssert.Contains(sql, ") WITHIN GROUP (ORDER BY ");
            StringAssert.Contains(sql, " DESC, ");
            StringAssert.Matches(sql, new System.Text.RegularExpressions.Regex(@"STRING_AGG\([^)]*, @p\d+\) WITHIN GROUP \(ORDER BY [^)]* DESC, [^)]* ASC\)"));
            StringAssert.Matches(sql, new System.Text.RegularExpressions.Regex(@"STRING_AGG\([^)]*, ''\) WITHIN GROUP \(ORDER BY [^)]* ASC\)"));
            StringAssert.Matches(sql, new System.Text.RegularExpressions.Regex(@"STRING_AGG\([^)]*, @p\d+\) AS \[Plain\]"));
            StringAssert.DoesNotMatch(sql, new System.Text.RegularExpressions.Regex(@"order by [^)]*\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
                "The ordering belongs to the aggregate; the GROUP BY query itself must not be ordered.");
        }

        [TestMethod]
        public void Scalar_string_functions_translate_to_tsql()
        {
            var students = new Queryable<Student>(queryProvider);
            var q = students.Select(x => new
            {
                C1 = x.Name.Trim(),
                C2 = x.Name.TrimStart(),
                C3 = x.Name.TrimEnd(),
                C4 = x.Name.ToUpper(),
                C5 = x.Name.ToLower(),
                C6 = x.Name.Replace("a", "b"),
                C7 = x.Name.Length,
                C8 = x.Name.Substring(4),
                C9 = x.Name.Substring(6, 3),
                C10 = x.Name.IndexOf("a"),
            });
            var sql = TranslateForSqlServer(q.Expression);

            StringAssert.Contains(sql, "TRIM(");
            StringAssert.Contains(sql, "LTRIM(");
            StringAssert.Contains(sql, "RTRIM(");
            StringAssert.Contains(sql, "UPPER(");
            StringAssert.Contains(sql, "LOWER(");
            StringAssert.Contains(sql, "REPLACE(");
            StringAssert.Contains(sql, "LEN(");
            StringAssert.Contains(sql, "SUBSTRING(");
            StringAssert.Contains(sql, ") + 1,");     // 0-based -> 1-based start adjustment
            StringAssert.Contains(sql, "CHARINDEX(");
            StringAssert.Contains(sql, ") - 1");       // 1-based CHARINDEX -> 0-based IndexOf adjustment
        }

        [TestMethod]
        public void String_plus_chain_translates_to_one_CONCAT()
        {
            // a + " " + b is Add(Add(a, " "), b) in C#; it must be one CONCAT with every operand in order,
            // not the arithmetic '+' (MySQL and SQLite read 'a' + 'b' as numbers).
            var students = new Queryable<Student>(queryProvider);
            var q = students.Select(x => new { Label = x.Name + " " + x.Address });
            var sql = TranslateForSqlServer(q.Expression);

            StringAssert.Contains(sql, "CONCAT(t1.[Name], @p0, t1.[Address]) AS [Label]");
            StringAssert.DoesNotMatch(sql, new System.Text.RegularExpressions.Regex(@"\] \+ "));
        }

        [TestMethod]
        public void String_plus_a_number_keeps_the_cast_inside_CONCAT()
        {
            var students = new Queryable<Student>(queryProvider);
            var q = students.Select(x => new { Label = x.Name + x.Age });
            var sql = TranslateForSqlServer(q.Expression);

            StringAssert.Contains(sql, "CONCAT(t1.[Name], CAST(t1.[Age] AS varchar(MAX))) AS [Label]");
        }

        [TestMethod]
        public void Number_plus_number_is_still_arithmetic()
        {
            var students = new Queryable<Student>(queryProvider);
            var q = students.Select(x => new { Next = x.Age + 1 });
            var sql = TranslateForSqlServer(q.Expression);

            StringAssert.Contains(sql, "(t1.[Age] + @p0) AS [Next]");
            StringAssert.DoesNotMatch(sql, new System.Text.RegularExpressions.Regex("CONCAT"));
        }

        [TestMethod]
        public void String_plus_onto_string_Concat_call_joins_into_the_same_CONCAT()
        {
            // string.Concat(a, b) and a + b are the same node, so adding onto either gives one flat CONCAT
            var students = new Queryable<Student>(queryProvider);
            var q = students.Select(x => new { Label = string.Concat(x.Name, "/") + x.Address });
            var sql = TranslateForSqlServer(q.Expression);

            StringAssert.Contains(sql, "CONCAT(t1.[Name], @p0, t1.[Address]) AS [Label]");
        }
    }
}
