// Bismilla-hir-Rahman-nir-Rahim
// In the name of Allah the most beneficial and merciful.
/*
 * Rules:
 *  1) We don't allow the translation system to perform nested translation within the converter. For example,
 *  ﻿   in Binary Expression converter plugin we will receive left and right node already converted, Binary Expression
 *  ﻿   will NOT be accessing main converter system to do any further conversion.
 *  ﻿   Another scenario is that, let say we have a variable in the expression of type of IQueryable<T>, like
 *  ﻿       var q1 = QueryExtensions.DataSet<Student>().Where(x => x.IsDisabled == false);
 *  ﻿       var q2 = QueryExtensions.DataSet<StudentGrade>().Where(x => q1.Any(y => y.StudentId == x.StudentId));
 *  ﻿   'q1' is going to be received by ConstantExpressionConverter, and constant expression converter
 *  ﻿   simply creates a parameter expression. But in this case, we might think that why not create a separate converter
 *     which will go in Expression property of q1 and can perform further conversion. But as this rule states
 *  ﻿   that this should NOT be done, because converter plugin has no access to translation system.
 *  ﻿   
 */

using System.Linq.Expressions;
using Atis.SqlExpressionEngine.UnitTest.Metadata;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class GeneralTranslationTests : TestBase
    {

        [TestMethod]
        public void GeneralTest()
        {
            //var hashGenerator = new ExpressionHashGenerator(new QueryComponentIdentifier(), new ReflectionService());

            //IQueryable<StudentGrade> q1 = new Queryable<StudentGrade>(new QueryProvider());

            //IQueryable<Student> sq1 = new Queryable<Student>(new QueryProvider())
            //            .Where(x => q1.Any(y => y.StudentId == x.StudentId));
            //var h1 = hashGenerator.GenerateHash(sq1.Expression);

            //var grade = "A";
            //q1 = q1.Where(x => x.Grade == grade);

            //IQueryable<Student> sq2 = new Queryable<Student>(new QueryProvider())
            //            .Where(x => q1.Any(y => y.StudentId == x.StudentId));
            //var h2 = hashGenerator.GenerateHash(sq2.Expression);

            //grade = null;
            //IQueryable<Student> sq3 = new Queryable<Student>(new QueryProvider())
            //            .Where(x => q1.Any(y => y.StudentId == x.StudentId));
            //var h3 = hashGenerator.GenerateHash(sq2.Expression);

            //Console.WriteLine(h1);
            //Console.WriteLine(h2);
            //Console.WriteLine(h3);

            //var employees = new Queryable<Employee>(this.dbc);
            //var employeeDegrees = new Queryable<EmployeeDegree>(this.dbc);

            //var q2 = employees.SelectMany(e => QueryExtensions.ChildJoin(e, employeeDegrees.Where(x => x.Degree == "123"), x => x.EmployeeId == e.EmployeeId && x.RowId == e.RowId, NavigationType.ToChildren, "EmployeeDegrees"));

            //var q = employees.SelectMany(e => employeeDegrees.Where(x => x.EmployeeId == e.EmployeeId).Where(x => (x.Degree == "123" || x.Degree == "665") && x.RowId == e.RowId));
            //var preprocessedExpression = PreprocessExpression(q.Expression);
            //Console.WriteLine(preprocessedExpression);
            //var selectManyJoinConverter = new ChildJoinReplacementVisitor();
            //var updatedExpression = selectManyJoinConverter.Visit(preprocessedExpression);
            //Console.WriteLine(updatedExpression);

            //var employees = new Queryable<Employee>(this.dbc);
            //var employeeDegrees = new Queryable<EmployeeDegree>(this.dbc);
            //var q = from e in employees
            //        from ed in employeeDegrees.Where(x => x.EmployeeId == e.EmployeeId)
            //        from m in employees.Where(x => x.EmployeeId == e.ManagerId)
            //        select new { e.Name, ed.Degree, ManagerName = m.Name };

            //var testVisitor = new TestVisitor();
            //testVisitor.Visit(q.Expression);

            //var query = new Queryable<Asset>(new QueryProvider());
            //if (query is IQueryable<IModelWithItem> queryWithItem)
            //{
            //    var q = queryWithItem.Where(x => x.NavItem().ItemDescription.Contains("abc")).Select(x => x).Where(x => x.NavItem().ItemId == "123");
            //    var preprocessedExpression = PreprocessExpression(q.Expression);
            //    Console.WriteLine(q.Expression);
            //    Console.WriteLine(preprocessedExpression);
            //}
        }

        [TestMethod]
        public void DataContext_basic_test()
        {
            SqlAssert.Query(db => db.CreateQuery<Invoice>().Select(x => new { x.InvoiceId, x.InvoiceDate }),
                @"
SELECT t1.InvoiceId AS InvoiceId, t1.InvoiceDate AS InvoiceDate
FROM Invoice AS t1");
        }

        [TestMethod]
        public void Single_table_without_any_method()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>(),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1");
        }

        [TestMethod]
        public void Where_method_call()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>().Where(x => x.StudentId == "123"),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void Select_method_call()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>().Select(x => new { x.StudentId, x.Name }),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name
FROM Student AS t1");
        }

        [TestMethod]
        public void Where_Select_OrderBy_Take_method_calls()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>()
                .Where(x => x.StudentId == "55")
                .Where(x => x.Name.Contains("Jhon"))
                .Select(x => new
                {
                    Id = x.StudentId,
                    x.Address,
                    AddressLength = x.Address.Length,
                    Age = x.Age.Value
                })
                .OrderBy(x => x.Id)
                .Take(5),
                @"
