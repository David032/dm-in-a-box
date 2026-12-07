using DmInABox.Foundation;

namespace DmInABox.AgentProof.Tests;

public class FlywayChecksumTests
{
    [Fact]
    public void ChecksumMatchesFlywayCrcAndIgnoresLineEndingsAndBom()
    {
        Assert.Equal(unchecked((int)0xcbf43926), SchemaMigrator.FlywayChecksum("123\n456\r\n789"));
        Assert.Equal(SchemaMigrator.FlywayChecksum("CREATE\nTABLE"),
            SchemaMigrator.FlywayChecksum("\uFEFFCREATE\r\nTABLE\r\n"));
    }
}
