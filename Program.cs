/*
 Option	                Query Embedding	    Recipe Embedding	Pros	                Cons
🔵 Use OpenAI for both	OpenAI API	        OpenAI API	        Accurate & consistent	Token cost for every query
 */

using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace RecipeEmbeddingApp
{
    class Recipe
    {
        public long RecipeId { get; set; }
        public string RecipeName { get; set; }
        public string Description { get; set; }
        public byte[] Embedding { get; set; }
    }

    class EmbeddingData
    {
        public List<float> embedding { get; set; }
    }

    class EmbeddingResponse
    {
        public List<EmbeddingData> data { get; set; }
    }

    class CompletionResponse
    {
        public List<Choice> choices { get; set; }
    }

    class Choice
    {
        public Message message { get; set; }
    }

    class Message
    {
        public string content { get; set; }
    }

    class Program
    {
        private const string connectionString =
            "Data Source=SQL6032.site4now.net;Initial Catalog=db_aa7f0b_bodbdevelopment;" +
            "User ID=db_aa7f0b_bodbdevelopment_admin;Password=BOTS@150323!;" +
            "MultipleActiveResultSets=True;TrustServerCertificate=Yes";

        const string openAiKey = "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"; // Replace with your real key
        const string embeddingModel = "text-embedding-3-large";
        const string gptModel = "gpt-3.5-turbo-0125";
        static readonly HttpClient client = new HttpClient();

        static async Task Main()
        {
            Console.WriteLine("🚀 Starting Recipe Embedding App");

            var recipes = await LoadRecipesToProcess();

            foreach (var recipe in recipes)
            {
                try
                {
                    Console.WriteLine($"\n✨ {recipe.RecipeId}: {recipe.RecipeName}");

                    //recipe.Description = await GenerateDescription(recipe.RecipeName);
                    //Console.WriteLine($"📝 Desc: {recipe.Description}");

                    var embedding = await GenerateEmbeddingWithRetry(recipe.Description);
                    recipe.Embedding = FloatArrayToBytes(embedding.ToArray());

                    await UpdateRecipe(recipe);
                    Console.WriteLine($"✅ Updated ID {recipe.RecipeId}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"❌ Error ID {recipe.RecipeId}: {ex.Message}");
                }
            }

            Console.WriteLine("\n✅ All embeddings updated. Press any key to search...");
            Console.ReadKey();

           // await RunSearchLoop();
        }

        static async Task<List<Recipe>> LoadRecipesToProcess()
        {
            var recipes = new List<Recipe>();

            using var conn = new SqlConnection(connectionString);
            await conn.OpenAsync();
            using var cmd = new SqlCommand("SELECT TOP 100 RecipeId, RecipeName, Description FROM MstrRecipes WHERE Embedding IS NULL", conn);
            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                recipes.Add(new Recipe
                {
                    RecipeId = reader.GetInt64(0),
                    RecipeName = reader.GetString(1),
                    Description  = reader.GetString(2),
                });
            }

            return recipes;
        }

        static async Task RunSearchLoop()
        {
            while (true)
            {
                Console.Write("\n🔍 Enter search phrase (or blank to exit): ");
                var input = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(input)) break;

                var inputEmbedding = await GenerateEmbeddingWithRetry(input);
                var recipes = await LoadRecipesWithEmbeddings();

                var results = recipes
                    .Select(r => (Recipe: r, Score: CosineSimilarity(inputEmbedding, BytesToFloatArray(r.Embedding))))
                    .OrderByDescending(r => r.Score)
                    .Take(10)
                    .ToList();

                foreach (var r in results)
                {
                    Console.WriteLine($"➡️  {r.Recipe.RecipeName} [{r.Score:F3}]\n    {r.Recipe.Description}");
                }
            }
        }

        static async Task<List<Recipe>> LoadRecipesWithEmbeddings()
        {
            var recipes = new List<Recipe>();

            using var conn = new SqlConnection(connectionString);
            await conn.OpenAsync();
            using var cmd = new SqlCommand("SELECT RecipeId, RecipeName, Description, Embedding FROM MstrRecipes WHERE Embedding IS NOT NULL", conn);
            using var reader = await cmd.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                recipes.Add(new Recipe
                {
                    RecipeId = reader.GetInt64(0),
                    RecipeName = reader.GetString(1),
                    Description = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    Embedding = (byte[])reader["Embedding"]
                });
            }

            return recipes;
        }

        static async Task UpdateRecipe(Recipe recipe)
        {
            using var conn = new SqlConnection(connectionString);
            await conn.OpenAsync();

            using var cmd = new SqlCommand("UPDATE MstrRecipes SET Description = @desc, Embedding = @embed WHERE RecipeId = @id", conn);
            cmd.Parameters.Add("@desc", SqlDbType.NVarChar).Value = recipe.Description;
            cmd.Parameters.Add("@embed", SqlDbType.VarBinary).Value = recipe.Embedding;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = recipe.RecipeId;

            await cmd.ExecuteNonQueryAsync();
        }

        static async Task<string> GenerateDescription(string title)
        {
            var payload = new
            {
                model = gptModel,
                messages = new[]
                {
                    new { role = "system", content = "You are a helpful assistant that writes food descriptions." },
                    new { role = "user", content = $"Describe the dish: {title}" }
                }
            };

            var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", openAiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            var parsed = JsonSerializer.Deserialize<CompletionResponse>(json);
            return parsed.choices[0].message.content.Trim();
        }

        static async Task<List<float>> GenerateEmbeddingWithRetry(string text)
        {
            int[] delays = { 2, 4, 8, 16, 32 };
            for (int attempt = 0; attempt <= delays.Length; attempt++)
            {
                try
                {
                    return await GenerateEmbedding(text);
                }
                catch (HttpRequestException ex) when (ex.Message.Contains("429"))
                {
                    if (attempt == delays.Length)
                        throw new Exception("Rate limit reached. Max retries exceeded.");

                    Console.WriteLine($"⚠️  429 received, backing off {delays[attempt]}s...");
                    await Task.Delay(delays[attempt] * 1000);
                }
            }

            throw new Exception("Unexpected retry failure.");
        }

        static async Task<List<float>> GenerateEmbedding(string text)
        {
            var payload = new
            {
                input = text,
                model = embeddingModel,
                encoding_format = "float"
            };

            var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/embeddings");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", openAiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            var parsed = JsonSerializer.Deserialize<EmbeddingResponse>(json);
            return parsed.data[0].embedding;
        }

        static byte[] FloatArrayToBytes(float[] floats)
        {
            var bytes = new byte[floats.Length * 4];
            Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        static float[] BytesToFloatArray(byte[] bytes)
        {
            var floats = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
            return floats;
        }

        static float CosineSimilarity(IList<float> v1, IList<float> v2)
        {
            if (v1.Count != v2.Count) throw new ArgumentException("Vector size mismatch");

            float dot = 0, mag1 = 0, mag2 = 0;
            for (int i = 0; i < v1.Count; i++)
            {
                dot += v1[i] * v2[i];
                mag1 += v1[i] * v1[i];
                mag2 += v2[i] * v2[i];
            }

            return dot / ((float)Math.Sqrt(mag1) * (float)Math.Sqrt(mag2) + 1e-8f);
        }
    }
}