SELECT TOP (5) t1.StudentId AS Id, t1.Address AS Address, CharLength(t1.Address) AS AddressLength, t1.Age AS Age
FROM Student AS t1
WHERE (t1.StudentId = @p0) AND (t1.Name LIKE '%' + @p1 + '%')
ORDER BY Id ASC",
                sqlServer: @"
SELECT TOP (5) t1.StudentId AS Id, t1.Address AS Address, LEN(t1.Address) AS AddressLength, t1.Age AS Age
FROM Student AS t1
WHERE (t1.StudentId = @p0) AND (t1.Name LIKE '%' + @p1 + '%')
ORDER BY Id ASC");
        }

        [TestMethod]
        public void Where_after_Select_should_wrap_in_sub_query()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>()
                .Select(x => new { Id = x.StudentId })
                .Where(x => x.Id == "123"),
                @"
SELECT t1.Id AS Id
FROM (
SELECT t2.StudentId AS Id
FROM Student AS t2
) AS t1
WHERE (t1.Id = @p0)");
        }

        [TestMethod]
        public void Take_after_Where_then_Where_and_Take_should_wrap_in_sub_query()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>()
                .Where(x => x.StudentId == "2")
                .Take(5)
                .Where(x => x.Address.ToLower().Contains("US"))
                .Take(2),
                @"
SELECT TOP (2) t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM (
SELECT TOP (5) t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship
FROM Student AS t2
WHERE (t2.StudentId = @p0)
) AS t1
WHERE (ToLower(t1.Address) LIKE '%' + @p1 + '%')",
                sqlServer: @"
SELECT TOP (2) t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM (
SELECT TOP (5) t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship
FROM Student AS t2
WHERE (t2.StudentId = @p0)
) AS t1
WHERE (LOWER(t1.Address) LIKE '%' + @p1 + '%')");
        }

        [TestMethod]
        public void Sub_query_in_Select_and_in_Where()
        {
            SqlAssert.Query(db => db.CreateQuery<Student>()
                .Select(x => new
                {
                    Id = x.StudentId,
                    Grd = db.CreateQuery<StudentGrade>().Where(y => y.StudentId == x.StudentId).Select(y => y.Grade).FirstOrDefault()
                })
                .Where(x => db.CreateQuery<StudentGrade>().Where(y => y.StudentId == x.Id).Any()),
                @"
SELECT t1.Id AS Id, t1.Grd AS Grd
FROM (
SELECT t2.StudentId AS Id, (
SELECT TOP (1) t3.Grade AS Col1
FROM StudentGrade AS t3
WHERE (t3.StudentId = t2.StudentId)
) AS Grd
FROM Student AS t2
) AS t1
WHERE EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t4
WHERE (t4.StudentId = t1.Id)
)");
        }

        [TestMethod]
        public void FirstOrDefault_with_predicate_having_a_sub_query_with_Select_and_then_again_FirstOrDefault_on_sub_query_with_predicate()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
                .Select(x => new { Id = x.StudentId })
                .FirstOrDefault(
                        x => x.Id == "123" &&
                        db.CreateQuery<StudentGrade>()
                        .Select(y => y.Grade)
                        .FirstOrDefault(y2 => y2 == "A") == "20"
                ),
                @"
