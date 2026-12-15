namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

public class CreativeProfileTests
{
    [Fact]
    public void Character_guidance_uses_specific_owner_entries_and_validates_colors()
    {
        const string kits="""
        {"character:pip":{"guidance":"Pip wears a red hat","palette":["FF0000"],"exclusions":["stripes"]},
         "character:fern":{"guidance":"Fern has green scales"},"campaign:bad":{"palette":["junk"]}}
        """;
        var result=CreativeProfiles.Apply(kits,Guid.Empty,"profile:game character:pip",null);
        Assert.Contains("Pip wears a red hat",result.Guidance);
        Assert.Contains("#FF0000",result.Guidance);
        Assert.Contains("Avoid stripes",result.Guidance);
        Assert.DoesNotContain("Fern",result.Guidance);
        Assert.Throws<ArgumentException>(()=>CreativeProfiles.Apply(kits,Guid.Empty,"character:unknown",null));
        Assert.Throws<ArgumentException>(()=>CreativeProfiles.Apply(kits,Guid.Empty,"campaign:bad",null));
    }

    [Fact]
    public void Owner_kits_apply_in_scope_and_supply_a_verifiable_export_set()
    {
        var project=Guid.NewGuid();
        var kits=$$$"""
        {
          "enterprise":{"guidance":"Warm light","color":"123456"},
          "company":{"font":"Serif","watermark":"Studio"},
          "project:{{{project:D}}}":{"guidance":"Two tone"},
          "product:watch":{"color":"102030"},
          "campaign:summer":{"presets":{"social":[{"width":1080,"height":1080},{"width":1080,"height":1920}]}}
        }
        """;
        var result=CreativeProfiles.Apply(kits,project,"product:watch campaign:summer preset:social",null);
        Assert.Equal("Warm light Two tone",result.Guidance);
        Assert.Equal(2,result.Production!.Exports.Count);
        Assert.All(result.Production.Exports,e=>{
            Assert.Equal("Studio",e.Text);
            Assert.Equal("Serif",e.Font);
            Assert.Equal("102030",e.Color);
            Assert.Equal("bottom-right",e.Position);
        });
        Assert.Equal("Warm light",CreativeProfiles.Apply(kits,Guid.NewGuid(),"test",null).Guidance);
        Assert.Throws<ArgumentException>(()=>CreativeProfiles.Apply(kits,project,"preset:social",null));
    }

    [Theory]
    [InlineData("Convert this video to 30 fps",30,0)]
    [InlineData("Export at 30 fps",30,0)]
    [InlineData("Trim from 2 seconds to 8 seconds at 24 fps",24,2)]
    public void Timing_is_independent_of_frame_rate(string brief,int fps,double start)
    {
        var e=ExportPlanner.Build("finish","export",brief,Guid.Empty,null,[Guid.NewGuid()],true).Production!.Exports.Single();
        Assert.Equal(fps,e.Fps);
        Assert.Equal(start,e.Start);
    }
}
