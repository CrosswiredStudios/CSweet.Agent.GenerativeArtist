using CSweet.Agent.SDK;
using CSweet.WorkManagement.Contracts;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

public sealed record ProductPhotoRequest(Guid WorkstreamId, Guid SourceAssetId, ProductPhotoBrief Photo);

public sealed partial class GenerativeArtistAgent
{
    private Task<AgentWorkResult> ProductAsync(AgentCapabilityRequest work, ProductPhotoRequest? request,
        AgentRuntimeContext context, CancellationToken ct, MediaJobOrigin? origin = null, string? key = null)
    {
        if (request?.Photo == null || request.SourceAssetId == Guid.Empty)
            return Task.FromResult(AgentWorkResult.Failure("Choose a product photo and one or more placements."));
        var photo = request.Photo;
        photo.Validate();
        var original = photo.Treatment == "original";
        var exports = photo.Layouts.Select(l => new MediaExport(l.Width, l.Height, l.Fit, "png",
            Background:"FFFFFF", AnchorX:l.X / 100d, AnchorY:l.Y / 100d)
        {
            TitleBand = l.Headline.Length + l.CallToAction.Length == 0 ? null :
                new(l.Headline,l.CallToAction,l.Color,l.Top)
        }).ToArray();
        var plan = new MediaProduction(exports, Local:original, LocalOnly:true, ImageTool:original ? null : "reference");
        // Frame the scene for the first photo window, excluding the copy band.
        // Round the shorter edge to a multiple of 32 for the local image workflow.
        var first = photo.Layouts[0];
        var window = first.Height - (exports[0].TitleBand == null ? 0 : Math.Min(first.Width,first.Height)/8*2);
        int Edge(int pixels) => (int)Math.Round(32d*pixels/Math.Max(first.Width,window))*32;
        var (width,height) = (Edge(first.Width),Edge(window));
        // Deliberately keep user text out of the free-form control and preset parsers.
        var prompt = original ? "Fit the supplied photograph locally without redrawing it." :
            $"Photograph the single product in the reference. Preserve its geometry, markings, packaging and color. " +
            $"Frame the complete product with space on every side, centered in the middle two thirds of the image. No additional text, buttons or logos. " +
            $"Scene: {photo.Scene} Product details: {photo.Preserve} Art direction: {photo.Style}";
        return CreateAsync(work, new(request.WorkstreamId,"Product photography","image",
            Width:original ? null : width, Height:original ? null : height, SourceAssetIds:[request.SourceAssetId],
            Production:plan),context,ct,origin,key,new(prompt,null));
    }
}
