using System.Text.RegularExpressions;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

public sealed partial class GenerativeArtistAgent
{
    // A single still conditions every frame in H3. Allow more travel for dynamic shots.
    // Strength supplied by the caller always wins over a preset.
    private static double GuideStrength(string kind, string? motion) => (kind, motion) switch
    {
        ("pose-contact", null) => 1.25,
        ("pose", "dynamic") => .75,
        ("pose-contact", "balanced") => .75,
        ("pose", "balanced") => .85,
        (_, "dynamic") => .60,
        (_, "balanced") => .65,
        _ => 1
    };

    private static readonly Regex MotionOption = new(@"\bmotion\s*[:=]\s*([^\s;]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string? RequestedMotion(string brief)
    {
        var options = MotionOption.Matches(brief);
        if (options.Count == 0) return null;
        var value = options[0].Groups[1].Value.TrimEnd('.', ',').ToLowerInvariant();
        if (options.Count != 1 || !KnownMotion(value))
            throw new ArgumentException("Choose one video motion setting, motion:subtle, motion:balanced or motion:dynamic.");
        return value;
    }

    private static bool KnownMotion(string value) => value is "subtle" or "balanced" or "dynamic";

    private static PromptDraft DirectMotion(PromptDraft draft, string motion)
    {
        var movement = motion switch
        {
            "subtle" => "Make only the requested movements small and gradual. Hold the framing steady unless a camera move is requested.",
            "dynamic" => "Continuous shot with strong visible motion from first frame to last. Show the requested movement traveling a clear distance through the frame, with natural acceleration and follow-through. Keep stationary subjects stable.",
            "balanced" => "One continuous shot. Show the requested motion visibly progressing from beginning to end with smooth movement and natural follow-through. Keep stationary subjects stable.",
            _ => throw new ArgumentException("Choose subtle, balanced or dynamic motion.")
        };
        var scene = MotionOption.Replace(draft.Prompt, "").Trim();
        if (scene.Length == 0 || movement.Length + 1 + scene.Length > PromptWriter.MaximumPromptCharacters)
            throw new ArgumentException("Supply a shorter video scene and describe what should move.");
        return draft with { Prompt = movement + " " + scene };
    }

    // A text-only intake can invent actions or reverse a stance. Ground the prompt in
    // the user's brief and let the guide supply the actual geometry.
    private static PromptDraft ControlDirection(SpatialControl control, string brief, string? motion)
    {
        var free = motion is "dynamic" or "balanced";
        var instruction = control.Kind switch
        {
            "pose" when free => "Start in the guide's exact stance with matching joint angles, hand and foot placement and orientation. Maintain natural anatomy and object contact during movement.",
            "pose" => "Match the guide's body silhouette, joint angles, hand and foot placement and left-right orientation. Keep each limb anatomically connected and distinct. Keep props single and solid with natural contact at the hands.",
            "depth" => "Keep the guide's spatial depth, subject distances and foreground and background layers.",
            _ when free => "Use the guide's outlines and framing as the starting composition.",
            _ => "Follow the guide's outlines, framing and relative placement of subjects."
        };
        var scene = Regex.Replace(MotionOption.Replace(brief, " "),
            @"(?i)\b(?:control(?:net)?|strength|character|visual|profile|campaign|product|preset)\s*[:=]\s*[\w.-]+|\bseed[ #:=]+\d+|<(?:Picture|Video|Audio) \d+>", " ").Trim();
        if (scene.Length == 0 || instruction.Length + 1 + scene.Length > PromptWriter.MaximumPromptCharacters)
            throw new ArgumentException("Provide a short scene description alongside the guide.");
        return new($"{instruction} {scene}", null);
    }
}
