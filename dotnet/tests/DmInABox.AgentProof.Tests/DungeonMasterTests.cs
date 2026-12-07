using System.Text.Json;
using DungeonMasterService = DmInABox.DungeonMaster.DungeonMaster;

namespace DmInABox.AgentProof.Tests;

public class DungeonMasterTests
{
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
