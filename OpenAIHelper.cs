using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace OpenAPIBatchUpdate
{
    public sealed class OpenAIHelper : IDisposable
    {
        private readonly HttpClient _http = new();
        private readonly string _apiKey;

        private const string ChatModel = "gpt-3.5-turbo-0125";   // 3 RPM
        private const string EmbeddingModel = "text-embedding-3-small"; // 350 RPM
        private const int MaxRetries = 5;

        public OpenAIHelper(string apiKey)
        {
            _apiKey = apiKey;
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        // GPT: generate one‑sentence description
        public async Task<string> GenerateDescriptionAsync(string recipeName)
        {
            var body = new
            {
                model = ChatModel,
                messages = new[]
                {
                new { role = "system", content = "You are a helpful chef assistant." },
                new { role = "user",   content = $"Write one short sentence describing a recipe called '{recipeName}'. Mention cuisine and a key ingredient." }
            },
                temperature = 0.7,
                max_tokens = 60
            };

            string url = "https://api.openai.com/v1/chat/completions";
            return await SendWithRetryAsync(url, body, doc =>
            {
                return doc.RootElement
                          .GetProperty("choices")[0]
                          .GetProperty("message")
                          .GetProperty("content")
                          .GetString()!.Trim();
            });
        }

        // Embeddings: create 1536‑d vector
        public async Task<float[]> CreateEmbeddingAsync(string text)
        {
            var body = new { model = EmbeddingModel, input = text };
            string url = "https://api.openai.com/v1/embeddings";
            return await SendWithRetryAsync(url, body, doc =>
            {
                var arr = doc.RootElement.GetProperty("data")[0].GetProperty("embedding");
                float[] vec = new float[arr.GetArrayLength()];
                int i = 0;
                foreach (var v in arr.EnumerateArray()) vec[i++] = v.GetSingle();
                return vec;
            });
        }

        // generic sender with 429 handling
        private async Task<T> SendWithRetryAsync<T>(string url, object body, Func<JsonDocument, T> extractor)
        {
            int backoff = 2; // seconds
            for (int attempt = 0; attempt <= MaxRetries; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
                using var resp = await _http.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync());
                    return extractor(doc);
                }

                if (resp.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxRetries)
                {
                    Console.WriteLine($"⚠️  429 received, backing off {backoff}s …");
                    await Task.Delay(TimeSpan.FromSeconds(backoff));
                    backoff *= 2; // exponential
                    continue;
                }

                string err = await resp.Content.ReadAsStringAsync();
                throw new HttpRequestException($"OpenAI error ({resp.StatusCode}): {err}");
            }

            throw new HttpRequestException("Exceeded retry attempts.");
        }

        public void Dispose() => _http.Dispose();
    }
}
