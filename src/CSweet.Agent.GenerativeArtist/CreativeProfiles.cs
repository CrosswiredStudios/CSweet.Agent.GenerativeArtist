using System.Text.Json;
using System.Text.RegularExpressions;

namespace CSweet.Agent.GenerativeArtist;

/// <summary>Owner-authored creative defaults. No provider IDs, asset IDs, credentials or grants.</summary>
internal sealed record BrandKit(string? Guidance = null, string? Color = null, string? Font = null,
    string? Watermark = null, Dictionary<string, MediaExport[]>? Presets = null);

internal static class CreativeProfiles
{
    internal static (string Guidance,MediaProduction? Production) Apply(string json, Guid project,
        string brief, MediaProduction? production)
    {
        if (production != null && (production.Exports == null || production.Exports.Any(e=>e==null)))
            throw new ArgumentException("Specify a valid list of exports.");
        if (string.IsNullOrWhiteSpace(json)) return ("",production);
        Dictionary<string,BrandKit>? profiles;
        try
        {
            profiles=JsonSerializer.Deserialize<Dictionary<string,BrandKit>>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException) { throw new ArgumentException("Ask the owner to correct the creative profile JSON."); }
        if (profiles == null || profiles.Values.Any(x=>x==null)) throw new ArgumentException("The creative profile is empty.");
        var keys = new List<string> { "enterprise","company" };
        if (project!=Guid.Empty) keys.Add($"project:{project:D}");
        foreach (var level in new[]{"product","campaign"})
        {
            var m=Regex.Match(brief,@"\b"+level+@"\s*:\s*([a-zA-Z0-9_-]+)",RegexOptions.IgnoreCase);
            if (m.Success) keys.Add($"{level}:{m.Groups[1].Value.ToLowerInvariant()}");
        }
        var guidance=new List<string>();
        var presets=new Dictionary<string,MediaExport[]>(StringComparer.OrdinalIgnoreCase);
        string? font=null,color=null,watermark=null;
        foreach (var key in keys)
        {
            if (!profiles.TryGetValue(key,out var kit)) continue;
            if (!string.IsNullOrWhiteSpace(kit.Guidance)) guidance.Add(kit.Guidance);
            font=kit.Font ?? font;
            color=kit.Color ?? color;
            watermark=kit.Watermark ?? watermark;
            if (kit.Presets!=null)
                foreach(var pair in kit.Presets) presets[pair.Key]=pair.Value;
        }
        var preset=Regex.Match(brief,@"\bpreset\s*:\s*([a-zA-Z0-9_-]+)",RegexOptions.IgnoreCase);
        if (preset.Success)
        {
            if (!presets.TryGetValue(preset.Groups[1].Value,out var exports) || exports is not {Length:>=1 and <=4} ||
                exports.Any(e=>e==null || e.Width==null || e.Height==null))
                throw new ArgumentException("Choose a configured preset with one to four sized exports.");
            if (production?.Exports.Any(e=>e.Stabilize)==true)
                exports=exports.Select(e=>e with { Stabilize=true }).ToArray();
            production=(production ?? new MediaProduction(exports)) with { Exports=exports };
        }
        if (production!=null)
        {
            var list=production.Exports.Select(e=>e with {
                Text=e.Text ?? watermark, Font=font ?? e.Font, Color=color ?? e.Color,
                Position=e.Text==null && watermark!=null ? "bottom-right" : e.Position
            }).ToArray();
            production=production with { Exports=list };
        }
        return (string.Join(" ",guidance),production);
    }
}
