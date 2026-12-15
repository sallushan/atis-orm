using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class FullDataSourceSelectionTests : TestBase
    {

        [TestMethod]
        public void LambdaParameter_as_data_source_selected_in_projection_should_select_all_columns()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .Where(x => x.StudentId == "123")
            .Select(f => f),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void LambdaParameter_as_data_source_selected_as_an_object_in_anonymous_type_in_projection()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .Where(x => x.StudentId == "123")
            .Select(x => new { Std = x, STD_ID = x.StudentId }),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t1.StudentId AS STD_ID
FROM Student AS t1
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void Multiple_data_sources_added_using_From_query_method_then_one_data_source_selected_in_projection_within_anonymous_type()
        {
            SqlAssert.Query(db => db.Source().From(() => new
            {
                s = QueryExtensions.Table<Student>(),
                sg = QueryExtensions.Table<StudentGrade>()
            })
            .Where(x => x.s.StudentId == "123")
            .Select(x => new { x.s, x.sg.Grade }),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.Grade AS Grade
FROM Student AS t1
CROSS JOIN StudentGrade AS t2
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void Multiple_data_sources_added_using_From_query_method_then_one_data_source_selected_in_projection()
        {
            SqlAssert.Query(db => db.Source().From(() => new
            {
                s = QueryExtensions.Table<Student>(),
                sg = QueryExtensions.Table<StudentGrade>()
            })
            .Where(x => x.s.StudentId == "123")
            .Select(x => x.s),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM Student AS t1
CROSS JOIN StudentGrade AS t2
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void Multiple_data_sources_added_using_From_query_method_then_LambdaParameter_selected_in_projection()
        {
            SqlAssert.Query(db => db.Source().From(() => new
            {
                s = QueryExtensions.Table<Student>(),
                sg = QueryExtensions.Table<StudentGrade>()
            })
            .Where(x => x.s.StudentId == "123")
            .Select(f => f),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.RowId AS RowId, t2.StudentId AS StudentId_1, t2.Grade AS Grade
FROM Student AS t1
CROSS JOIN StudentGrade AS t2
WHERE (t1.StudentId = @p0)");
        }

        [TestMethod]
        public void Full_casting_of_parameter()
        {
            SqlAssert.Query(db =>
            {
                var studentExtensions = db.CreateQuery<StudentExtension>();
                var q = studentExtensions.Where(x => x.IsDeleted).Select(x => x as Student);
                return q;
            },
                @"
SELECT t1.IsDeleted AS IsDeleted, t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship
FROM StudentExtension AS t1
WHERE (t1.IsDeleted = 1)");
        }

        [TestMethod]
        public void Auto_joined_source_made_sub_query_then_column_selected_from_joined_source()
        {
            SqlAssert.Query(db =>
            {
                var employees = db.CreateQuery<Employee>();
                var q = employees.Where(x => x.NavManager().Name == "123")
                .Top(5)
                .Select(x => x.NavManager().EmployeeId)
                ;
                return q;
            },
                @"
SELECT t1.EmployeeId AS Col1
FROM (
SELECT TOP (5) t2.RowId AS RowId, t2.EmployeeId AS EmployeeId, t2.Name AS Name, t2.Department AS Department, t2.ManagerId AS ManagerId
FROM Employee AS t2
INNER JOIN Employee AS NavManager3 ON (NavManager3.EmployeeId = t2.ManagerId)
WHERE (NavManager3.Name = @p0)
) AS t4
INNER JOIN Employee AS t1 ON (t1.EmployeeId = t4.ManagerId)");
        }
    }
}
