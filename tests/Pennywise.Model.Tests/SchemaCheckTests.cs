using System.Text.Json;

namespace Pennywise.Model.Tests;

public sealed class SchemaCheckTests
{
    [Theory]
    [InlineData("""{"type":"number"}""", "1.5", """ "1.5" """)]
    [InlineData("""{"type":"integer"}""", "2", "2.5")]
    [InlineData("""{"type":"integer"}""", "2.0", """ "2" """)]
    [InlineData("""{"type":"boolean"}""", "true", "0")]
    [InlineData("""{"type":"boolean"}""", "false", """ "false" """)]
    [InlineData("""{"type":"null"}""", "null", "0")]
    [InlineData("""{"type":"array"}""", "[]", "{}")]
    [InlineData("""{"minimum":0.5}""", "0.5", "0.49")]
    [InlineData("""{"maximum":1}""", "1", "1.01")]
    [InlineData("""{"minimum":0}""", "1", "1e40")]
    [InlineData("""{"maximum":1}""", "1", "1e40")]
    [InlineData("""{"minItems":2}""", "[1,2]", "[1]")]
    [InlineData("""{"maxItems":2}""", "[1,2]", "[1,2,3]")]
    [InlineData("""{"items":{"type":"string"}}""", """["a","b"]""", """["a",1]""")]
    [InlineData("""{"items":{"items":{"maximum":1}}}""", "[[1]]", "[[1],[2]]")]
    public void A_value_fits_only_when_it_keeps_to_the_schema(string schema, string fitting, string other)
    {
        Assert.True(SchemaCheck.Fits(Parse(fitting), Parse(schema)));
        Assert.False(SchemaCheck.Fits(Parse(other), Parse(schema)));
    }

    [Theory]
    [InlineData("""{"type":["string","null"]}""")]
    [InlineData("""{"type":"text"}""")]
    [InlineData("""{"items":{"type":1}}""")]
    public void A_type_that_is_not_checked_is_not_supported(string schema)
    {
        Assert.Throws<NotSupportedException>(() => SchemaCheck.EnsureSupported(Parse(schema)));
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;
}