SELECT TOP (1) t1.Id AS Id
FROM (
SELECT t2.StudentId AS Id
FROM Student AS t2
) AS t1
WHERE ((t1.Id = @p0) AND ((
SELECT TOP (1) t3.Col1 AS Col1
FROM (
SELECT t4.Grade AS Col1
FROM StudentGrade AS t4
) AS t3
WHERE (t3.Col1 = @p1)
) = @p2))");
        }

        private class StudentQueryResult
        {
            public string StudentId { get; set; }
            public string StudentName { get; set; }
            public string Grade { get; set; }
        }

        [TestMethod]
        public void MemberInitExpression_in_Select()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .Select(x => new StudentQueryResult
            {
                StudentId = x.StudentId,
                StudentName = x.Name,
                Grade = db.CreateQuery<StudentGrade>().Where(y => y.StudentId == x.StudentId).Select(y => y.Grade).FirstOrDefault()
            }),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS StudentName, (
SELECT TOP (1) t2.Grade AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
) AS Grade
FROM Student AS t1");
        }

        [TestMethod]
        public void Query_variable_used_in_another_query()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Student> queryStudent = db.CreateQuery<Student>();
                IQueryable<StudentGrade> queryGrade = db.CreateQuery<StudentGrade>().Where(x => x.Grade == "5");
                queryStudent = queryStudent.Where(x => x.Name.Contains("Abc"));
                queryStudent = queryStudent.Where(x => queryGrade.Any(y => y.StudentId == x.StudentId));
                return queryStudent;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.Name LIKE '%' + @p0 + '%') AND EXISTS(
SELECT @p1 AS Col1
FROM StudentGrade AS t2
WHERE (t2.Grade = @p2) AND (t2.StudentId = t1.StudentId)
)");
        }

        
        [TestMethod]
        public void Having_query_extension_method_without_GroupBy()
        {
            SqlAssert.Query(db =>
            {
                var s = db.CreateQuery<Student>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = s.Where(x => studentGrades.Where(y => y.StudentId == x.StudentId).Having(y => y.Count() > 1).Any());
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE EXISTS(
SELECT @p0 AS Col1
FROM StudentGrade AS t2
WHERE (t2.StudentId = t1.StudentId)
HAVING (Count(1) > @p1)
)");
        }

        [TestMethod]
        public void UnionAll_query_extension_method_call()
        {
            SqlAssert.Query(db =>
            {
                IQueryable<Student> s = db.CreateQuery<Student>();
                var q = s.Where(x => x.Address.Contains("City"))
                .Select(x => new { x.Name, Id = x.StudentId })
                .UnionAll(s.Where(x => x.Address.Contains("Town")).Select(x => new { x.Name, Id = x.StudentId }))
                ;
                return q;
            },
                @"
SELECT t1.Name AS Name, t1.StudentId AS Id
FROM Student AS t1
WHERE (t1.Address LIKE '%' + @p0 + '%')
UNION ALL
SELECT t2.Name AS Name, t2.StudentId AS Id
FROM Student AS t2
WHERE (t2.Address LIKE '%' + @p1 + '%')");
        }

        [TestMethod]
        public void Union_method_call()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Where(x => x.Address.Contains("City"))
                .Select(x => new { x.Name, Id = x.StudentId })
                .Union(students.Where(x => x.Address.Contains("Town")).Select(x => new { x.Name, Id = x.StudentId }))
                ;
                return q;
            },
                @"
SELECT t1.Name AS Name, t1.StudentId AS Id
FROM Student AS t1
WHERE (t1.Address LIKE '%' + @p0 + '%')
UNION
SELECT t2.Name AS Name, t2.StudentId AS Id
FROM Student AS t2
WHERE (t2.Address LIKE '%' + @p1 + '%')");
        }


        [TestMethod]
        public void Coalesce_test()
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
        public void WhereOr_query_extension_method_call()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students.Where(x => x.Name.StartsWith("555"));
                q = q.Where(x => 1 == 2);
                q = q.WhereOr(x => x.CountryID == "1");
                q = q.WhereOr(x => x.CountryID == "2");
                q = q.Where(x => x.HasScholarship == true);
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.Name LIKE @p0 + '%') AND ((@p1 = 1) OR (t1.CountryID = @p2) OR (t1.CountryID = @p3)) AND (t1.HasScholarship = @p4)");
        }


        [TestMethod]
        public void Polymorphism_test()
        {
            // The same query written against an entity, through an interface the entity implements.
            SqlAssert.Query(db => CastInsideQuery(db.CreateQuery<Asset>()),
                @"
SELECT t1.RowId AS RowId, t1.Description AS Description, t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber
FROM Asset AS t1
INNER JOIN ItemBase AS NavItem2 ON (NavItem2.ItemId = t1.ItemId)
WHERE (NavItem2.ItemDescription LIKE '%' + @p0 + '%')");

            SqlAssert.Query(db => CastInsideSubQuery(db.CreateQuery<Equipment>(), db.CreateQuery<Asset>()),
                @"
SELECT t1.EquipId AS EquipId, t1.Model AS Model, t1.ItemId AS ItemId
FROM Equipment AS t1
WHERE EXISTS( SELECT @p0 AS Col1
FROM Asset AS t2
INNER JOIN ItemBase AS NavItem3 ON (NavItem3.ItemId = t2.ItemId)
WHERE (t1.ItemId = NavItem3.ItemId) AND (NavItem3.ItemDescription LIKE '%' + @p1 + '%') )");

            SqlAssert.Query(db => InterfaceConstrainedQuery(db.CreateQuery<Asset>()),
                @"
SELECT t1.RowId AS RowId, t1.Description AS Description, t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber
FROM Asset AS t1
INNER JOIN ItemBase AS NavItem2 ON (NavItem2.ItemId = t1.ItemId)
WHERE (NavItem2.ItemDescription LIKE '%' + @p0 + '%')");

            SqlAssert.Query(db => CastQuerySelectedFromTwice(db.CreateQuery<Asset>()),
                @"
SELECT t1.ItemId AS ItemId, t1.ItemDescription AS ItemDescription
FROM ( SELECT t2.RowId AS RowId, t2.Description AS Description, t2.ItemId AS ItemId, t2.SerialNumber AS SerialNumber
FROM Asset AS t2
INNER JOIN ItemBase AS NavItem3 ON (NavItem3.ItemId = t2.ItemId)
WHERE (NavItem3.ItemId = @p0) ) AS t4
INNER JOIN ItemBase AS t1 ON (t1.ItemId = t4.ItemId)");

            static IQueryable CastInsideQuery<T>(IQueryable<T> query) where T : class
            {
                if (query is not IQueryable<IModelWithItem>)
                    throw new InvalidOperationException("The query is not an IQueryable<IModelWithItem>.");
                return query.Where(x => ((IModelWithItem)x).NavItem().ItemDescription.Contains("Abc"));
            }

            static IQueryable CastInsideSubQuery<T>(IQueryable<Equipment> equipment, IQueryable<T> query) where T : class
            {
                if (query is not IQueryable<IModelWithItem> queryWithItem)
                    throw new InvalidOperationException("The query is not an IQueryable<IModelWithItem>.");
                return equipment.Where(e => queryWithItem.Where(x => e.ItemId == x.NavItem().ItemId).Where(x => x.NavItem().ItemDescription.Contains("Abc")).Any());
            }

            static IQueryable InterfaceConstrainedQuery<T>(IQueryable<T> query) where T : IModelWithItem
            {
                return query.Where(x => x.NavItem().ItemDescription.Contains("Abc"));
            }

            static IQueryable CastQuerySelectedFromTwice<T>(IQueryable<T> query) where T : class
            {
                if (query is not IQueryable<IModelWithItem> queryWithItem)
                    throw new InvalidOperationException("The query is not an IQueryable<IModelWithItem>.");
                return queryWithItem.Where(x => x.NavItem().ItemId == "333").Select(x => x).Select(x => new { x.NavItem().ItemId, x.NavItem().ItemDescription });
            }
        }

        [TestMethod]
        public void Join_extension_method_after_Where_should_do_the_join_on_sub_query()
        {
            SqlAssert.Query(db =>
            {
                var assets = db.CreateQuery<Asset>();
                var items = db.CreateQuery<ItemBase>();
                var q = assets.Where(x => x.ItemId == "123")
                .LeftJoin(items, (a, i) => new { a, i }, (j) => j.a.ItemId == j.i.ItemId)
                .Select(x=> new { x.a.ItemId, x.a.SerialNumber, x.i.ItemDescription, i2 = x.i.ItemId });
                ;
                return q;
            },
                @"
SELECT t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber, t2.ItemDescription AS ItemDescription, t2.ItemId AS i2
FROM (
SELECT t3.RowId AS RowId, t3.Description AS Description, t3.ItemId AS ItemId, t3.SerialNumber AS SerialNumber
FROM Asset AS t3
WHERE (t3.ItemId = @p0)
) AS t1
LEFT JOIN ItemBase AS t2 ON (t1.ItemId = t2.ItemId)");
        }

        [TestMethod]
        public void Standard_join_after_where_should_do_the_join_on_sub_query()
        {
            SqlAssert.Query(db =>
            {
                var assets = db.CreateQuery<Asset>();
                var items = db.CreateQuery<ItemBase>();
                var q = from asset in assets
                where asset.ItemId == "123"
                join item in items on asset.ItemId equals item.ItemId into itemGroup
                from item in itemGroup.DefaultIfEmpty()
                select new { asset.ItemId, asset.SerialNumber, item.ItemDescription, i2 = item.ItemId };
                ;
                return q;
            },
                @"
SELECT t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber, t2.ItemDescription AS ItemDescription, t2.ItemId AS i2
FROM (
SELECT t3.RowId AS RowId, t3.Description AS Description, t3.ItemId AS ItemId, t3.SerialNumber AS SerialNumber
FROM Asset AS t3
WHERE (t3.ItemId = @p0)
) AS t1
LEFT JOIN ItemBase AS t2 ON (t1.ItemId = t2.ItemId)");
        }

        [TestMethod]
        public void Distinct_method_call()
        {
            SqlAssert.Query(db =>
            {
                var assets = db.CreateQuery<Asset>();
                var q = assets.Select(x => new { x.ItemId, x.SerialNumber }).Distinct();
                return q;
            },
                @"
SELECT DISTINCT t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber
FROM Asset AS t1");
        }


        [TestMethod]
        public void Variable_nested_in_properties_should_translate_to_SqlParameterExpression()
        {
            SqlAssert.Query(db =>
            {
                var p = new { p1 = new { p2 = new { v = "555" } } };
                var assets = db.CreateQuery<Asset>();
                var q = assets.Where(x => x.ItemId == p.p1.p2.v);
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.Description AS Description, t1.ItemId AS ItemId, t1.SerialNumber AS SerialNumber
FROM Asset AS t1
WHERE (t1.ItemId = @p0)");
        }

        [TestMethod]
        public void Where_Select_Then_Where_Test()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var q = students
                .Where(p => p.Age > 18)
                .Select(p => p.Name)
                .Where(name => name.StartsWith("A"));
                return q;
            },
                @"
SELECT t1.Col1 AS Col1
FROM (
SELECT t2.Name AS Col1
FROM Student AS t2
WHERE (t2.Age > @p0)
) AS t1
WHERE (t1.Col1 LIKE @p1 + '%')");
        }

        [TestMethod]
        public void All_method_call()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => x.NavDegrees.All(y => y.University == "MIT"));
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE NOT EXISTS(
SELECT @p0 AS Col1
FROM EmployeeDegree AS t2
WHERE (t1.EmployeeId = t2.EmployeeId) AND NOT (t2.University = @p1)
)");
        }

        

        [TestMethod]
        public void Explicit_outer_apply_test()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var employeeDegrees = db.CreateQuery<EmployeeDegree>();
                var q = employees
                .OuterApply(e => employeeDegrees.Where(d => d.EmployeeId == e.EmployeeId).Take(1), (e, ed) => new { e, ed })
                .Select(x => new { x.e.EmployeeId, x.e.Name, x.ed.Degree });
                return q;
            },
                @"
SELECT t1.EmployeeId AS EmployeeId, t1.Name AS Name, t2.Degree AS Degree
FROM Employee AS t1
OUTER APPLY (
SELECT TOP (1) t3.RowId AS RowId, t3.EmployeeId AS EmployeeId, t3.Degree AS Degree, t3.University AS University
FROM EmployeeDegree AS t3
WHERE (t3.EmployeeId = t1.EmployeeId)
) AS t2");
        }

        [TestMethod]
        public void Custom_business_method_in_query_test()
        {
            SqlAssert.Query(db =>
            {
                var pidMaster = db.CreateQuery<MSTR_PID>();
                var q = pidMaster.Where(x => x.PID == "123")
                .Select(x => new { x.PID, FullName = FullName(x.FNAME, x.LNAME) });
                return q;
            },
                @"
SELECT t1.PID AS PID, ((t1.FNAME + @p0) + t1.LNAME) AS FullName
FROM MSTR_PID AS t1
WHERE (t1.PID = @p1)");
        }

        // SQL query compatible concatenation
        public static readonly Expression<Func<string, string, string>> FullNameExpression = (firstName, lastName) => firstName + " " + lastName;
        
        [Atis.Orm.Annotations.ExpressionMacro(nameof(FullNameExpression))]
        public static readonly Func<string, string, string> FullName = FullNameExpression.Compile();

        [TestMethod]
        public void Negation_test()
        {
            SqlAssert.Query(db =>
            {
                var invoiceDetails = db.CreateQuery<InvoiceDetail>();
                var q = invoiceDetails.Where(x => x.LineTotal > -1).Select(x => new { C1 = -x.LineTotal * -1 });
                return q;
            },
                @"
SELECT (-t1.LineTotal * @p0) AS C1
FROM InvoiceDetail AS t1
WHERE (t1.LineTotal > @p1)");
        }

        [Atis.Orm.Annotations.ExpressionMacro(nameof(IsValidDesignationForSoftwareEngineeringExpression))]
        public static bool IsValidDesignationForSoftwareEngineering(string designation)
        {
            return IsValidDesignationForSoftwareEngineeringDelegate(designation);
        }
        static string[] DesignationsForSoftwareEngineering
        {
            get
            {
                return new string[] { "Developer", "Architect", "Programmer" };
            }
        }

        public static readonly Expression<Func<string, bool>> IsValidDesignationForSoftwareEngineeringExpression = (designation) => DesignationsForSoftwareEngineering.Contains(designation);
        private static readonly Func<string, bool> IsValidDesignationForSoftwareEngineeringDelegate = IsValidDesignationForSoftwareEngineeringExpression.Compile();

        [TestMethod]
        public void Custom_business_method_with_not_in_test()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<EmployeeExtension>();
                var q = employees.Where(x => !IsValidDesignationForSoftwareEngineering(x.Designation) || x.ManagerId != null);
                return q;
            },
                @"
SELECT t1.Designation AS Designation, t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM EmployeeExtension AS t1
WHERE (NOT t1.Designation IN (@p0_1, @p0_2, @p0_3) OR (t1.ManagerId IS NOT NULL))");
        }

        [TestMethod]
        public void Exists_with_literal_boolean_flag_should_remove_boolean_literal()
        {
            SqlAssert.Query(db =>
            {
                // this test is specially designed to be used with Sql Server
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => x.NavDegrees.Any() == false);
                return q;
            },
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM EmployeeDegree AS t2
WHERE (t1.EmployeeId = t2.EmployeeId)
) THEN 1 ELSE 0 END = @p1)",
                sqlServer: @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId
FROM Employee AS t1
WHERE (CASE WHEN EXISTS(
SELECT @p0 AS Col1
FROM EmployeeDegree AS t2
WHERE (t1.EmployeeId = t2.EmployeeId)
) THEN cast(1 as bit) ELSE cast(0 as bit) END = @p1)");
        }

        [TestMethod()]
        public void Sub_query_join_with_Lambda_Parameter_as_scalar_result()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var studentAttendances = db.CreateQuery<StudentAttendance>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = students
                .Select(x => x.StudentId)
                .InnerJoin(studentAttendances.GroupBy(y => y.StudentId).Select(y => y.Key), (s, sa) => new { s, sa }, x => x.s == x.sa)
                .Select(x => new { Student_StudentID = x.s, StudentAttendance_StudentID = x.sa })
                .Select(x => x.Student_StudentID)
                .Select(x => x)
                .Where(x => studentGrades.Select(y => y.StudentId).Where(y => y == x).Any())
                ;
                return q;
            },
                @"
