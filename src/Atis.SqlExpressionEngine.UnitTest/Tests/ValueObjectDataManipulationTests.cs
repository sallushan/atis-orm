using System.Linq.Expressions;
using Atis.Orm.Services;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     Insert and Update assignments through a value object: <c>Vo = new V { Leaf = value }</c> lands on the
    ///     value object's own mapped columns, and <c>Vo = null</c> writes NULL to every column it owns.
    /// </summary>
    [TestClass]
    public class ValueObjectDataManipulationTests : TestBase
    {
        private static readonly DateTime Moment = new DateTime(2026, 1, 2);

        [TestMethod]
        public void Insert_writes_a_nested_value_object_to_its_mapped_columns()
        {
            SqlAssert.Call(db => db.CreateQuery<ValueObjectAnnotatedEntity>().Insert(() => new ValueObjectAnnotatedEntity
            {
                Id = 1,
                ValObjOutTime = new ZonedDateTimeValueObject { ZoneCode = "UTC", LocalDateTime = Moment, ZuluDateTime = Moment },
            }),
                @"
INSERT INTO VALUE_OBJECT_ANNOTATED_ENTITY (Id, OUT_DT_TM_FROM, OUT_DT_TM, OUT_DT_TM_ZULU)
VALUES (@p0, @p1, @p2, @p3)");
        }

        [TestMethod]
        public void Insert_of_a_null_value_object_writes_null_to_every_column_it_owns()
        {
            SqlAssert.Call(db => db.CreateQuery<ValueObjectAnnotatedEntity>().Insert(() => new ValueObjectAnnotatedEntity
            {
                Id = 1,
                ValObjOutTime = null,
            }),
                @"
INSERT INTO VALUE_OBJECT_ANNOTATED_ENTITY (Id, OUT_DT_TM_FROM, OUT_DT_TM, OUT_DT_TM_ZULU)
VALUES (@p0, @p1, @p2, @p3)");
        }

        [TestMethod]
        public void Update_writes_a_nested_value_object_and_outputs_it_under_its_whole_path()
        {
            SqlAssert.Call(db => db.CreateQuery<ValueObjectAnnotatedEntity>().Update(
                x => new ValueObjectAnnotatedEntity
                {
                    ValObjInTime = new ZonedDateTimeValueObject { ZoneCode = "PST", LocalDateTime = Moment, ZuluDateTime = Moment },
                    ValObjOutTime = null,
                },
                x => x.Id == 1,
                x => new object[] { x.ValObjOutTime.ZoneCode, x.ValObjInTime.ZoneCode }),
                @"
UPDATE t1
SET IN_DT_TM_TO = @p0,
	IN_DT_TM = @p1,
	IN_DT_TM_ZULU = @p2,
	OUT_DT_TM_FROM = @p3,
	OUT_DT_TM = @p4,
	OUT_DT_TM_ZULU = @p5
OUTPUT inserted.OUT_DT_TM_FROM AS ValObjOutTime_ZoneCode, inserted.IN_DT_TM_TO AS ValObjInTime_ZoneCode
FROM VALUE_OBJECT_ANNOTATED_ENTITY AS t1
WHERE (t1.Id = @p6)");
        }
    }
}
