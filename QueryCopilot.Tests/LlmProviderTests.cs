using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Infrastructure;
using QueryCopilot.Llm;
using QueryCopilot.Models;

namespace QueryCopilot.Tests
{
    /// <summary>
    /// Tests for the LLM providers, factory, exception type and secret protection.
    /// Providers have no HttpMessageHandler injection seam, so they are exercised
    /// end-to-end against a local stub HTTP server on 127.0.0.1.
    /// </summary>
    [TestClass]
    public class LlmProviderTests
    {
        private sealed class StubResponse
        {
            public int StatusCode { get; set; } = 200;
            public string Body { get; set; } = string.Empty;
            public int? RetryAfterSeconds { get; set; }
        }

        private sealed class CapturedRequest
        {
            public string Path { get; set; }
            public string Body { get; set; }
            public string Authorization { get; set; }
            public string ApiKeyHeader { get; set; }
            public string AnthropicVersion { get; set; }
            public string ContentType { get; set; }
        }

        private sealed class StubServer : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();
            private readonly Queue<StubResponse> _responses = new Queue<StubResponse>();
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private Task _loop;

            public string BaseUrl { get; private set; }
            public List<CapturedRequest> Requests { get; } = new List<CapturedRequest>();

            public StubServer(params StubResponse[] responses)
            {
                foreach (StubResponse r in responses)
                {
                    _responses.Enqueue(r);
                }

                int port;
                var probe = new TcpListener(IPAddress.Loopback, 0);
                try
                {
                    probe.Start();
                    port = ((IPEndPoint)probe.LocalEndpoint).Port;
                }
                finally
                {
                    probe.Stop();
                }

                BaseUrl = $"http://127.0.0.1:{port}";
                _listener.Prefixes.Add(BaseUrl + "/");
                _listener.Start();
                _loop = Task.Run(() => ServeAsync());
            }

            private async Task ServeAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await _listener.GetContextAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        return; // listener stopped
                    }

                    string body;
                    using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    {
                        body = reader.ReadToEnd();
                    }

                    lock (Requests)
                    {
                        Requests.Add(new CapturedRequest
                        {
                            Path = context.Request.Url.AbsolutePath,
                            Body = body,
                            Authorization = context.Request.Headers["Authorization"],
                            ApiKeyHeader = context.Request.Headers["x-api-key"],
                            AnthropicVersion = context.Request.Headers["anthropic-version"],
                            ContentType = context.Request.ContentType
                        });
                    }

                    StubResponse stub;
                    lock (_responses)
                    {
                        stub = _responses.Count > 0 ? _responses.Dequeue() : new StubResponse { StatusCode = 500, Body = "{}" };
                    }

                    context.Response.StatusCode = stub.StatusCode;
                    if (stub.RetryAfterSeconds.HasValue)
                    {
                        context.Response.Headers["Retry-After"] = stub.RetryAfterSeconds.Value.ToString();
                    }

