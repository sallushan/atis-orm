using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    [TestClass]
    public class JoinExtensionMethodTests : TestBase
    {

        [TestMethod]
        public void Join_added_later_in_query_with_new_anonymous_type_created()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .LeftJoin(db.CreateQuery<StudentGrade>(), (s, sg) => new { s, sg }, j => j.s.StudentId == j.sg.StudentId)
            .LeftJoin(db.CreateQuery<StudentGradeDetail>(), (ps, gd) => new { s1 = ps.s, sg1 = ps.sg, gd }, j2 => j2.sg1.RowId == j2.gd.StudentGradeRowId),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.RowId AS RowId, t2.StudentId AS StudentId_1, t2.Grade AS Grade, t3.RowId AS RowId_1, t3.StudentGradeRowId AS StudentGradeRowId, t3.SubjectId AS SubjectId, t3.MarksGained AS MarksGained, t3.TotalMarks AS TotalMarks
FROM Student AS t1
LEFT JOIN StudentGrade AS t2 ON (t1.StudentId = t2.StudentId)
LEFT JOIN StudentGradeDetail AS t3 ON (t2.RowId = t3.StudentGradeRowId)");
        }

        [TestMethod]
        public void Join_added_later_in_query_with_anonymous_type_created_using_LambdaParameter()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .LeftJoin(db.CreateQuery<StudentGrade>(), (s, sg) => new { s, sg }, j => j.s.StudentId == j.sg.StudentId)
            .LeftJoin(db.CreateQuery<StudentGradeDetail>(), (ps, gd) => new { ps, gd }, j2 => j2.ps.sg.RowId == j2.gd.StudentGradeRowId),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.RowId AS RowId, t2.StudentId AS StudentId_1, t2.Grade AS Grade, t3.RowId AS RowId_1, t3.StudentGradeRowId AS StudentGradeRowId, t3.SubjectId AS SubjectId, t3.MarksGained AS MarksGained, t3.TotalMarks AS TotalMarks
FROM Student AS t1
LEFT JOIN StudentGrade AS t2 ON (t1.StudentId = t2.StudentId)
LEFT JOIN StudentGradeDetail AS t3 ON (t2.RowId = t3.StudentGradeRowId)");
        }

        [TestMethod]
        public void Join_added_in_query_later_with_sub_query_as_joined_source()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .LeftJoin(db.CreateQuery<StudentGrade>(), (s, sg) => new { s, sg }, j => j.s.StudentId == j.sg.StudentId)
            .LeftJoin(db.CreateQuery<StudentGradeDetail>().Where(x => x.TotalMarks > 50).Select(x => new { SGRID = x.StudentGradeRowId, TM = x.TotalMarks }), (ps, gd) => new { ps, gd }, j2 => j2.ps.sg.RowId == j2.gd.SGRID),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.RowId AS RowId, t2.StudentId AS StudentId_1, t2.Grade AS Grade, t3.SGRID AS SGRID, t3.TM AS TM
