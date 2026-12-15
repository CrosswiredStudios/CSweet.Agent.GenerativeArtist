using CSweet.WorkManagement.Contracts;
using System.Text.Json;

namespace CSweet.Agent.GenerativeArtist.ComfyUI;

public sealed partial class GenerativeArtistAgent
{
    internal static string Estimate(MediaProviderSummary provider, Guid? operation, MediaProduction? plan, out bool exceeds)
    {
        exceeds = false;
        if (plan?.Local == true) return "Local transform. No provider render or render charge.";
        int count = plan?.Shots?.Count ?? plan?.Variants ?? 1;
        var schema = provider.ConfigurationSchemas;
        var info = schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("media.production.v1",out var production) &&
            production.ValueKind == JsonValueKind.Object && production.TryGetProperty("renderEstimates",out var estimates) &&
            estimates.ValueKind == JsonValueKind.Array ? estimates.EnumerateArray().FirstOrDefault(x =>
                x.ValueKind == JsonValueKind.Object && x.TryGetProperty("id",out var id) && id.ValueKind == JsonValueKind.String &&
                id.TryGetGuid(out var parsed) && parsed == operation) : default;
        decimal? Read(string key) => info.ValueKind == JsonValueKind.Object && info.TryGetProperty(key,out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var n) && n is >= 0 and <= 1000000 ? n : null;
        if (Read("maxRenders") is decimal limit && count > limit)
        {
            exceeds = true;
            return $"This operation allows up to {limit} renders. Reduce the number of shots or variations.";
        }
        var units = count == 1 ? "One render." : $"{count} renders.";
        var price = Read("usdPerRender") is decimal rate ? FormattableString.Invariant($" Estimated render charge USD {rate*count:0.00####}.")
            : " Render price unavailable.";
        var duration = Read("secondsPerRender") is decimal seconds && seconds > 0
            ? $" Estimated render time {seconds*count} s before queueing."
            : Read("observedJobSeconds") is decimal typical && typical>0
                ? $" Recent median for this workflow was {typical} s per job including queue time."
                : " Render time unavailable.";
        return units + price + duration;
    }
}
