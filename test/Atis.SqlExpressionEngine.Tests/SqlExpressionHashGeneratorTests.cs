using Atis.SqlExpressionEngine.SqlExpressions;
using Atis.SqlExpressionEngine.Visitors;

namespace Atis.SqlExpressionEngine.Tests;

public class SqlExpressionHashGeneratorTests
{
    [Fact]
    public void GenerateHash_TreesWithDifferentParameterValues_HaveDifferentHashes()
    {
        // The hash tells whether two expressions of one tree are the same expression, so the value counts.
        Assert.NotEqual(SqlExpressionHashGenerator.GenerateHash(CreateTree(3)),
            SqlExpressionHashGenerator.GenerateHash(CreateTree(9)));
        Assert.Equal(SqlExpressionHashGenerator.GenerateHash(CreateTree(3)),
            SqlExpressionHashGenerator.GenerateHash(CreateTree(3)));
    }

    [Fact]
    public void GenerateHash_VaryingNestedLiteralValues_AffectsHash()
    {
        var hashes = Enumerable.Range(0, 8)
            .Select(literal => SqlExpressionHashGenerator.GenerateHash(CreateTree(3, literal)));

        Assert.True(hashes.Distinct().Count() > 1);
    }

    [Fact]
    public void Generate_ReusedGenerator_StartsFreshForEachTree()
    {
        var generator = new SqlExpressionHashGenerator();
        var tree = CreateTree(3);
        var original = generator.Generate(tree);

        generator.Generate(new SqlLiteralExpression("unrelated"));

        Assert.Equal(original, generator.Generate(tree));
    }

    private static SqlExpression CreateTree(int parameter, int literal = 10)
        => new SqlBinaryExpression(new SqlFunctionExpression("ABS", new SqlLiteralExpression(literal)),
            new SqlParameterExpression(parameter), SqlExpressionType.GreaterThan);
}
