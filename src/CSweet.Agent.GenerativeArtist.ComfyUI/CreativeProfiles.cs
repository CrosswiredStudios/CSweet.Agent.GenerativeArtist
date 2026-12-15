using System.Text.Json;
using System.Text.RegularExpressions;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

/// <summary>Owner-authored creative defaults. No provider IDs, asset IDs, credentials or grants.</summary>
internal sealed record BrandKit(string? Guidance = null, string? Color = null, string? Font = null,
    string? Watermark = null, Dictionary<string, MediaExport[]>? Presets = null,
    string[]? Palette = null, string[]? Exclusions = null,
    VisualReference[]? References = null, int Revision = 1);

internal sealed record VisualReference(string Name, string Role, string? Sha256 = null);

internal sealed record CreativeDirection(string Guidance, MediaProduction? Production, VisualReference[] References)
{
    // The position in this list is also the provider input position. Never take an index from inference.
    internal string OrderedGuidance => string.Join(" ",References.Select((r,i) => $"Picture {i+1} supplies {r.Role}."));
    internal void Verify(int index, string? hash)
    {
        if (References[index].Sha256 is { } expected && !string.Equals(hash,expected,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A reference has changed. Check the approved profile version before rendering.");
    }
}

internal static class CreativeProfiles
{
    internal static CreativeDirection Apply(string json, Guid project,
        string brief, MediaProduction? production)
    {
        if (production != null && (production.Exports == null || production.Exports.Any(e=>e==null)))
            throw new ArgumentException("Specify a valid list of exports.");
        if (string.IsNullOrWhiteSpace(json)) json="{}";
        Dictionary<string,BrandKit>? profiles;
        try
        {
            profiles=JsonSerializer.Deserialize<Dictionary<string,BrandKit>>(json,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException) { throw new ArgumentException("Ask the owner to correct the creative profile JSON."); }
        if (profiles == null || profiles.Values.Any(x=>x==null)) throw new ArgumentException("The creative profile is empty.");
        var keys = new List<string> { "enterprise","company" };
        var guidance=new List<string>();
        var presets=new Dictionary<string,MediaExport[]>(StringComparer.OrdinalIgnoreCase);
        var profile=Regex.Match(brief,@"(?i)\bprofile\s*:\s*([a-z0-9_-]+)");
        if (profile.Success)
        {
            var mode=profile.Groups[1].Value.ToLowerInvariant();
            switch (mode)
            {
                case "marketing":
                    guidance.Add("Show one clear product benefit. Keep the subject inside the central square with generous safe margins for text and multiple crops.");
                    presets["social-pack"]=[new(1080,1080),new(1080,1350),new(1080,1920)];
                    break;
                case "youtube":
                    guidance.Add("Use a bold silhouette, strong tonal separation and a simple background readable as a small thumbnail. Leave clean space for the headline.");
                    presets["thumbnail"]=[new(1280,720)];
                    break;
                case "game":
                    guidance.Add("Design original game artwork. Use a consistent camera, clear silhouette, legible small-scale shapes and even padding. Avoid baked-in interfaces.");
                    presets["icon-pack"]=[new(1024,1024),new(512,512),new(256,256)];
                    break;
                case "real-estate":
                    guidance.Add("Preserve the existing structure, views and room proportions. Keep verticals straight and lighting natural. Only stage removable furnishings.");
                    presets["listing"]=[new(1600,1200,"contain")];
                    break;
                default: throw new ArgumentException("Choose profile:marketing, profile:youtube, profile:game or profile:real-estate.");
            }
            keys.Add("profile:"+mode);
        }
        if (project!=Guid.Empty) keys.Add($"project:{project:D}");
        foreach (var level in new[]{"product","campaign"})
        {
            var m=Regex.Match(brief,@"\b"+level+@"\s*:\s*([a-zA-Z0-9_-]+)",RegexOptions.IgnoreCase);
            if (m.Success) keys.Add($"{level}:{m.Groups[1].Value.ToLowerInvariant()}");
        }
        foreach (Match character in Regex.Matches(brief,@"(?i)\bcharacter\s*:\s*([a-z0-9_-]+)"))
        {
            var name=character.Groups[1].Value.ToLowerInvariant();
            var key="character:"+name;
            if (!profiles.TryGetValue(key,out var entry) || string.IsNullOrWhiteSpace(entry.Guidance))
                throw new ArgumentException("Choose a configured character or describe the subject.");
            if (!keys.Contains(key)) keys.Add(key);
        }
        foreach (Match visual in Regex.Matches(brief,@"(?i)\bvisual\s*:\s*([a-z0-9_-]+)"))
        {
            var key="visual:"+visual.Groups[1].Value.ToLowerInvariant();
            if (!profiles.ContainsKey(key)) throw new ArgumentException("Choose a configured visual profile.");
            if (!keys.Contains(key)) keys.Add(key);
        }
        var references = new List<VisualReference>();
        string? font=null,color=null,watermark=null;
        foreach (var key in keys)
        {
            if (!profiles.TryGetValue(key,out var kit)) continue;
            if (kit.References != null || key.StartsWith("visual:",StringComparison.Ordinal))
            {
                if (kit.Revision < 1 || kit.References is not { Length: >=1 and <=4 } ||
                    !(key.StartsWith("visual:") || key.StartsWith("character:") || key.StartsWith("product:")))
                    throw new ArgumentException("Use one to four named images and a positive revision in a visual, character or product profile.");
                foreach (var reference in kit.References)
                {
                    if (reference == null || string.IsNullOrWhiteSpace(reference.Name) || reference.Name.Length>128 ||
                        reference.Name.Any(char.IsControl) || reference.Name.Trim()!=reference.Name ||
                        reference.Role is not ("identity" or "outfit" or "product" or "environment" or "style" or "composition" or "lighting" or "pose" or "depth") ||
                        reference.Sha256 != null && !Regex.IsMatch(reference.Sha256,@"\A[0-9A-Fa-f]{64}\z"))
                        throw new ArgumentException("Check the visual profile's reference names, roles and optional SHA-256 hashes.");
                    if (references.Count>=4 || references.Any(r => string.Equals(r.Name,reference.Name,StringComparison.OrdinalIgnoreCase)))
                        throw new ArgumentException("Choose up to four distinct visual references across all selected profiles.");
                    references.Add(reference);
                }
                guidance.Add($"Visual profile {key} revision {kit.Revision}. Preserve the selected reference features across scenes.");
            }
            if (!string.IsNullOrWhiteSpace(kit.Guidance)) guidance.Add(kit.Guidance);
            if (kit.Palette is { } palette)
            {
                if (palette.Length is 0 or >8 || palette.Any(c=>c==null || !Regex.IsMatch(c,@"\A#?[0-9a-fA-F]{6}\z")))
                    throw new ArgumentException("Use one to eight six-digit hex colors in each creative profile palette.");
                guidance.Add("Palette "+string.Join(", ",palette.Select(c=>"#"+c.TrimStart('#')))+".");
            }
            if (kit.Exclusions is { } exclusions)
            {
                if (exclusions.Length>12 || exclusions.Any(s=>string.IsNullOrWhiteSpace(s) || s.Length>80))
                    throw new ArgumentException("Use up to twelve short exclusions in each creative profile.");
                if (exclusions.Length>0) guidance.Add("Avoid "+string.Join(", ",exclusions)+".");
            }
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
            if (profile.Success && production?.Exports is [var original])
            {
                if (Regex.IsMatch(brief,@"(?i)\b\d+\s*(?:x|\u00d7|by)\s*\d+\b") && original.Width!=null && (exports.Length!=1 || exports[0].Width!=original.Width || exports[0].Height!=original.Height))
                    throw new ArgumentException("Choose either a preset or an explicit export size.");
                if (exports.All(e=>e==new MediaExport(e.Width,e.Height,e.Fit)))
                    exports=exports.Select(e=>original with { Width=e.Width,Height=e.Height,Fit=e.Fit }).ToArray();
            }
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
        return new(string.Join(" ",guidance),production,references.ToArray());
    }
}
