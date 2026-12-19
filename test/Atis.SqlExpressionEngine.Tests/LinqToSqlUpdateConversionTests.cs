using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlUpdateConversionTests
{
    private static readonly EntityMetadata PersonMapping = new(
        typeof(Person),
        new SqlTable("people", schema: "hr", database: null, server: null),
        [
            new TableColumn("person_id", nameof(Person.Id)),
            new TableColumn("first_name", nameof(Person.FirstName)),
            new TableColumn("age_years", nameof(Person.Age))
        ],
        new Dictionary<string, NavigationInfo>(),
        new Dictionary<string, LambdaExpression>());

    [Fact]
    public void Convert_Update_BindsMappedAssignmentsAndFilterToTheTarget()
    {
        var firstName = "John";
        Expression<Func<IQueryable<Person>, int>> command = people => people.Update(
            person => new Person { Age = person.Age + 1, FirstName = firstName },
            person => person.Id == 17);

        var update = Convert(command);

        AssertTargetAndWhere(update, 17);
        Assert.Equal(new[] { "age_years", "first_name" }, update.Columns);
        Assert.Collection(update.Values,
            age =>
            {
                var increment = Assert.IsType<SqlBinaryExpression>(age);
                Assert.Equal(SqlExpressionType.Add, increment.NodeType);
                AssertTargetColumn(increment.Left, update.DataSource, "age_years");
                Assert.Equal(1, Assert.IsType<SqlLiteralExpression>(increment.Right).LiteralValue);
            },
            name =>
            {
                var parameter = Assert.IsType<SqlParameterExpression>(name);
                Assert.Equal("John", parameter.Value);
                Assert.Equal(typeof(string), parameter.ValueType);
            });
        Assert.Empty(update.Outputs);
    }

    [Fact]
    public void Convert_UpdateWithOutput_UsesInsertedRowColumnsAndMemberAliasesInSelectorOrder()
    {
        Expression<Func<IQueryable<Person>, IReadOnlyList<IReadOnlyDictionary<string, object>>>> command =
            people => people.Update(
                person => new Person { FirstName = "Jo" },
                person => person.Id == 23,
                person => new object[] { person.FirstName, person.Id });

        var update = Convert(command);

        AssertTargetAndWhere(update, 23);
        Assert.Equal("first_name", Assert.Single(update.Columns));
        Assert.Equal("Jo", Assert.IsType<SqlLiteralExpression>(Assert.Single(update.Values)).LiteralValue);
        Assert.Collection(update.Outputs,
            output => AssertOutput(output, nameof(Person.FirstName), "first_name"),
            output => AssertOutput(output, nameof(Person.Id), "person_id"));
    }

    private static SqlUpdateExpression Convert(LambdaExpression command)
    {
        var call = (MethodCallExpression)command.Body;
        var source = new QueryRootExpression(typeof(Person));
        var expression = call.Update(null, [source, .. call.Arguments.Skip(1)]);
        return Assert.IsType<SqlUpdateExpression>(LinqToSqlTestConverter.Convert(expression, PersonMapping));
    }

    private static void AssertTargetAndWhere(SqlUpdateExpression update, int expectedId)
    {
        var target = update.Source.FromSource;
        Assert.Equal(target.Alias, update.DataSource);
        Assert.Empty(update.Source.Joins);
        var table = Assert.IsType<SqlTableExpression>(target.QuerySource).SqlTable;
        Assert.Equal("hr", table.Schema);
        Assert.Equal("people", table.TableName);

        var where = Assert.IsType<SqlFilterClauseExpression>(update.Source.WhereClause);
        Assert.Equal(SqlExpressionType.WhereClause, where.NodeType);
        var condition = Assert.Single(where.FilterConditions);
        Assert.False(condition.UseOrOperator);
        var comparison = Assert.IsType<SqlBinaryExpression>(condition.Predicate);
        Assert.Equal(SqlExpressionType.Equal, comparison.NodeType);
        AssertTargetColumn(comparison.Left, target.Alias, "person_id");
        Assert.Equal(expectedId, Assert.IsType<SqlLiteralExpression>(comparison.Right).LiteralValue);
    }

    private static void AssertTargetColumn(SqlExpression expression, Guid targetAlias, string columnName)
    {
        var column = Assert.IsType<SqlDataSourceColumnExpression>(expression);
        Assert.Equal(targetAlias, column.DataSourceAlias);
        Assert.Equal(columnName, column.ColumnName);
    }

    private static void AssertOutput(SelectColumn output, string alias, string columnName)
    {
        Assert.Equal(alias, output.Alias);
        var column = Assert.IsType<SqlOutputColumnExpression>(output.ColumnExpression);
        Assert.Equal(SqlOutputSource.Inserted, column.Source);
        Assert.Equal(columnName, column.ColumnName);
    }

    private sealed class Person
    {
        public int Id { get; set; }
        public string FirstName { get; set; } = "";
        public int Age { get; set; }
    }
}