                    byte[] bytes = Encoding.UTF8.GetBytes(stub.Body ?? string.Empty);
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    context.Response.Close();
                }
            }

            public void Dispose()
            {
                _cts.Cancel();
                try { _listener.Stop(); } catch { }
                try { _listener.Close(); } catch { }
                _cts.Dispose();
            }
        }

        private static List<ChatTurn> History(params ChatTurn[] turns) => new List<ChatTurn>(turns);

        private const string OpenAiOk = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"<fetch/>\"}}]}";
        private const string AnthropicOk = "{\"content\":[{\"type\":\"text\",\"text\":\"<fetch/>\"}]}";

        // ---------- OpenAiCompatibleProvider: happy paths ----------

        [TestMethod]
        public async Task OpenAi_CompleteAsync_SendsChatCompletionsRequestAndReturnsContent()
        {
            using (var server = new StubServer(new StubResponse { Body = OpenAiOk }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl + "/v1/", "sk-test", "test-model", 512);
                string result = await provider.CompleteAsync("You are helpful.",
                    History(new ChatTurn("user", "top 10 accounts")), CancellationToken.None);

                Assert.AreEqual("<fetch/>", result);
                Assert.AreEqual(1, server.Requests.Count);
                CapturedRequest req = server.Requests[0];
                Assert.AreEqual("/v1/chat/completions", req.Path);
                Assert.AreEqual("Bearer sk-test", req.Authorization);
                StringAssert.Contains(req.ContentType, "application/json");
                StringAssert.Contains(req.Body, "\"model\":\"test-model\"");
                StringAssert.Contains(req.Body, "\"max_completion_tokens\":512");
                StringAssert.Contains(req.Body, "\"role\":\"system\"");
                StringAssert.Contains(req.Body, "You are helpful.");
                StringAssert.Contains(req.Body, "top 10 accounts");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_WithoutApiKey_SendsNoAuthorizationHeader()
        {
            using (var server = new StubServer(new StubResponse { Body = OpenAiOk }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, string.Empty, "local-model");
                string result = await provider.CompleteAsync(null,
                    History(new ChatTurn("user", "hi")), CancellationToken.None);

                Assert.AreEqual("<fetch/>", result);
                Assert.IsNull(server.Requests[0].Authorization);
                // No system prompt supplied -> no system message in payload.
                Assert.IsFalse(server.Requests[0].Body.Contains("\"role\":\"system\""));
                // Default max tokens applied.
                StringAssert.Contains(server.Requests[0].Body, "\"max_completion_tokens\":2048");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_SystemPromptOnly_IsAllowed()
        {
            using (var server = new StubServer(new StubResponse { Body = OpenAiOk }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                string result = await provider.CompleteAsync("system only", null, CancellationToken.None);
                Assert.AreEqual("<fetch/>", result);
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_NullTurnsSkippedAndBlankRoleDefaultsToUser()
        {
            using (var server = new StubServer(new StubResponse { Body = OpenAiOk }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                await provider.CompleteAsync(null,
                    History(null, new ChatTurn("  ", null), new ChatTurn("assistant", "earlier")),
                    CancellationToken.None);

                string body = server.Requests[0].Body;
                StringAssert.Contains(body, "\"role\":\"user\"");
                StringAssert.Contains(body, "\"role\":\"assistant\"");
                StringAssert.Contains(body, "earlier");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_NoSystemPromptAndNoHistory_ThrowsArgumentException()
        {
            var provider = new OpenAiCompatibleProvider("http://127.0.0.1:9", "k", "m");
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                provider.CompleteAsync("  ", new List<ChatTurn>(), CancellationToken.None));
        }

        // ---------- OpenAiCompatibleProvider: response parsing errors ----------

        [TestMethod]
        public async Task OpenAi_CompleteAsync_EmptyBody_ThrowsLlmException()
        {
            using (var server = new StubServer(new StubResponse { Body = "  " }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "empty response body");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_NoChoices_ThrowsLlmException()
        {
            using (var server = new StubServer(new StubResponse { Body = "{\"choices\":[]}" }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "did not contain any choices");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_EmptyMessageContent_ThrowsLlmException()
        {
            using (var server = new StubServer(new StubResponse
            {
                Body = "{\"choices\":[{\"message\":{\"content\":\"  \"}}]}"
            }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "empty message content");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_MalformedJson_ThrowsLlmExceptionWithInner()
        {
            using (var server = new StubServer(new StubResponse { Body = "not json {" }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "Failed to parse JSON");
                Assert.IsNotNull(ex.InnerException);
            }
        }

        // ---------- Shared HTTP error mapping / retry ----------

        [TestMethod]
        public async Task OpenAi_CompleteAsync_Unauthorized_MapsToAuthenticationError()
        {
            using (var server = new StubServer(new StubResponse { StatusCode = 401, Body = "{}" }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "bad-key", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                Assert.AreEqual(HttpStatusCode.Unauthorized, ex.StatusCode);
                StringAssert.Contains(ex.Message, "Authentication failed (HTTP 401)");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_NotFound_MapsToEndpointOrModelError()
        {
            using (var server = new StubServer(new StubResponse { StatusCode = 404, Body = "{}" }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "missing-model");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                Assert.AreEqual(HttpStatusCode.NotFound, ex.StatusCode);
                StringAssert.Contains(ex.Message, "Endpoint or model not found (HTTP 404)");
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_ServerError_IncludesDetailAndRedactsApiKey()
        {
            using (var server = new StubServer(new StubResponse
            {
                StatusCode = 500,
                Body = "{\"error\":{\"message\":\"boom for key sk-secret-123\"}}"
            }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "sk-secret-123", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                Assert.AreEqual(HttpStatusCode.InternalServerError, ex.StatusCode);
                StringAssert.Contains(ex.Message, "boom");
                StringAssert.Contains(ex.Message, "[REDACTED]");
                Assert.IsFalse(ex.Message.Contains("sk-secret-123"));
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_RateLimitedOnce_RetriesAndSucceeds()
        {
            using (var server = new StubServer(
                new StubResponse { StatusCode = 429, Body = "{}", RetryAfterSeconds = 1 },
                new StubResponse { Body = OpenAiOk }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                string result = await provider.CompleteAsync(null,
                    History(new ChatTurn("user", "hi")), CancellationToken.None);
                Assert.AreEqual("<fetch/>", result);
                Assert.AreEqual(2, server.Requests.Count);
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_RateLimitedTwice_Throws429()
        {
            using (var server = new StubServer(
                new StubResponse { StatusCode = 429, Body = "{}", RetryAfterSeconds = 1 },
                new StubResponse { StatusCode = 429, Body = "{}", RetryAfterSeconds = 1 }))
            {
                var provider = new OpenAiCompatibleProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                Assert.AreEqual((HttpStatusCode)429, ex.StatusCode);
                StringAssert.Contains(ex.Message, "Rate limit exceeded");
                Assert.AreEqual(2, server.Requests.Count);
            }
        }

        [TestMethod]
        public async Task OpenAi_CompleteAsync_PreCancelledToken_ThrowsOperationCanceled()
        {
            var provider = new OpenAiCompatibleProvider("http://127.0.0.1:9", "k", "m");
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), cts.Token));
            }
        }

        // ---------- AnthropicProvider ----------

        [TestMethod]
        public async Task Anthropic_CompleteAsync_SendsMessagesRequestWithHeadersAndReturnsText()
        {
            using (var server = new StubServer(new StubResponse { Body = AnthropicOk }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "sk-ant-test", "claude-test", 1024);
                string result = await provider.CompleteAsync("Be terse.",
                    History(new ChatTurn("user", "top 10 accounts")), CancellationToken.None);

                Assert.AreEqual("<fetch/>", result);
                CapturedRequest req = server.Requests[0];
                Assert.AreEqual("/v1/messages", req.Path);
                Assert.AreEqual("sk-ant-test", req.ApiKeyHeader);
                Assert.AreEqual("2023-06-01", req.AnthropicVersion);
                StringAssert.Contains(req.Body, "\"model\":\"claude-test\"");
                StringAssert.Contains(req.Body, "\"max_tokens\":1024");
                StringAssert.Contains(req.Body, "\"system\":\"Be terse.\"");
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_BaseUrlAlreadyEndsWithV1_DoesNotDuplicate()
        {
            using (var server = new StubServer(new StubResponse { Body = AnthropicOk }))
            {
                var provider = new AnthropicProvider(server.BaseUrl + "/v1/", "k", "m");
                await provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None);
                Assert.AreEqual("/v1/messages", server.Requests[0].Path);
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_ConcatenatesTextBlocksAndIgnoresOthers()
        {
            using (var server = new StubServer(new StubResponse
            {
                Body = "{\"content\":[{\"type\":\"thinking\",\"thinking\":\"hmm\"}," +
                       "{\"type\":\"text\",\"text\":\"<fetch>\"},{\"type\":\"text\",\"text\":\"</fetch>\"}]}"
            }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "k", "m");
                string result = await provider.CompleteAsync(null,
                    History(new ChatTurn("user", "hi")), CancellationToken.None);
                Assert.AreEqual("<fetch></fetch>", result);
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_NoHistory_ThrowsArgumentException()
        {
            var provider = new AnthropicProvider("http://127.0.0.1:9", "k", "m");
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                provider.CompleteAsync("system", new List<ChatTurn>(), CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                provider.CompleteAsync("system", null, CancellationToken.None));
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_EmptyBody_ThrowsLlmException()
        {
            using (var server = new StubServer(new StubResponse { Body = "" }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "empty response body");
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_NoContentBlocks_ThrowsLlmException()
        {
            using (var server = new StubServer(new StubResponse { Body = "{\"content\":[]}" }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "did not contain any content blocks");
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_NoTextBlocks_ThrowsLlmException()
        {
            using (var server = new StubServer(new StubResponse
            {
                Body = "{\"content\":[{\"type\":\"tool_use\",\"name\":\"x\"}]}"
            }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "did not contain any text blocks");
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_MalformedJson_ThrowsLlmExceptionWithInner()
        {
            using (var server = new StubServer(new StubResponse { Body = "[broken" }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "k", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                StringAssert.Contains(ex.Message, "Failed to parse JSON response from Anthropic");
                Assert.IsNotNull(ex.InnerException);
            }
        }

        [TestMethod]
        public async Task Anthropic_CompleteAsync_Forbidden_MapsToAuthenticationError()
        {
            using (var server = new StubServer(new StubResponse { StatusCode = 403, Body = "{}" }))
            {
                var provider = new AnthropicProvider(server.BaseUrl, "bad", "m");
                LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                    provider.CompleteAsync(null, History(new ChatTurn("user", "hi")), CancellationToken.None));
                Assert.AreEqual(HttpStatusCode.Forbidden, ex.StatusCode);
                StringAssert.Contains(ex.Message, "Authentication failed (HTTP 403)");
            }
        }

        // ---------- Provider constructor validation ----------

        [TestMethod]
        public void Anthropic_Constructor_MissingApiKey_Throws()
        {
            LlmException ex = Assert.ThrowsException<LlmException>(() =>
                new AnthropicProvider("https://api.anthropic.com", "  ", "m"));
            StringAssert.Contains(ex.Message, "requires an API key");
        }

        [TestMethod]
        public void Providers_Constructor_MissingModel_Throws()
        {
            Assert.ThrowsException<LlmException>(() =>
                new AnthropicProvider("https://api.anthropic.com", "k", " "));
            Assert.ThrowsException<LlmException>(() =>
                new OpenAiCompatibleProvider("https://api.openai.com/v1", "k", null));
        }

        [TestMethod]
        public void Providers_Constructor_EmptyOrInvalidBaseUrl_Throws()
        {
            LlmException empty = Assert.ThrowsException<LlmException>(() =>
                new OpenAiCompatibleProvider(" ", "k", "m"));
            StringAssert.Contains(empty.Message, "Base URL is empty");

            LlmException invalid = Assert.ThrowsException<LlmException>(() =>
                new OpenAiCompatibleProvider("not a url", "k", "m"));
            StringAssert.Contains(invalid.Message, "Invalid Base URL");

            LlmException scheme = Assert.ThrowsException<LlmException>(() =>
                new AnthropicProvider("ftp://example.com", "k", "m"));
            StringAssert.Contains(scheme.Message, "Invalid Base URL");
        }

        // ---------- LlmFactory ----------

        [TestMethod]
        public void Factory_NullSettings_Throws()
        {
            LlmException ex = Assert.ThrowsException<LlmException>(() => LlmFactory.Create(null));
            StringAssert.Contains(ex.Message, "not configured");
        }

        [TestMethod]
        public void Factory_MissingModel_Throws()
        {
            var settings = new AiSettings { Provider = AiSettings.ProviderOpenAiCompatible, Model = " " };
            LlmException ex = Assert.ThrowsException<LlmException>(() => LlmFactory.Create(settings));
            StringAssert.Contains(ex.Message, "Model ID is not configured");
        }

        [TestMethod]
        public void Factory_OpenAiCompatible_CreatesProviderWithoutApiKey()
        {
            var settings = new AiSettings
            {
                Provider = "openaicompatible", // case-insensitive
                BaseUrl = "http://localhost:11434/v1",
                Model = " qwen2.5-coder:14b ",
                MaxTokens = 0 // falls back to default inside provider
            };
            ILlmProvider provider = LlmFactory.Create(settings);
            Assert.IsInstanceOfType(provider, typeof(OpenAiCompatibleProvider));
        }

        [TestMethod]
        public void Factory_OpenAiCompatible_BlankBaseUrl_UsesDefault()
        {
            var settings = new AiSettings
            {
                Provider = AiSettings.ProviderOpenAiCompatible,
                BaseUrl = " ",
                Model = "gpt-test"
            };
            Assert.IsInstanceOfType(LlmFactory.Create(settings), typeof(OpenAiCompatibleProvider));
        }

        [TestMethod]
        public void Factory_AnthropicWithProtectedKey_CreatesProvider()
        {
            var settings = new AiSettings
            {
                Provider = AiSettings.ProviderAnthropic,
                BaseUrl = AiSettings.DefaultAnthropicBaseUrl,
                Model = "claude-test",
                ProtectedApiKey = SecretProtector.Protect("sk-ant-test")
            };
            Assert.IsInstanceOfType(LlmFactory.Create(settings), typeof(AnthropicProvider));
        }

        [TestMethod]
        public void Factory_AnthropicWithoutApiKey_Throws()
        {
            var settings = new AiSettings
            {
                Provider = AiSettings.ProviderAnthropic,
                Model = "claude-test",
                ProtectedApiKey = string.Empty
            };
            LlmException ex = Assert.ThrowsException<LlmException>(() => LlmFactory.Create(settings));
            StringAssert.Contains(ex.Message, "requires an API key");
        }

        [TestMethod]
        public void Factory_UnsupportedProvider_Throws()
        {
            var settings = new AiSettings { Provider = "SomethingElse", Model = "m" };
            LlmException ex = Assert.ThrowsException<LlmException>(() => LlmFactory.Create(settings));
            StringAssert.Contains(ex.Message, "Unsupported LLM provider 'SomethingElse'");
        }

        [TestMethod]
        public void Factory_InvalidProtectedKey_ThrowsLlmExceptionWithInner()
        {
            var settings = new AiSettings
            {
                Provider = AiSettings.ProviderOpenAiCompatible,
                Model = "m",
                ProtectedApiKey = "!!!not-base64!!!"
            };
            LlmException ex = Assert.ThrowsException<LlmException>(() => LlmFactory.Create(settings));
            StringAssert.Contains(ex.Message, "Saved API key format is invalid");
            Assert.IsInstanceOfType(ex.InnerException, typeof(InvalidOperationException));
        }

        // ---------- SecretProtector ----------

        [TestMethod]
        public void SecretProtector_EmptyValues_RoundTripToEmpty()
        {
            Assert.AreEqual(string.Empty, SecretProtector.Protect(null));
            Assert.AreEqual(string.Empty, SecretProtector.Protect(string.Empty));
            Assert.AreEqual(string.Empty, SecretProtector.Unprotect(null));
            Assert.AreEqual(string.Empty, SecretProtector.Unprotect("  "));
        }

        [TestMethod]
        public void SecretProtector_ProtectThenUnprotect_ReturnsOriginalAndHidesPlainText()
        {
            const string secret = "sk-super-secret-value";
            string protectedValue = SecretProtector.Protect(secret);
            Assert.IsFalse(string.IsNullOrWhiteSpace(protectedValue));
            Assert.AreNotEqual(secret, protectedValue);
            Assert.IsFalse(protectedValue.Contains(secret));
            Assert.AreEqual(secret, SecretProtector.Unprotect(protectedValue));
        }

        [TestMethod]
        public void SecretProtector_UnprotectInvalidBase64_ThrowsInvalidOperation()
        {
            InvalidOperationException ex = Assert.ThrowsException<InvalidOperationException>(() =>
                SecretProtector.Unprotect("!!!not-base64!!!"));
            StringAssert.Contains(ex.Message, "format is invalid");
            Assert.IsInstanceOfType(ex.InnerException, typeof(FormatException));
        }

        // ---------- LlmException ----------

        [TestMethod]
        public void LlmException_Constructors_PreserveMessageStatusAndInner()
        {
            var plain = new LlmException("plain");
            Assert.AreEqual("plain", plain.Message);
            Assert.IsNull(plain.StatusCode);
            Assert.IsNull(plain.InnerException);

            var tooManyRequests = (HttpStatusCode)429;
            var withStatus = new LlmException("status", tooManyRequests);
            Assert.AreEqual(tooManyRequests, withStatus.StatusCode);

            var inner = new InvalidOperationException("inner");
            var withInner = new LlmException("wrapped", inner);
            Assert.AreSame(inner, withInner.InnerException);
            Assert.IsNull(withInner.StatusCode);

            var full = new LlmException("full", HttpStatusCode.BadGateway, inner);
            Assert.AreEqual(HttpStatusCode.BadGateway, full.StatusCode);
            Assert.AreSame(inner, full.InnerException);
        }
    }
}
