using Basalt.Services.Charts.Files;
using Xunit;

namespace Basalt.Tests.Services.Charts.Model;

public class StructureSoundsTests
{
    [Fact]
    public void WithoutSoundsEveryVolumeIsFull()
    {
        var sounds = ChartLoader.Load("{}").Chart!.Sounds;
        Assert.True(sounds.IsDefault);
        Assert.Equal(1f, sounds.Slide);
    }

    [Fact]
    public void GivenVolumesAreKeptAndTheRestStayFull()
    {
        var sounds = ChartLoader.Load(/*lang=json,strict*/ """{ "sounds": { "slide": 0.3, "spawn": 0.5 } }""").Chart!.Sounds;
        Assert.Equal(0.3f, sounds.Slide);
        Assert.Equal(0.5f, sounds.Spawn);
        Assert.Equal(1f, sounds.Flight);
        Assert.Equal(1f, sounds.Grounded);
        Assert.False(sounds.IsDefault);
    }

    [Theory]
    [InlineData("slide", 1.5)]
    [InlineData("grounded", -0.1)]
    public void AVolumeOutsideZeroToOneDoesNotLoad(string sound, double volume)
    {
        var result = ChartLoader.Load($$"""{ "sounds": { "{{sound}}": {{volume.ToString(System.Globalization.CultureInfo.InvariantCulture)}} } }""");
        Assert.Null(result.Chart);
        Assert.Contains($"sounds.{sound} must be 0 to 1", result.Errors);
    }
}
