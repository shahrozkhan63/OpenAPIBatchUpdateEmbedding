/*
🟡 Proposed Hybrid Option:
Step Approach
Recipe description generation	✅ Use OpenAI (e.g., GPT-4 or GPT-3.5) to write high-quality recipe descriptions
Embedding & Search	✅ Use AllMiniLmL6V2Sharp (MiniLM) to embed both recipes and user queries locally
*/
// Program.cs  (dotnet run)
using System.Buffers.Binary;
using System.Data;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AllMiniLmL6V2Sharp;
using Microsoft.Data.SqlClient;

internal class Program1
{
    // ──────────────────────────────────────────────────────────────────────
    // 🔑  Configuration – change only these four constants
    // ──────────────────────────────────────────────────────────────────────
    private const string ConnectionString =
        "Data Source=SQL6032.site4now.net;Initial Catalog=db_aa7f0b_bodbdevelopment;" +
        "User ID=db_aa7f0b_bodbdevelopment_admin;Password=BOTS@150323!;" +
        "MultipleActiveResultSets=True;TrustServerCertificate=Yes";

    private const string OpenAiModel = "gpt-3.5-turbo-0125";
    private const int OpenAiReqsPerMinute = 3;          // ⛔ current rate-limit
    private const int MaxRetries = 4;          // exponential-backoff tries

    // Set an ENV var called OPENAI_API_KEY in production!
    private const string DevApiKey =
        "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";

    // Where the ONNX + vocab live in the output folder
    private static readonly string ModelPath =
        Path.Combine(AppContext.BaseDirectory, "model", "model.onnx");

    // ──────────────────────────────────────────────────────────────────────
    private static readonly HttpClient Http = new();
    private static readonly TimeSpan MinDelay = TimeSpan.FromMinutes(1.0 / OpenAiReqsPerMinute);
    private static DateTime _nextOpenAiSlot = DateTime.MinValue;

    private static async Task Main0()
    {
        var apiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? DevApiKey;
        Console.WriteLine("🔄 Loading MiniLM model …");

        if (!File.Exists(ModelPath))
            throw new FileNotFoundException($"Could not locate {ModelPath}");

        using var embedder = new AllMiniLmL6V2Embedder(ModelPath);
        int updated = await EnrichMissingEmbeddingsAsync(embedder, apiKey);
        Console.WriteLine($"\n✅ Finished. Total recipes updated: {updated}");
    }

    // ──────────────────────────────────────────────────────────────────────
    private static async Task<int> EnrichMissingEmbeddingsAsync(
        AllMiniLmL6V2Embedder embedder, string apiKey)
    {
        const string selectSql =
            @"SELECT TOP 1 RecipeId, RecipeName
              FROM   MstrRecipes
              WHERE  EmbeddingMiniLm IS NULL";

        const string updateSql =
            @"UPDATE MstrRecipes
              SET    EmbeddingMiniLm = @EmbeddingMiniLm
              WHERE  RecipeId  = @RecipeId";

        await using var conn = new SqlConnection(ConnectionString);
        await conn.OpenAsync();

        // gather recipes first
        var recipes = new List<(long Id, string Name)>();
        await using (var cmd = new SqlCommand(selectSql, conn))
        await using (var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess))
            while (await reader.ReadAsync())
                recipes.Add((reader.GetInt64(0), reader.GetString(1)));

        Console.WriteLine($"📋 Found {recipes.Count} recipes needing embeddings.\n");

        // prep update
        await using var cmdUpdate = new SqlCommand(updateSql, conn);
        cmdUpdate.Parameters.Add("@EmbeddingMiniLm", SqlDbType.VarBinary, -1);
        cmdUpdate.Parameters.Add("@RecipeId", SqlDbType.BigInt);

        int counter = 0;
        foreach (var (id, name) in recipes)
        {
            try
            {
                string desc = await GenerateRecipeDescriptionAsync(name, apiKey);
                string fullText = $"{name}. {desc}";
                byte[] vecBytes = FloatArrayToBytes(embedder.GenerateEmbedding(fullText).ToArray());

                cmdUpdate.Parameters["@EmbeddingMiniLm"].Value = vecBytes;
                cmdUpdate.Parameters["@RecipeId"].Value = id;
                await cmdUpdate.ExecuteNonQueryAsync();

                counter++;
                Console.WriteLine($"✅ [{counter}/{recipes.Count}] {name}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"⚠️  Error for ID {id} ({name}): {ex.Message}");
            }
        }
        return counter;
    }

    // ──────────────────────────────────────────────────────────────────────
    private static async Task<string> GenerateRecipeDescriptionAsync(
        string recipeName, string apiKey)
    {
        // wait for our turn ↴
        var delay = _nextOpenAiSlot - DateTime.UtcNow;
        if (delay > TimeSpan.Zero) await Task.Delay(delay);

        // build request
        var requestBody = new
        {
            model = OpenAiModel,
            messages = new[]
            {
                new { role = "system", content = "You are a helpful chef assistant." },
                new
                {
                    role    = "user",
                    content = $"Write a short, 1-sentence description for a recipe called '{recipeName}'. " +
                              "Mention cuisine and a key ingredient."
                }
            },
            temperature = 0.7,
            max_tokens = 60
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(requestBody);

        // send with retries
        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            using var response = await Http.SendAsync(request.Clone());
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
            {
                response.EnsureSuccessStatusCode();
                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                string? content = doc.RootElement
                                     .GetProperty("choices")[0]
                                     .GetProperty("message")
                                     .GetProperty("content")
                                     .GetString();
                // book next slot
                _nextOpenAiSlot = DateTime.UtcNow + MinDelay;
                return content?.Trim() ?? "";
            }

            // 429 – exponential back-off
            int backoff = (int)Math.Pow(2, attempt + 1) * 1_000; // ms
            Console.WriteLine($"↻ 429 received, backing off {backoff / 1000}s …");
            await Task.Delay(backoff);
        }

        throw new HttpRequestException("OpenAI 429 Too Many Requests (after retries)");
    }

    // ──────────────────────────────────────────────────────────────────────
    private static byte[] FloatArrayToBytes(float[] floats)
    {
        byte[] bytes = new byte[floats.Length * sizeof(float)];
        Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}

// Extension to clone HttpRequestMessage for retries
internal static class HttpRequestMessageExtensions
{
    internal static HttpRequestMessage Clone(this HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri!)
        {
            Content = original.Content,
            Version = original.Version
        };
        foreach (var (key, value) in original.Headers)
            clone.Headers.TryAddWithoutValidation(key, value);

        foreach (var (key, value) in original.Options)
            clone.Options.TryAdd(key, value);

        return clone;
    }
}
