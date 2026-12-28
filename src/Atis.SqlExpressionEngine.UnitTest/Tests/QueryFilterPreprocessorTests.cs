using Atis.Expressions;
using Atis.Orm.Filters;
using Atis.Orm.Metadata;
using Atis.Orm.Preprocessing;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.UnitTest.Services;
using System.Linq.Expressions;
using Model = Atis.SqlExpressionEngine.UnitTest.Services.Model;

namespace Atis.SqlExpressionEngine.UnitTest.Tests
{
    /// <summary>
    ///     Step 3 of global filters, through the real preprocessor provider: where the filter lands for joins, subqueries,
    ///     navigations and data changes. Text only; the database tests come with step 5.
    /// </summary>
    [TestClass]
    public class QueryFilterPreprocessorTests : TestBase
    {
        private static OrmModel FilterModel()
        {
            var filters = new OrmModel(new EntityMetadataBuilder(new ReflectionService()));
            void Add<T>(Expression<Func<T, bool>> p) where T : class => filters.AddQueryFilter(new QueryFilterDefinition(typeof(T), p));
            Add<Student>(s => s.Age > 18);
            Add<StudentGrade>(g => g.Grade != "X");
            Add<StudentGradeDetail>(d => d.TotalMarks > 10);
            Add<Asset>(a => a.Description != "gone");
            Add<ItemBase>(i => i.ItemDescription != "gone");
            Add<ItemExtension>(i => i.UnitPrice > 0);
            return filters;
        }

        private Expression Filtered(Expression expression, OrmModel? filters = null)
        {
            var model = new Model(new ReflectionService());
            var provider = new OrmExpressionPreprocessorProvider(new TestOrmModel(model, filters ?? FilterModel()), new ReflectionService(), new ExpressionEvaluator(),
                plugins: null);
            return provider.Preprocess(expression);
        }

        private void Probe(string heading, Expression e)
        {
            var field = typeof(ExpectedSql).GetField(heading.Replace(' ', '_')) ?? throw new InvalidOperationException($"No expected SQL for \"{heading}\".");
            this.Test(heading, this.Filtered(e), (string)field.GetRawConstantValue()!);
        }

        [TestMethod]
        public void P01_plain_root() =>
            Probe("plain root", queryProvider.DataSet<StudentGrade>().Where(g => g.RowId != "z").Expression);

        [TestMethod]
        public void P02_left_join_keeps_each_side_filtered_inside_its_own_derived_table() =>
            Probe("left join", queryProvider.DataSet<StudentGrade>()
                .LeftJoin(queryProvider.DataSet<StudentGradeDetail>(), (g, d) => new { g, d }, j => j.g.RowId == j.d.StudentGradeRowId).Expression);

        [TestMethod]
        public void P03_inner_join() =>
            Probe("inner join", queryProvider.DataSet<StudentGrade>()
                .InnerJoin(queryProvider.DataSet<StudentGradeDetail>(), (g, d) => new { g, d }, j => j.g.RowId == j.d.StudentGradeRowId).Expression);

        [TestMethod]
        public void P04_full_outer_join() =>
            Probe("full join", queryProvider.DataSet<StudentGrade>()
                .FullOuterJoin(queryProvider.DataSet<StudentGradeDetail>(), (g, d) => new { g, d }, j => j.g.RowId == j.d.StudentGradeRowId).Expression);

        [TestMethod]
        public void P05_subquery_any() =>
            Probe("any subquery", queryProvider.DataSet<StudentGrade>()
                .Where(g => queryProvider.DataSet<StudentGradeDetail>().Any(d => d.StudentGradeRowId == g.RowId)).Expression);

        [TestMethod]
        public void P06_navigation_to_children_any() =>
            Probe("nav children any", new Queryable<StudentGrade>(new QueryProvider())
                .Where(x => x.NavStudentGradeDetails.Any(y => y.MarksGained > 50)).Expression);

