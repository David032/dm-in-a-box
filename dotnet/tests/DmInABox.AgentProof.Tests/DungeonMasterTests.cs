using System.Text.Json;
using DungeonMasterService = DmInABox.DungeonMaster.DungeonMaster;

namespace DmInABox.AgentProof.Tests;

public class DungeonMasterTests
{
    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    public void IncompatibleSavedToolResultRequiresRecovery(string value)
    {
        Assert.Throws<IncompatibleReplayException>(() => DungeonMasterService.Read<List<string>>(value));
    }

    [Fact]
    public void RequiresValidBoundedStructuredResolution()
    {
        var result = DungeonMasterService.ParseResolution("""{"response":"Done.","effects":[{"type":"damage","amount":2}]}""");
        Assert.Equal("Done.", result.Response);
        Assert.Equal("damage", Assert.Single(result.Effects).Type);
        Assert.Throws<JsonException>(() => DungeonMasterService.ParseResolution("""{"response":"Done.","unexpected":true}"""));
        Assert.Throws<InvalidOperationException>(() => DungeonMasterService.ParseResolution("""{"response":" ","effects":[]}"""));
        Assert.Throws<InvalidOperationException>(() => DungeonMasterService.ParseResolution(
            $$"""{"response":"{{new string('x', 10001)}}"}"""));
    }
}
