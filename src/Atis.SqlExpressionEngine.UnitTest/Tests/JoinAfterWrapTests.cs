using System.Linq.Expressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     Joins, applies and left joins that arrive after the query needs a wrap (after a Select or a Take).
    ///     The join converter calls <c>WrapIfRequired</c> early, before it maps lambda parameters; these tests
    ///     cover the apply and the data-source-selection branches, which no other test reaches after a wrap.
    /// </summary>
    [TestClass]
    public class JoinAfterWrapTests : TestBase
    {
        [TestMethod]
        public void CrossApply_after_Select_wraps_before_applying()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
                .Select(e => new { e.EquipId, e.ItemId })
                .CrossApply(x => db.CreateQuery<ItemBase>().Where(y => y.ItemId == x.ItemId).Take(1), (e, i) => new { e, i })
                .Select(x => new { x.e.EquipId, x.i.ItemDescription }),
                @"
SELECT t1.EquipId AS EquipId, t2.ItemDescription AS ItemDescription
FROM (
SELECT t3.EquipId AS EquipId, t3.ItemId AS ItemId
FROM Equipment AS t3
) AS t1
CROSS APPLY (
SELECT TOP (1) t4.ItemId AS ItemId, t4.ItemDescription AS ItemDescription
FROM ItemBase AS t4
WHERE (t4.ItemId = t1.ItemId)
) AS t2");
        }

        [TestMethod]
        public void OuterApply_after_Take_wraps_before_applying()
        {
            SqlAssert.Call(db => db.CreateQuery<Equipment>()
                .Take(5)
                .OuterApply(x => db.CreateQuery<ItemBase>().Where(y => y.ItemId == x.ItemId).Take(1), (e, i) => new { e, i })
                .Select(x => new { x.e.EquipId, x.i.ItemDescription }),
                @"
SELECT t1.EquipId AS EquipId, t2.ItemDescription AS ItemDescription
FROM (
SELECT TOP (5) t3.EquipId AS EquipId, t3.Model AS Model, t3.ItemId AS ItemId
FROM Equipment AS t3
) AS t1
OUTER APPLY (
SELECT TOP (1) t4.ItemId AS ItemId, t4.ItemDescription AS ItemDescription
FROM ItemBase AS t4
WHERE (t4.ItemId = t1.ItemId)
) AS t2");
        }

        [TestMethod]
        public void LeftJoin_with_data_source_selection_after_Take_is_refused_with_a_clear_message()
        {
            // The early WrapIfRequired(Join) is what makes this refuse. Without it the join is applied inside the
            // TOP (5) and the SQL is silently different (the Take would run after the left join).
            SqlAssert.Fails<InvalidCastException>(db => db.Source().From(() => new
                {
                    s = QueryExtensions.Table<Student>(),
                    sg = QueryExtensions.Table<StudentGrade>(),
                })
                .Take(5)
                .LeftJoin(x => x.sg, j => j.s.StudentId == j.sg.StudentId),
                "data source selection in the join method must be a data source");
        }
    }
}