        [TestMethod]
        public void P07_navigation_to_parent() =>
            Probe("nav to parent", new Queryable<StudentGrade>(new QueryProvider())
                .Select(x => new { x.RowId, x.NavParentStudent.Name }).Expression);

        [TestMethod]
        public void P08_left_navigation_join()
        {
            Probe("nav item", new Queryable<Equipment>(new QueryProvider())
                .Where(x => x.NavItem().UnitPrice > 500)
                .Select(x => new { x.NavItem().ItemId, x.EquipId }).Expression);
        }

        [TestMethod]
        public void P09_delete()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Delete(x => x.SerialNumber == "123");
            Probe("delete", expr.Body);
        }

        [TestMethod]
        public void P10_update()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Update(x => new Asset { SerialNumber = "ABC" }, x => x.SerialNumber == "123");
            Probe("update", expr.Body);
        }

        [TestMethod]
        public void P11_delete_through_navigation()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Delete(asset => asset.NavItem(), asset => asset.SerialNumber == "123");
            Probe("delete nav", expr.Body);
        }

        [TestMethod]
        public void P12_update_through_navigation()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Update(
                asset => asset.NavItem(),
                asset => new ItemBase { ItemDescription = asset.NavItem().ItemDescription + asset.SerialNumber },
                asset => asset.SerialNumber == "123");
            Probe("update nav", expr.Body);
        }

        [TestMethod]
        public void P13_insert_target_is_not_filtered()
        {
            var assets = new Queryable<Asset>(this.queryProvider);
            Expression<Func<int>> expr = () => assets.Insert(() => new Asset { SerialNumber = "ABC" });
            Probe("insert", expr.Body);
        }

        [TestMethod]
        public void P14_table_in_from()
        {
            Expression<Func<object>> expr = () => queryProvider
                .From(() => new { g = QueryExtensions.Table<StudentGrade>() });
            Probe("from table", expr.Body);
        }

        // ---- the preprocessor on its own ------------------------------------------------------------------------

        [TestMethod]
        public void With_no_filters_the_tree_is_returned_untouched()
        {
            var empty = new OrmModel(new EntityMetadataBuilder(new ReflectionService()));
            var tree = queryProvider.DataSet<StudentGrade>().Where(g => g.RowId != "z").Expression;
            var normalized = new Atis.SqlExpressionEngine.Preprocessors.QueryRootNormalizationPreprocessor().Preprocess(tree);

            Assert.AreSame(normalized, new QueryFilterPreprocessor(empty).Preprocess(normalized));
        }

        [TestMethod]
        public void A_second_run_changes_nothing()
        {
            var tree = queryProvider.DataSet<StudentGrade>().Where(g => g.RowId != "z").Expression;
            var normalized = new Atis.SqlExpressionEngine.Preprocessors.QueryRootNormalizationPreprocessor().Preprocess(tree);
            var preprocessor = new QueryFilterPreprocessor(FilterModel());

            var once = preprocessor.Preprocess(normalized);
            Assert.AreNotSame(normalized, once);
            Assert.AreSame(once, preprocessor.Preprocess(once));
        }

        [TestMethod]
        public void An_entity_without_a_filter_is_left_alone()
        {
            var tree = queryProvider.DataSet<StudentAttendance>().Where(a => a.StudentId != "z").Expression;
            var normalized = new Atis.SqlExpressionEngine.Preprocessors.QueryRootNormalizationPreprocessor().Preprocess(tree);
            Assert.AreSame(normalized, new QueryFilterPreprocessor(FilterModel()).Preprocess(normalized));
        }

        [TestMethod]
        public void P15_a_filter_that_navigates_to_a_table_with_its_own_filter()
        {
            var filters = new OrmModel(new EntityMetadataBuilder(new ReflectionService()));
            filters.AddQueryFilter(new QueryFilterDefinition(typeof(StudentGrade),
                (Expression<Func<StudentGrade, bool>>)(g => g.NavParentStudent.Age > 30)));
            filters.AddQueryFilter(new QueryFilterDefinition(typeof(Student),
                (Expression<Func<Student, bool>>)(s => s.Age > 18)));

            this.Test("navigating filter",
                this.Filtered(new Queryable<StudentGrade>(new QueryProvider()).Select(g => g.RowId).Expression, filters),
                ExpectedSql.navigating_filter);
        }

        /// <summary>The SQL each probe is expected to produce, by heading (spaces written as underscores).</summary>
        private static class ExpectedSql
        {
        public const string navigating_filter = """
	select a_1.RowId as Col1
	from StudentGrade as a_1
			inner join (
				select a_3.StudentId as StudentId, a_3.Name as Name, a_3.Address as Address, a_3.Age as Age, a_3.AdmissionDate as AdmissionDate, a_3.RecordCreateDate as RecordCreateDate, a_3.RecordUpdateDate as RecordUpdateDate, a_3.StudentType as StudentType, a_3.CountryID as CountryID, a_3.HasScholarship as HasScholarship
				from Student as a_3
				where (a_3.Age > 18)
			) as NavParentStudent_2 on (NavParentStudent_2.StudentId = a_1.StudentId)
	where (NavParentStudent_2.Age > 30)
""";
        public const string plain_root = """
	select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
	from StudentGrade as a_1
	where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		 and ((a_1.RowId <> 'z') or (a_1.RowId is null))
""";

        public const string left_join = """
	select a_2.RowId as RowId, a_2.StudentId as StudentId, a_2.Grade as Grade, a_3.RowId as RowId_1, a_3.StudentGradeRowId as StudentGradeRowId, a_3.SubjectId as SubjectId, a_3.MarksGained as MarksGained, a_3.TotalMarks as TotalMarks
	from (
			select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
			from StudentGrade as a_1
			where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		) as a_2
			left join (
				select a_4.RowId as RowId, a_4.StudentGradeRowId as StudentGradeRowId, a_4.SubjectId as SubjectId, a_4.MarksGained as MarksGained, a_4.TotalMarks as TotalMarks
				from StudentGradeDetail as a_4
				where (a_4.TotalMarks > 10)
			) as a_3 on (a_2.RowId = a_3.StudentGradeRowId)
""";

        public const string inner_join = """
	select a_2.RowId as RowId, a_2.StudentId as StudentId, a_2.Grade as Grade, a_3.RowId as RowId_1, a_3.StudentGradeRowId as StudentGradeRowId, a_3.SubjectId as SubjectId, a_3.MarksGained as MarksGained, a_3.TotalMarks as TotalMarks
	from (
			select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
			from StudentGrade as a_1
			where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		) as a_2
			inner join (
				select a_4.RowId as RowId, a_4.StudentGradeRowId as StudentGradeRowId, a_4.SubjectId as SubjectId, a_4.MarksGained as MarksGained, a_4.TotalMarks as TotalMarks
				from StudentGradeDetail as a_4
				where (a_4.TotalMarks > 10)
			) as a_3 on (a_2.RowId = a_3.StudentGradeRowId)
""";

        public const string full_join = """
	select a_2.RowId as RowId, a_2.StudentId as StudentId, a_2.Grade as Grade, a_3.RowId as RowId_1, a_3.StudentGradeRowId as StudentGradeRowId, a_3.SubjectId as SubjectId, a_3.MarksGained as MarksGained, a_3.TotalMarks as TotalMarks
	from (
			select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
			from StudentGrade as a_1
			where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		) as a_2
			full outer join (
				select a_4.RowId as RowId, a_4.StudentGradeRowId as StudentGradeRowId, a_4.SubjectId as SubjectId, a_4.MarksGained as MarksGained, a_4.TotalMarks as TotalMarks
				from StudentGradeDetail as a_4
				where (a_4.TotalMarks > 10)
			) as a_3 on (a_2.RowId = a_3.StudentGradeRowId)
""";

        public const string any_subquery = """
	select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
	from StudentGrade as a_1
	where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		 and exists(
			select 1 as Col1
			from StudentGradeDetail as a_2
			where (a_2.TotalMarks > 10)
				 and (a_2.StudentGradeRowId = a_1.RowId)
		)
""";

        public const string nav_children_any = """
	select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
	from StudentGrade as a_1
	where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		 and exists(
			select 1 as Col1
			from StudentGradeDetail as a_2
			where (a_2.TotalMarks > 10)
				 and (a_1.RowId = a_2.StudentGradeRowId)
				 and (a_2.MarksGained > 50)
		)
""";

        public const string nav_to_parent = """
	select a_1.RowId as RowId, NavParentStudent_2.Name as Name
	from StudentGrade as a_1
			inner join (
				select a_3.StudentId as StudentId, a_3.Name as Name, a_3.Address as Address, a_3.Age as Age, a_3.AdmissionDate as AdmissionDate, a_3.RecordCreateDate as RecordCreateDate, a_3.RecordUpdateDate as RecordUpdateDate, a_3.StudentType as StudentType, a_3.CountryID as CountryID, a_3.HasScholarship as HasScholarship
				from Student as a_3
				where (a_3.Age > 18)
			) as NavParentStudent_2 on (NavParentStudent_2.StudentId = a_1.StudentId)
	where ((a_1.Grade <> 'X') or (a_1.Grade is null))
""";

        public const string nav_item = """
	select NavItem_2.ItemId as ItemId, a_1.EquipId as EquipId
	from Equipment as a_1
			left join (
				select a_3.ItemId as ItemId, a_3.UnitPrice as UnitPrice
				from ItemExtension as a_3
				where (a_3.UnitPrice > 0)
			) as NavItem_2 on (NavItem_2.ItemId = a_1.ItemId)
	where (NavItem_2.UnitPrice > 500)
""";

        public const string delete = """
delete a_1
from Asset as a_1
	where ((a_1.Description <> 'gone') or (a_1.Description is null))
		 and (a_1.SerialNumber = '123')
""";

        public const string update = """
update a_1
	set SerialNumber = 'ABC'
from Asset as a_1
	where ((a_1.Description <> 'gone') or (a_1.Description is null))
		 and (a_1.SerialNumber = '123')
""";

        public const string delete_nav = """
delete NavItem_2
from Asset as a_1
			inner join ItemBase as NavItem_2 on ((NavItem_2.ItemId = a_1.ItemId) and ((NavItem_2.ItemDescription <> 'gone') or (NavItem_2.ItemDescription is null)))
	where ((a_1.Description <> 'gone') or (a_1.Description is null))
		 and (a_1.SerialNumber = '123')
""";

        public const string update_nav = """
update NavItem_2
	set ItemDescription = Concat(NavItem_2.ItemDescription, a_1.SerialNumber)
from Asset as a_1
			inner join ItemBase as NavItem_2 on ((NavItem_2.ItemId = a_1.ItemId) and ((NavItem_2.ItemDescription <> 'gone') or (NavItem_2.ItemDescription is null)))
	where ((a_1.Description <> 'gone') or (a_1.Description is null))
		 and (a_1.SerialNumber = '123')
""";

        public const string insert = """
insert into Asset (SerialNumber)
values ('ABC')
""";

        public const string from_table = """
	select a_2.RowId as RowId, a_2.StudentId as StudentId, a_2.Grade as Grade
	from (
			select a_1.RowId as RowId, a_1.StudentId as StudentId, a_1.Grade as Grade
			from StudentGrade as a_1
			where ((a_1.Grade <> 'X') or (a_1.Grade is null))
		) as a_2
""";

        }
    }
}
