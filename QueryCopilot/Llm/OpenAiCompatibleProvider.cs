using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QueryCopilot.Models;

namespace QueryCopilot.Llm
{
    /// <summary>
    /// Calls an OpenAI-compatible Chat Completions endpoint (/chat/completions),
    /// supporting OpenAI as well as local endpoints such as Ollama or LM Studio.
    /// </summary>
    public sealed class OpenAiCompatibleProvider : ILlmProvider
    {
        private readonly Uri _endpoint;
        private readonly string _apiKey;
        private readonly string _model;
        private readonly int _maxTokens;

        public OpenAiCompatibleProvider(string baseUrl, string apiKey, string model, int maxTokens = 2048)
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                throw new LlmException("Model ID is required. Please enter a model name in Settings.");
            }

            _endpoint = LlmHttpHelper.BuildEndpointUri(baseUrl, trimmed => trimmed + "/chat/completions");
            _apiKey = apiKey?.Trim() ?? string.Empty;
            _model = model.Trim();
            _maxTokens = maxTokens > 0 ? maxTokens : 2048;
        }

        public async Task<string> CompleteAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct)
        {
            if ((history == null || history.Count == 0) && string.IsNullOrWhiteSpace(systemPrompt))
            {
                throw new ArgumentException("At least one chat turn or system prompt is required.", nameof(history));
            }

            var messages = new JArray();
            if (!string.IsNullOrWhiteSpace(systemPrompt))
            {
                messages.Add(new JObject
                {
                    ["role"] = "system",
                    ["content"] = systemPrompt
                });
            }

            if (history != null)
            {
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
            }

            var payload = new JObject
            {
                ["model"] = _model,
                ["max_completion_tokens"] = _maxTokens,
                ["messages"] = messages
            };

            string responseBody = await LlmHttpHelper.SendJsonWithRetryAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
                if (!string.IsNullOrWhiteSpace(_apiKey))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                }

                req.Content = LlmHttpHelper.CreateJsonContent(payload);
                return req;
            }, _apiKey, ct).ConfigureAwait(false);

            return ParseResponseText(responseBody);
        }

        private string ParseResponseText(string responseBody)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                throw new LlmException("The LLM endpoint returned an empty response body.");
            }

            try
            {
                var root = JObject.Parse(responseBody);
                var choices = root["choices"] as JArray;
                if (choices == null || choices.Count == 0)
                {
                    throw new LlmException("The LLM response did not contain any choices.");
                }

                string content = choices[0]?["message"]?["content"]?.ToString();
                if (string.IsNullOrWhiteSpace(content))
                {
                    throw new LlmException("The LLM response contained an empty message content.");
                }

                return content;
            }
            catch (JsonException ex)
            {
                throw new LlmException("Failed to parse JSON response from the OpenAI-compatible endpoint.", ex);
            }
        }
    }
}
