using System.Linq.Expressions;
using Atis.SqlExpressionEngine.ExpressionExtensions;
using Atis.SqlExpressionEngine.SqlExpressions;

namespace Atis.SqlExpressionEngine.Tests;

public class LinqToSqlInsertConversionTests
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
    public void Convert_Insert_UsesMappedTargetAndPairsColumnsWithValuesInInitializerOrder()
    {
        var firstName = "John";
        Expression<Func<IQueryable<Person>, int>> command =
            people => people.Insert(() => new Person { Age = 42, FirstName = firstName });

        var insert = Assert.IsType<SqlInsertExpression>(Convert(command));

        Assert.Equal("hr", insert.Table.Schema);
        Assert.Equal("people", insert.Table.TableName);
        Assert.Equal(new[] { "age_years", "first_name" }, insert.Columns);
        Assert.Collection(insert.Values,
            age => Assert.Equal(42, Assert.IsType<SqlLiteralExpression>(age).LiteralValue),
            name =>
            {
                var parameter = Assert.IsType<SqlParameterExpression>(name);
                Assert.Equal("John", parameter.Value);
                Assert.Equal(typeof(string), parameter.ValueType);
            });
        Assert.Empty(insert.Outputs);
    }

    [Fact]
    public void Convert_InsertWithOutput_UsesInsertedRowColumnsAndMemberAliasesInSelectorOrder()
    {
        Expression<Func<IQueryable<Person>, IReadOnlyList<IReadOnlyDictionary<string, object>>>> command =
            people => people.Insert(
                () => new Person { FirstName = "John" },
                person => new object[] { person.FirstName, person.Id });

        var insert = Assert.IsType<SqlInsertExpression>(Convert(command));

        Assert.Equal("first_name", Assert.Single(insert.Columns));
        Assert.Equal("John", Assert.IsType<SqlLiteralExpression>(Assert.Single(insert.Values)).LiteralValue);
        Assert.Collection(insert.Outputs,
            output => AssertOutput(output, nameof(Person.FirstName), "first_name"),
            output => AssertOutput(output, nameof(Person.Id), "person_id"));
    }

    [Fact]
    public void Convert_InsertIntoFilteredTarget_RejectsComposedDestination()
    {
        Expression<Func<IQueryable<Person>, int>> command =
            people => people.Insert(() => new Person { FirstName = "John" });
        var filtered = People().Where(person => person.Age > 18);

        var exception = Assert.Throws<InvalidOperationException>(() => Convert(command, filtered));

        Assert.Contains("requires an uncomposed query for exactly one mapped table", exception.Message);
        Assert.Contains(nameof(QueryExtensions.BulkInsert), exception.Message);
    }

    private static IQueryable<Person> People()
        => new EnumerableQuery<Person>(new QueryRootExpression(typeof(Person)));

    private static SqlExpression Convert(LambdaExpression command, IQueryable<Person>? destination = null)
    {
        // Bind the terminal call to the query root without invoking the LINQ provider.
        var call = (MethodCallExpression)command.Body;
        var expression = call.Update(null, [(destination ?? People()).Expression, .. call.Arguments.Skip(1)]);
        return LinqToSqlTestConverter.Convert(expression, PersonMapping);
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
