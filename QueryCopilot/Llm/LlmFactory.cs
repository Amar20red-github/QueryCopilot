using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QueryCopilot.Infrastructure;

namespace QueryCopilot.Llm
{
    /// <summary>
    /// Creates configured <see cref="ILlmProvider"/> instances from persisted <see cref="AiSettings"/>.
    /// </summary>
    public static class LlmFactory
    {
        public static ILlmProvider Create(AiSettings settings)
        {
            if (settings == null)
            {
                throw new LlmException("LLM settings are not configured. Open Settings to configure a provider.");
            }

            if (string.IsNullOrWhiteSpace(settings.Model))
            {
                throw new LlmException("Model ID is not configured. Open Settings and enter a model name.");
            }

            string baseUrl = string.IsNullOrWhiteSpace(settings.BaseUrl)
                ? AiSettings.GetDefaultBaseUrl(settings.Provider)
                : settings.BaseUrl.Trim();

            string apiKey;
            try
            {
                apiKey = SecretProtector.Unprotect(settings.ProtectedApiKey);
            }
            catch (InvalidOperationException ex)
            {
                throw new LlmException(ex.Message, ex);
            }

            int maxTokens = settings.MaxTokens > 0 ? settings.MaxTokens : 2048;

            if (string.Equals(settings.Provider, AiSettings.ProviderAnthropic, StringComparison.OrdinalIgnoreCase))
            {
                return new AnthropicProvider(baseUrl, apiKey, settings.Model.Trim(), maxTokens);
            }

            if (string.Equals(settings.Provider, AiSettings.ProviderOpenAiCompatible, StringComparison.OrdinalIgnoreCase))
            {
                return new OpenAiCompatibleProvider(baseUrl, apiKey, settings.Model.Trim(), maxTokens);
            }

            throw new LlmException($"Unsupported LLM provider '{settings.Provider}'. Choose Anthropic or OpenAICompatible in Settings.");
        }
    }

    internal static class LlmHttpHelper
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(120);
        private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

        private static readonly HttpClient SharedClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        static LlmHttpHelper()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public static Uri BuildEndpointUri(string baseUrl, Func<string, string> buildPath)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                throw new LlmException("Base URL is empty. Please check your base URL in Settings.");
            }

            string trimmed = baseUrl.Trim().TrimEnd('/');
            string fullUrl = buildPath(trimmed);

            if (!Uri.TryCreate(fullUrl, UriKind.Absolute, out Uri uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new LlmException("Invalid Base URL. Please enter a valid http:// or https:// URL in Settings.");
            }

            return uri;
        }

        public static StringContent CreateJsonContent(JObject payload)
        {
            return new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");
        }

        public static async Task<string> SendJsonWithRetryAsync(
            Func<HttpRequestMessage> buildRequest,
            string apiKeyForSanitization,
            CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                using (var request = buildRequest())
                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(RequestTimeout);

                    HttpResponseMessage response;
                    try
                    {
                        response = await SharedClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        throw new LlmException("The LLM request timed out after 120 seconds. Please check your connection or try again.");
                    }
                    catch (HttpRequestException ex)
                    {
                        string msg = Sanitize(ex.InnerException?.Message ?? ex.Message, apiKeyForSanitization);
                        throw new LlmException($"Network error calling the LLM endpoint: {msg}", ex);
                    }

                    using (response)
                    {
                        string responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                        if ((int)response.StatusCode == 429)
                        {
                            if (attempt == 0)
                            {
                                TimeSpan delay = GetRetryAfterDelay(response);
                                await Task.Delay(delay, ct).ConfigureAwait(false);
                                continue;
                            }

                            throw new LlmException(
                                "Rate limit exceeded by the LLM provider (HTTP 429). Please wait a moment and try again.",
                                response.StatusCode);
                        }

                        if (!response.IsSuccessStatusCode)
                        {
                            throw MapHttpError(response.StatusCode, responseBody, apiKeyForSanitization);
                        }

                        return responseBody;
                    }
                }
            }

            throw new LlmException("Rate limit exceeded by the LLM provider (HTTP 429).");
        }

        private static TimeSpan GetRetryAfterDelay(HttpResponseMessage response)
        {
            TimeSpan? delay = null;
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter != null)
            {
                if (retryAfter.Delta.HasValue)
                {
                    delay = retryAfter.Delta.Value;
                }
                else if (retryAfter.Date.HasValue)
                {
                    delay = retryAfter.Date.Value - DateTimeOffset.UtcNow;
                }
            }

            if (!delay.HasValue || delay.Value <= TimeSpan.Zero)
            {
                return DefaultRetryDelay;
            }

            return delay.Value > MaxRetryDelay ? MaxRetryDelay : delay.Value;
        }

        private static LlmException MapHttpError(HttpStatusCode statusCode, string responseBody, string apiKey)
        {
            int code = (int)statusCode;
            if (code == 401 || code == 403)
            {
                return new LlmException(
                    $"Authentication failed (HTTP {code}). Please check your API key in Settings.",
                    statusCode);
            }

            if (code == 404)
            {
                return new LlmException(
                    "Endpoint or model not found (HTTP 404). Please check your base URL and model ID in Settings.",
                    statusCode);
            }

            string detail = ExtractErrorDetail(responseBody, apiKey);
            string message = string.IsNullOrWhiteSpace(detail)
                ? $"LLM provider returned HTTP {code} ({statusCode})."
                : $"LLM provider returned HTTP {code}: {detail}";

            return new LlmException(message, statusCode);
        }

        private static string ExtractErrorDetail(string responseBody, string apiKey)
        {
            if (string.IsNullOrWhiteSpace(responseBody))
            {
                return string.Empty;
            }

            try
            {
                var token = JToken.Parse(responseBody);
                string message = token["error"]?["message"]?.ToString()
                                 ?? token["message"]?.ToString()
                                 ?? token["error"]?.ToString();
                if (!string.IsNullOrWhiteSpace(message))
                {
                    return Sanitize(Truncate(message, 300), apiKey);
                }
            }
            catch (JsonException)
            {
                // Fall back to sanitized raw body snippet.
            }

            return Sanitize(Truncate(responseBody.Trim(), 300), apiKey);
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            {
                return value;
            }

            return value.Substring(0, maxLength) + "...";
        }

        public static string Sanitize(string text, string apiKey)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(apiKey))
            {
                return text ?? string.Empty;
            }

            return text.Replace(apiKey, "[REDACTED]");
        }
    }
}
