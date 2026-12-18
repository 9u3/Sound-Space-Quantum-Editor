using New_SSQE.NewMaps.Parsing;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace New_SSQE.Services
{
    // Rhythia's official star rating, fetched from its getRawStarRating API on request.
    // Only runs when the user asks for it, since it sends the map's notes to Rhythia.
    internal static class StarRating
    {
        private const string Endpoint = "https://development.rhythia.com/api/getRawStarRating";
        // The endpoint sits behind Cloudflare, which rejects non-browser user agents
        private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:127.0) Gecko/20100101 Firefox/127.0";

        private static readonly HttpClient client = new()
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        internal record Result(string RawMap, float? Rating, string? Error);

        private static Result? latest;
        private static Task? pending;
        private static int version;

        public static Result? Latest => Volatile.Read(ref latest);
        public static bool Fetching => pending is { IsCompleted: false };
        // Changes whenever a fetch starts or finishes, so the UI knows to refresh
        public static int Version => Volatile.Read(ref version);

        // Rhythia RP at 100% accuracy and 1x speed: ((sr * 100) / 2)^2 / 1000 * 2
        public static float MaxRP(float rating) => 5f * rating * rating;

        // The raw "id,x|y|ms,..." map string the API expects, with a placeholder ID like the official client
        public static string CurrentRawMap()
        {
            string data = TXT.CopyLegacy(true);
            int comma = data.IndexOf(',');

            return comma < 0 ? "" : "0" + data[comma..];
        }

        public static void Fetch()
        {
            if (Fetching)
                return;

            string raw = CurrentRawMap();

            if (raw == "")
            {
                Volatile.Write(ref latest, new Result(raw, null, "map has no notes"));
                Interlocked.Increment(ref version);
                return;
            }

            pending = Task.Run(async () =>
            {
                Result result;

                try
                {
                    float? rating = await Request(raw);
                    result = new(raw, rating, rating == null ? "no rating in response" : null);
                }
                catch (Exception ex)
                {
                    Logging.Log("Failed to fetch star rating", LogSeverity.WARN, ex);
                    result = new(raw, null, ex is TaskCanceledException ? "timed out" : "request failed");
                }

                Volatile.Write(ref latest, result);
                Interlocked.Increment(ref version);
            });

            Interlocked.Increment(ref version);
        }

        private static async Task<float?> Request(string raw)
        {
            string body = JsonSerializer.Serialize(new Dictionary<string, string> { ["rawMap"] = raw, ["session"] = "" });

            using HttpRequestMessage request = new(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();

            using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

            if (json.RootElement.TryGetProperty("beatmap", out JsonElement beatmap)
                && beatmap.TryGetProperty("starRating", out JsonElement rating)
                && rating.ValueKind == JsonValueKind.Number)
                return rating.GetSingle();

            return null;
        }
    }
}
