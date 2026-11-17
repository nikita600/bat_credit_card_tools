using Xunit;

namespace BatTools.Formats.Tests;

public class SmokeTests
{
    [Fact]
    public void FormatsAssemblyLoads() =>
        Assert.Equal("BatTools.Formats", typeof(IGameFiles).Assembly.GetName().Name);
}
