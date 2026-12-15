using System.Text.Json;
using CSweet.Agent.SDK;
using CSweet.Agent.Testing;
using Xunit;

namespace CSweet.Agent.GenerativeArtist.ComfyUI.Tests;

[Trait("Category","AgentHarness")]
public sealed class EducationalBoardTests
{
    [Fact]
    public async Task Board_corrects_missing_sound_once_and_returns_only_prompts()
    {
        var runtime=new AgentTestRuntime();
        var calls=0;
        runtime.RegisterCapability<JsonElement,JsonElement>(PlatformCapabilities.LlmChatStream,(q,_)=>{
            Assert.Contains("educational animation",q.GetRawText());
            string[] shots=["Close view.","Turn.","Compare.","Return."];
            if(++calls>1) shots=shots.Select(x=>x+" Audio: gentle rustle.").ToArray();
            return Task.FromResult(JsonSerializer.SerializeToElement(new {role="assistant",text=JsonSerializer.Serialize(new {shots})}));
        });
        var id=Guid.NewGuid();
        var host=new AgentTestHost(new GenerativeArtistAgent(),runtime,installationId:id.ToString());
        await host.ApplyConfigurationAsync(new(id,"1.0",new Dictionary<string,JsonElement>
        {
            ["llmProviderId"]=JsonSerializer.SerializeToElement(Guid.NewGuid()),
            ["llmModel"]=JsonSerializer.SerializeToElement("scripted")
        },[],1,"test"));
        var result=await host.ExecuteCapabilityAsync(GenerativeArtistAgent.StoryboardCapability,
            new {brief="Geometry",lesson="Rotation preserves lengths.",shots=new[]{"square","turn","compare","return"},idempotencyKey="board:1"});
        Assert.True(result.Succeeded,result.Error);
        Assert.Equal(2,calls);
        Assert.All(result.Value!.Value.GetProperty("shots").EnumerateArray(),s=>Assert.Contains("Audio:",s.GetString()));
    }
}