FROM Student AS t1
LEFT JOIN StudentGrade AS t2 ON (t1.StudentId = t2.StudentId)
LEFT JOIN (
SELECT t4.StudentGradeRowId AS SGRID, t4.TotalMarks AS TM
FROM StudentGradeDetail AS t4
WHERE (t4.TotalMarks > @p0)
) AS t3 ON (t2.RowId = t3.SGRID)");
        }

        [TestMethod]
        public void Join_after_select_should_wrap_the_query_before_joining()
        {
            SqlAssert.Call(db => db.CreateQuery<Student>()
            .LeftJoin(db.CreateQuery<StudentGrade>(), (s, sg) => new { s, sg }, j => j.s.StudentId == j.sg.StudentId)
            .Select(x => new { x.s.StudentId, x.s.Name, StudentGradeRowId = x.sg.RowId, x.sg.Grade })
            .LeftJoin(db.CreateQuery<StudentGradeDetail>().Where(x => x.TotalMarks > 50).Select(x => new { SGRID = x.StudentGradeRowId, TM = x.TotalMarks }), (ps, gd) => new { ps, gd }, j2 => j2.ps.StudentGradeRowId == j2.gd.SGRID),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.StudentGradeRowId AS StudentGradeRowId, t1.Grade AS Grade, t2.SGRID AS SGRID, t2.TM AS TM
FROM (
SELECT t3.StudentId AS StudentId, t3.Name AS Name, t4.RowId AS StudentGradeRowId, t4.Grade AS Grade
FROM Student AS t3
LEFT JOIN StudentGrade AS t4 ON (t3.StudentId = t4.StudentId)
) AS t1
LEFT JOIN (
SELECT t5.StudentGradeRowId AS SGRID, t5.TotalMarks AS TM
FROM StudentGradeDetail AS t5
WHERE (t5.TotalMarks > @p0)
) AS t2 ON (t1.StudentGradeRowId = t2.SGRID)");
        }

        [TestMethod]
        public void Join_multiple_data_sources_added_through_From_query_method()
        {
            SqlAssert.Query(db => db.Source().From(() => new
            {
                s = QueryExtensions.Table<Student>(),
                sg = QueryExtensions.Table<StudentGrade>(),
            })
            .LeftJoin(x => x.sg, j => j.s.StudentId == j.sg.StudentId)
            .LeftJoin(db.CreateQuery<StudentGradeDetail>(), (os, gd) => new { os, gd }, j2 => j2.os.sg.RowId == j2.gd.StudentGradeRowId),
                @"
SELECT t1.StudentId AS StudentId, t1.Name AS Name, t1.Address AS Address, t1.Age AS Age, t1.AdmissionDate AS AdmissionDate, t1.RecordCreateDate AS RecordCreateDate, t1.RecordUpdateDate AS RecordUpdateDate, t1.StudentType AS StudentType, t1.CountryID AS CountryID, t1.HasScholarship AS HasScholarship, t2.RowId AS RowId, t2.StudentId AS StudentId_1, t2.Grade AS Grade, t3.RowId AS RowId_1, t3.StudentGradeRowId AS StudentGradeRowId, t3.SubjectId AS SubjectId, t3.MarksGained AS MarksGained, t3.TotalMarks AS TotalMarks
FROM Student AS t1
LEFT JOIN StudentGrade AS t2 ON (t1.StudentId = t2.StudentId)
LEFT JOIN StudentGradeDetail AS t3 ON (t2.RowId = t3.StudentGradeRowId)");
        }


        [TestMethod]
        public void CrossApply_query_extension_method_test()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
            .CrossApply(x1 => db.CreateQuery<ItemBase>().Where(y => y.ItemId == x1.ItemId).Take(1), (e, i) => new { e, i })
            .Select(x2 => new { x2.e.EquipId, x2.i.ItemDescription }),
                @"
SELECT t1.EquipId AS EquipId, t2.ItemDescription AS ItemDescription
FROM Equipment AS t1
CROSS APPLY (
SELECT TOP (1) t3.ItemId AS ItemId, t3.ItemDescription AS ItemDescription
FROM ItemBase AS t3
WHERE (t3.ItemId = t1.ItemId)
) AS t2");
        }

        [TestMethod]
        public void OuterApply_query_extension_method_test()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
            .OuterApply(x => db.CreateQuery<ItemBase>().Where(y => y.ItemId == x.ItemId).Take(1), (e, i) => new { e, i })
            .Select(x => new { x.e.EquipId, x.i.ItemDescription }),
                @"
SELECT t1.EquipId AS EquipId, t2.ItemDescription AS ItemDescription
FROM Equipment AS t1
OUTER APPLY (
SELECT TOP (1) t3.ItemId AS ItemId, t3.ItemDescription AS ItemDescription
FROM ItemBase AS t3
WHERE (t3.ItemId = t1.ItemId)
) AS t2");
        }


        [TestMethod]
        public void FullOuterJoin_query_extension_method_test()
        {
            SqlAssert.Query(db =>
            {
                var students = db.CreateQuery<Student>();
                var studentGrades = db.CreateQuery<StudentGrade>();
                var q = students.FullOuterJoin(studentGrades, (x, y) => new { x, y }, (r) => r.x.StudentId == r.y.StudentId)
                .Select(f => new { StudentTableStudentId = f.x.StudentId, StudentGradeTableStudentId = f.y.StudentId });
                return q;
            },
                @"
SELECT t1.StudentId AS StudentTableStudentId, t2.StudentId AS StudentGradeTableStudentId
FROM Student AS t1
FULL OUTER JOIN StudentGrade AS t2 ON (t1.StudentId = t2.StudentId)");
        }

    }
}
