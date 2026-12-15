using System.Globalization;
using System.Text.RegularExpressions;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

/// <summary>Explicit measurements and references are taken only from the current instruction.</summary>
internal static class ExportPlanner
{
    private static readonly Dictionary<string,(int Width,int Height)> Presets = new()
    {
        ["youtube thumbnail"] = (1280,720), ["vertical short"] = (1080,1920), ["square social"] = (1080,1080),
        ["portrait social"] = (1080,1350), ["website hero"] = (1920,1080), ["desktop wallpaper"] = (3840,2160),
        ["application icon"] = (1024,1024), ["game texture"] = (2048,2048), ["presentation slide"] = (1920,1080),
        ["4k"] = (3840,2160), ["1080p"] = (1920,1080), ["720p"] = (1280,720)
    };

    internal static int Number(string text) => text switch
    {
        "one" => 1, "two" => 2, "three" => 3, "four" => 4, "five" => 5, "ten" => 10,
        _ => int.TryParse(text, out int n) ? n : 0
    };
    private static double Decimal(string text) => text is "one" or "two" or "three" or "four" or "five" or "ten"
        ? Number(text) : double.Parse(text, CultureInfo.InvariantCulture);

    internal static CreateArtRequest Build(string action, string prompt, string brief, Guid project, Guid? item,
        Guid[]? sources, bool sourceVideo, bool stabilize = false, bool preserveSourceSize = false)
    {
        var text = brief.ToLowerInvariant();
        string Find(string pattern, int group = 0) => Regex.Match(text,pattern,RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(200)).Groups[group].Value;
        bool Has(string pattern) => Find(pattern).Length > 0;
        int delay = 0;
        var scheduled = Regex.Match(text,@"\b(?:schedule(?: it| this)? (?:for )?in|start (?:it )?in|delay (?:by |for )?)\s*(\d{1,4})\s*(minutes?|hours?)\b");
        if (scheduled.Success)
        {
            delay = Number(scheduled.Groups[1].Value) * (scheduled.Groups[2].Value.StartsWith("hour") ? 60 : 1);
            if (delay is < 1 or > 1440) throw new ArgumentException("Schedule the start from one minute to 24 hours ahead.");
        }
        else if (Has(@"\b(schedule (?:it |this |for |in |at )|start (?:it )?in \d+|delay (?:by|for) )"))
            throw new ArgumentException("For a delayed start say 'start in 30 minutes' or 'start in 2 hours'.");
        bool local = action == "finish";
        var frame = Has(@"\blast frame\b") ? "last" : Has(@"\bfirst frame\b") ? "first" :
            Has(@"\b(best frame|thumbnail)\b") && sourceVideo ? "best" : Has(@"\b(extract|grab) (a )?frame\b") ? "first" : null;
        if (!local) frame=null;
        var format = Find(@"\b(png|jpe?g|webp|gif|mp4|webm)\b");
        if (format == "jpeg") format = "jpg";
        if (format.Length == 0 && Has(@"\b(under|below|less than)\b.*\d\s*kb\b") && !sourceVideo && local) format = "webp";
        var video = action is "video" or "animate" || local && (sourceVideo || format is "gif" or "mp4" or "webm") && frame == null;
        var combine = !local ? "single" : Has(@"\bcross[ -]?fade\b") ? "crossfade" :
            Has(@"\b(join|combine|stitch|concatenate)\b") ? "join" : Has(@"\b(grid|collage|contact sheet|side by side)\b") ? "grid" :
            sources?.Length == 2 && Has(@"\b(logo|watermark|overlay)\b") ? "overlay" : "single";
        var sizes = Regex.Matches(text, @"\b(\d+)\s*(?:x|\u00d7|by)\s*(\d+)\b")
            .Select(m => (Width:Number(m.Groups[1].Value), Height:Number(m.Groups[2].Value))).Distinct().ToList();
        if (sizes.Count == 0)
            sizes.AddRange(Presets.Where(p => Has(@"\b"+p.Key+@"\b")).Select(p => p.Value).Distinct());
        var ratio = Regex.Match(text, @"\b(\d{1,3}):(\d{1,3})\b");
        if (sizes.Count == 0 && ratio.Success)
        {
            var x = Number(ratio.Groups[1].Value);
            var y = Number(ratio.Groups[2].Value);
            if (x == 0 || y == 0) throw new ArgumentException("Use a positive aspect ratio.");
            int scale = Math.Max(1,1024/Math.Max(x,y));
            if (video && scale%2 != 0) scale--;
            sizes.Add((x*scale,y*scale));
        }
        if (sizes.Count == 0)
        {
            if (Has(@"\b(square)\b")) sizes.Add((1024,1024));
            else if (Has(@"\b(vertical|portrait)\b")) sizes.Add((576,1024));
            else if (Has(@"\b(widescreen|landscape format)\b")) sizes.Add((1024,576));
            else if (!local && !preserveSourceSize) sizes.Add(video ? (1024,576) : (1024,1024));
        }
        if (local && sizes.Count == 0 && Has(@"\b(upscale|resize|crop)\b") && !Has(@"crop rectangle|preset\s*:"))
            throw new ArgumentException("What pixel dimensions or aspect ratio do you want?");
        var seed = Find(@"\bseed[ #:=]+(\d+)",1);
        var variants = Find(@"\b(\d+|one|two|three|four|five|ten)\s+(?:different |more )?(variations?|versions?|concepts?|options?|images?|alternatives?)\b",1);
        if (sources is { Length: > 1 } && Has(@"\b(?:these|the|combine|blend|use|join)\s+(?:\d+|two|three|four)\s+images\b"))
            variants = Find(@"\b(\d+|one|two|three|four|five|ten)\s+(?:different |more )?(variations?|versions?|concepts?|options?|alternatives?)\b",1);
        var count = variants == "" || combine != "single" ? 1 : Number(variants);
        if (count is < 1 or > 4 || Math.Max(1,sizes.Count)*count > 4 || local && count > 1)
            throw new ArgumentException("Choose one to four total exports. For variations, ask for a new generation.");
        if (sizes.Any(s => s.Width is < 1 or > 8192 || s.Height is < 1 or > 8192 ||
            s.Width*s.Height > 16777216 || video && format != "gif" && (s.Width%2 != 0 || s.Height%2 != 0)))
            throw new ArgumentException("Choose dimensions up to 8192 per side and 16 megapixels. Video needs even dimensions.");
        var fps = Find(@"\b(\d+)\s*fps\b",1);
        var duration = Find(@"\b(\d+(?:\.\d+)?|one|two|three|four|five|ten)[ -]?(?:s|secs?|seconds?)\b",1);
        double? length = video && duration != "" ? Decimal(duration) : null;
        var from = Find(@"\b(?:from|start(?:ing)? at|at)\s+(\d+(?:\.\d+)?)\s*(?:s|seconds?)\b",1);
        double start = local && sourceVideo && from != "" ? Decimal(from) : 0;
        var range = Regex.Match(text,@"\b(?:seconds? |from )(\d+(?:\.\d+)?)\s*(?:s|seconds?)?\s*(?:through|to|-)\s*(\d+(?:\.\d+)?)\b");
        if (range.Success && sourceVideo) { start=Decimal(range.Groups[1].Value); length=Decimal(range.Groups[2].Value)-start; }
        if (length is <= 0 or > 120 || start > 3600 || fps != "" && Number(fps) is < 1 or > 60)
            throw new ArgumentException("Choose up to 120 seconds, a valid time range and 1 to 60 fps.");

        var speed = video ? Find(@"\b(\d+(?:\.\d+)?)x\s*(?:speed|faster|slower)?\b",1) : "";
        var max = Find(@"\b(?:below|under|less than|max)\s*(\d+)\s*kb\b",1);
        var size = Find(@"\b(?:font size |size )(\d+)\b",1);
        var title = Regex.Match(brief,"(?i)(?:text|words|caption|title|overlay|watermark|add)\\s+[\"\\u201c]([^\"\\u201d]+)[\"\\u201d]");
        var color = Find(@"#([a-f0-9]{6})\b",1);
        var rect = Regex.Match(text,@"\bcrop rectangle (\d+),(\d+),(\d+),(\d+)");
        int? Coord(int i) => rect.Success ? Number(rect.Groups[i].Value) : null;
        if (max != "" && Number(max) is < 1 or > 131072) throw new ArgumentException("Choose a limit up to 131072 KB.");
        stabilize = local && (stabilize || Has(@"\b(stabili[sz](?:e|ation|ing)|deshake|remove (?:the )?(?:camera )?shake)\b"));
        if (stabilize && (!sourceVideo || sources?.Length != 1 || frame != null || !video))
            throw new ArgumentException("Select a single video to stabilize.");
        var spec = new MediaExport(Stabilize:stabilize,
            Fit: Has(@"\b(pad|padding|fit|letterbox|without (?:cropping|cutting))\b") ? "contain" :
                Has(@"\bstretch to\b") ? "stretch" : "cover",
            Format: format.Length == 0 ? null : format, Seconds:length, Start:start, Fps:fps == "" ? null : Number(fps),
            Speed:speed != "" ? Decimal(speed) : Has(@"slow.*50%|half speed") ? .5 : Has("double speed") ? 2 : 1,
            Reverse:Has(@"\b(reverse|backwards)\b"), Mute:Has(@"\b(mute|silent|remove (the )?audio|without audio)\b"),
            Loop:Has(@"\bloop(?:ing)?\b"), Frame:frame, Rotate:Number(Find(@"rotate\s+(\d+)",1)),
            Flip:Has(@"flip.*vertical") ? "vertical" : Has(@"flip.*horizontal") ? "horizontal" : null,
            Background:Has("white background") ? "FFFFFF" : "000000", Text:title.Success ? title.Groups[1].Value : null,
            FontSize:size == "" ? 48 : Number(size), Color:color == "" ? "FFFFFF" : color,
            Position:Has("top.right|upper.right") ? "top-right" : Has("bottom.right") ? "bottom-right" :
                Has(@"\btop\b") ? "top" : Has(@"\bbottom\b") ? "bottom" : "center",
            MaxBytes:max == "" ? null : Number(max)*1024,
            AnchorX:Has("keep (the )?left|anchor left") ? 0 : Has("keep (the )?right|anchor right") ? 1 : .5,
            AnchorY:Has("keep (the )?top|anchor top") ? 0 : Has("keep (the )?bottom|anchor bottom") ? 1 : .5,
            Border:Number(Find(@"(\d+)(?:px| pixel) border",1)), Interpolate:Has("interpolat"),
            Fade:Has(@"\bfade (in|out)") ? .5 : 0, KeyColor:Has("green screen|green background transparent") ? "00FF00" : null,
            CropX:Coord(1),CropY:Coord(2),CropWidth:Coord(3),CropHeight:Coord(4));
        if (spec.Rotate is not (0 or 90 or 180 or 270)) throw new ArgumentException("Rotate by 90, 180 or 270 degrees.");
        if (spec.Speed is < .5 or > 2) throw new ArgumentException("Choose a speed between 0.5x and 2x.");
        if (spec.Loop && length == null) throw new ArgumentException("How long should the loop be?");
        if (local && spec == new MediaExport() && sizes.Count == 0 && combine == "single" && !Has(@"preset\s*:"))
            throw new ArgumentException("Please specify the exact crop, size, format or edit you want.");
        MediaExport[] exports = sizes.Count == 0 ? [spec] : sizes.Select(s => spec with { Width=s.Width, Height=s.Height }).ToArray();
        var (width,height) = sizes.FirstOrDefault();
        // Keep diffusion inside a modest working canvas. Deliver exact dimensions in the export step.
        var canvas = width == height ? (1024,1024) : width > height ? (1024,576) : (576,1024);
        if (video && width == height) canvas = (768,768);
        return new(project,prompt,video ? "video":"image",item,
            local || preserveSourceSize ? null : canvas.Item1 == canvas.Item2 ? "1:1" : canvas.Item1 > canvas.Item2 ? "16:9":"9:16",
            local || preserveSourceSize ? null : canvas.Item1,local || preserveSourceSize ? null : canvas.Item2,length,
            seed == "" ? null : Number(seed),sources,new(exports,local,combine,count,
                Has(@"\bdraft\b") ? "draft" : Has(@"\bproduction\b") ? "production" : "standard",
                Has(@"\blocal.only\b"),DelayMinutes:delay));
    }
}
