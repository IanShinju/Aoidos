using System.Text.Json;

namespace Aoidos.Core.Services;

/// <summary>
/// A JSON answer of a service. To read JSON, .NET borrows buffers of up to several MB, and the thread that used them keeps them
/// for later: the Home feed alone would hold about 10 MB. So large answers are read in a thread of their own, which takes them along.
/// </summary>
internal sealed record JsonResponse(JsonElement RootElement)
{
    private const int LargeBytes = 100_000;

    public static async Task<JsonResponse> ReadAsync(HttpContent content, CancellationToken ct)
    {
        var bytes = await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return new JsonResponse(bytes.Length < LargeBytes
            ? Parse(bytes)
            : await Task.Factory.StartNew(() => Parse(bytes), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false));
    }

    private static JsonElement Parse(byte[] utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json);
        return JsonElement.ParseValue(ref reader);
    }
}
