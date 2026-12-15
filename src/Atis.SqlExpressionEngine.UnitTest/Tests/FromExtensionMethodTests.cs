namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class FromExtensionMethodTests : TestBase
    {

        [TestMethod]
        public void From_multiple_data_sources()
        {
            SqlAssert.Query(db => db.Source().From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() }),
                @"
SELECT t1.RowId AS RowId, t1.EmployeeId AS EmployeeId, t1.Name AS Name, t1.Department AS Department, t1.ManagerId AS ManagerId, t2.RowId AS RowId_1, t2.EmployeeId AS EmployeeId_1, t2.Degree AS Degree, t2.University AS University
FROM Employee AS t1
CROSS JOIN EmployeeDegree AS t2");
        }

        [TestMethod]
        public void From_multiple_sub_queries()
        {
            SqlAssert.Query(db => db.Source().From(() => new
            {
                s = db.CreateQuery<Student>().Where(x => x.Address.Contains("KHI")).Schema(),
                sg = db.CreateQuery<StudentGrade>().Where(x => x.Grade == "5").Schema(),
            }),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.RowId AS RowId, t2.StudentId AS StudentId_1, t2.Grade AS Grade
FROM (
SELECT t3.StudentId AS StudentId, t3.Name AS Name, t3.Address AS Address, t3.Age AS Age, t3.AdmissionDate AS AdmissionDate, t3.RecordCreateDate AS RecordCreateDate, t3.RecordUpdateDate AS RecordUpdateDate, t3.StudentType AS StudentType, t3.CountryID AS CountryID, t3.HasScholarship AS HasScholarship
FROM Student AS t3
WHERE (t3.Address LIKE '%' + @p0 + '%')
) AS t1
CROSS JOIN (
SELECT t4.RowId AS RowId, t4.StudentId AS StudentId, t4.Grade AS Grade
FROM StudentGrade AS t4
WHERE (t4.Grade = @p1)
) AS t2");
        }

        [TestMethod]
        public void From_mixed_data_sources_with_different_query_methods()
        {
            SqlAssert.Query(db =>
            {
                var q =
                db.Source().From(() => new
                {
                s = db.CreateQuery<Student>().Where(x => x.Address.Contains("KHI")).Schema(),
                sg = QueryExtensions.Table<StudentGrade>(),
                })
                .Where(p1 => p1.s.StudentId == p1.sg.StudentId)
                .Take(5)
                .OrderBy(x => x.s.StudentId)
                .Select(x => new { x.s.StudentId, x.sg.Grade, SgStudentId = x.sg.StudentId });
                ;
                return q;
            },
                @"
SELECT t1.StudentId AS StudentId, t1.Grade AS Grade, t1.StudentId_1 AS SgStudentId
FROM (
SELECT TOP (5) t2.StudentId AS StudentId, t2.Name AS Name, t2.Address AS Address, t2.Age AS Age, t2.AdmissionDate AS AdmissionDate, t2.RecordCreateDate AS RecordCreateDate, t2.RecordUpdateDate AS RecordUpdateDate, t2.StudentType AS StudentType, t2.CountryID AS CountryID, t2.HasScholarship AS HasScholarship, t3.RowId AS RowId, t3.StudentId AS StudentId_1, t3.Grade AS Grade
FROM (
SELECT t4.StudentId AS StudentId, t4.Name AS Name, t4.Address AS Address, t4.Age AS Age, t4.AdmissionDate AS AdmissionDate, t4.RecordCreateDate AS RecordCreateDate, t4.RecordUpdateDate AS RecordUpdateDate, t4.StudentType AS StudentType, t4.CountryID AS CountryID, t4.HasScholarship AS HasScholarship
FROM Student AS t4
WHERE (t4.Address LIKE '%' + @p0 + '%')
) AS t2
CROSS JOIN StudentGrade AS t3
WHERE (t2.StudentId = t3.StudentId)
) AS t1
ORDER BY t1.StudentId ASC");
        }

        [TestMethod]
        public void From_mixed_data_sources_then_new_data_source_added_using_dynamic_joining()
        {
            SqlAssert.Query(db => db.Source().From(() => new
                            {
                                q1 = db.Source().From(() => new { e = QueryExtensions.Table<Employee>(), ed = QueryExtensions.Table<EmployeeDegree>() })
                                                            .LeftJoin(f1 => f1.ed, fj1 => fj1.e.EmployeeId == fj1.ed.EmployeeId)
                                                            .Schema(),
                                m = QueryExtensions.Table<Employee>()
                            })
                            .LeftJoin(f2 => f2.m, fj2 => fj2.q1.e.ManagerId == fj2.m.EmployeeId)
                            .LeftJoin(db.CreateQuery<Employee>(), (o, j3) => new { o, m2 = j3 }, n => n.o.q1.e.ManagerId == n.m2.EmployeeId)
                            .Select(x => new { EmRowId = x.o.q1.e.RowId, EdRowId = x.o.q1.ed.RowId, M1RowId = x.o.m.RowId, M2RowId = x.m2.RowId }),
                @"
SELECT t1.RowId AS EmRowId, t1.RowId_1 AS EdRowId, t2.RowId AS M1RowId, t3.RowId AS M2RowId
FROM (
SELECT t4.RowId AS RowId, t4.EmployeeId AS EmployeeId, t4.Name AS Name, t4.Department AS Department, t4.ManagerId AS ManagerId, t5.RowId AS RowId_1, t5.EmployeeId AS EmployeeId_1, t5.Degree AS Degree, t5.University AS University
FROM Employee AS t4
LEFT JOIN EmployeeDegree AS t5 ON (t4.EmployeeId = t5.EmployeeId)
) AS t1
LEFT JOIN Employee AS t2 ON (t1.ManagerId = t2.EmployeeId)
LEFT JOIN Employee AS t3 ON (t1.ManagerId = t3.EmployeeId)");
        }
    }
}