SELECT t1.Col1 AS Col1
FROM (
SELECT t2.Col1 AS Col1
FROM (
SELECT t3.Student_StudentID AS Col1
FROM (
SELECT t4.Col1 AS Student_StudentID, t5.Col1 AS StudentAttendance_StudentID
FROM (
SELECT t6.StudentId AS Col1
FROM Student AS t6
) AS t4
INNER JOIN (
SELECT t7.StudentId AS Col1
FROM StudentAttendance AS t7
GROUP BY t7.StudentId
) AS t5 ON (t4.Col1 = t5.Col1)
) AS t3
) AS t2
) AS t1
WHERE EXISTS(
SELECT @p0 AS Col1
FROM (
SELECT t8.StudentId AS Col1
FROM StudentGrade AS t8
) AS t9
WHERE (t9.Col1 = t1.Col1)
)");
        }

        [TestMethod]
        public void Queryable_selected_in_projection_then_query_wrapped_and_queryable_used_in_Where()
        {
            // The projection carries a child collection and the query has Top(50) with no OrderBy. The child
            // collection is loaded by a second statement that repeats the parent query, so the parent has to return
            // the same rows both times, and Top without an OrderBy cannot promise that.
            SqlAssert.Fails<NotSupportedException>(db => db.CreateQuery<Employee>()
                .Select(e => new
                {
                    e.Name,
                    EmployeeId = "abc"
                    ,
                    DegreeGroups = e.NavDegrees                                     // this sub-query will be translated to outer-apply
                        .GroupBy(d => d.University)
                        .Select(g => new { University = g.Key, TotalDegrees = g.Count() })

                })
                .Where(x => x.DegreeGroups.Any(y => y.TotalDegrees > 0))
                .Where(x => x.DegreeGroups.Any(y => y.University == "123"))
                .Top(50)
                .Where(x => x.DegreeGroups.Where(z => z.TotalDegrees == 10).Where(z => z.University == "123").Any())
                .Where(x => x.DegreeGroups.Where(z => z.University == "56").Any()),
                "Top / Skip without an OrderBy");
        }

        [TestMethod]
        public void Direct_scalar_property_selection_test()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().Select(x => x.StudentId).FirstOrDefault(),
                @"
SELECT TOP (1) t1.StudentId AS Col1
FROM Student AS t1");
        }

        [TestMethod]
        public void Direct_count_method_call_test()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().Where(x => x.StudentType == "123").Count(),
                @"
SELECT Count(1) AS Col1
FROM Student AS t1
WHERE (t1.StudentType = @p0)");
        }

        [TestMethod]
        public void Direct_max_method_call_test()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>().Max(x => x.StudentId),
                @"
SELECT Max(t1.StudentId) AS Col1
FROM Student AS t1");
        }
    }
}
