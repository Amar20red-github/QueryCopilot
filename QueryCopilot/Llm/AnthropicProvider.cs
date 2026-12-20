using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QueryCopilot.Models;

namespace QueryCopilot.Llm
{
    /// <summary>
    /// Calls the Anthropic Messages API (/v1/messages).
    /// </summary>
    public sealed class AnthropicProvider : ILlmProvider
    {
        private const string AnthropicVersion = "2023-06-01";

        private readonly Uri _endpoint;
        private readonly string _apiKey;
        private readonly string _model;
        private readonly int _maxTokens;

        public AnthropicProvider(string baseUrl, string apiKey, string model, int maxTokens = 2048)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new LlmException("Anthropic requires an API key. Please enter your API key in Settings.");
            }

            if (string.IsNullOrWhiteSpace(model))
            {
                throw new LlmException("Model ID is required. Please enter a model name in Settings.");
            }

            _endpoint = LlmHttpHelper.BuildEndpointUri(baseUrl, trimmed =>
                trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                    ? trimmed + "/messages"
                    : trimmed + "/v1/messages");

            _apiKey = apiKey.Trim();
            _model = model.Trim();
            _maxTokens = maxTokens > 0 ? maxTokens : 2048;
        }

        public async Task<string> CompleteAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct)
        {
            if (history == null || history.Count == 0)
            {
                throw new ArgumentException("At least one chat turn is required.", nameof(history));
            }

            var messages = new JArray();
            foreach (ChatTurn turn in history)
            {
                if (turn == null)
                {
                    continue;
                }

                messages.Add(new JObject
                {
                    ["role"] = string.IsNullOrWhiteSpace(turn.Role) ? "user" : turn.Role,
                    ["content"] = turn.Content ?? string.Empty
                });
            }

            var payload = new JObject
            {
                ["model"] = _model,
                ["max_tokens"] = _maxTokens,
                ["messages"] = messages
            };

            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                payload["system"] = systemPrompt;
            }

            string responseBody = await LlmHttpHelper.SendJsonWithRetryAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
                req.Headers.Add("x-api-key", _apiKey);
                req.Headers.Add("anthropic-version", AnthropicVersion);
                req.Content = LlmHttpHelper.CreateJsonContent(payload);
                return req;
            }, _apiKey, ct).ConfigureAwait(false);

            return ParseResponseText(responseBody);
        }

        private string ParseResponseText(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                throw new LlmException("Anthropic returned an empty response body.");
            }

            try
            {
                var root = JObject.Parse(responseBody);
                var contentBlocks = root["content"] as JArray;
                if (contentBlocks == null || contentBlocks.Count == 0)
                {
                    throw new LlmException("Anthropic response did not contain any content blocks.");
                }

                var sb = new StringBuilder();
                foreach (JToken block in contentBlocks)
                {
                    if (string.Equals(block["type"]?.ToString(), "text", StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append(block["text"]?.ToString());
                    }
                }

                string result = sb.ToString();
                if (string.IsNullOrWhiteSpace(result))
                {
                    throw new LlmException("Anthropic response did not contain any text blocks.");
                }

                return result;
            }
            catch (JsonException ex)
            {
                throw new LlmException("Failed to parse JSON response from Anthropic.", ex);
            }
        }
    }
}
