using System.Text.Json.Nodes;
using HidShaper.Core.Profiles;
using Xunit;

namespace HidShaper.Core.Tests;

public class JsonPathTests
{
    private const string Sample = """
        {
          "features": {
            "set": {
              "display": {
                "fields": [
                  { "name": "invert", "offset": 0, "bit": 0, "default": 1 },
                  { "name": "backlight_off", "offset": 0, "bit": 1, "default": 0 }
                ]
              }
            }
          },
          "timing": { "longPressMs": 500 }
        }
        """;

    [Fact]
    public void Resolves_Array_Element_Implicitly_By_Name()
    {
        var root = JsonNode.Parse(Sample);
        Assert.True(JsonPath.TryResolve(root, "features.set.display.fields.invert.default", out var node, out var error), error);
        Assert.Equal(1, node!.GetValue<int>());

        Assert.True(JsonPath.TryResolve(root, "features.set.display.fields.backlight_off.default", out node, out error), error);
        Assert.Equal(0, node!.GetValue<int>());
    }

    [Fact]
    public void Resolves_By_Index_And_Explicit_Selector()
    {
        var root = JsonNode.Parse(Sample);
        Assert.True(JsonPath.TryResolve(root, "features.set.display.fields[1].default", out var node, out var error), error);
        Assert.Equal(0, node!.GetValue<int>());

        Assert.True(JsonPath.TryResolve(root, "features.set.display.fields[name=invert].default", out node, out error), error);
        Assert.Equal(1, node!.GetValue<int>());
    }

    [Fact]
    public void TrySet_Updates_Matched_Field()
    {
        var root = JsonNode.Parse(Sample);
        Assert.True(JsonPath.TrySet(root, "features.set.display.fields.invert.default", JsonValue.Create(0), out var error), error);
        Assert.True(JsonPath.TrySet(root, "timing.longPressMs", JsonValue.Create(700), out error), error);

        Assert.True(JsonPath.TryResolve(root, "features.set.display.fields.invert.default", out var node, out error), error);
        Assert.Equal(0, node!.GetValue<int>());
        Assert.Equal(700, root!["timing"]!["longPressMs"]!.GetValue<int>());
    }

    [Fact]
    public void Missing_Or_Ambiguous_Name_Fails()
    {
        var root = JsonNode.Parse(Sample);
        Assert.False(JsonPath.TryResolve(root, "features.set.display.fields.clock.default", out _, out var error));
        Assert.Contains("no array element", error);

        var ambiguous = JsonNode.Parse("""{"fields":[{"name":"x","default":1},{"name":"x","default":2}]}""");
        Assert.False(JsonPath.TryResolve(ambiguous, "fields.x.default", out _, out error));
        Assert.Contains("ambiguous", error);

        Assert.False(JsonPath.TrySet(root, "features.set.display.fields.invert.missing", JsonValue.Create(1), out _));
    }
}
