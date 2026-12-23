using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Infrastructure;
using QueryCopilot.Llm;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    /// <summary>
    /// Additional ChatOrchestrator coverage: argument guards, first-attempt success,
    /// history/NewChat behaviour, exhausted parse/dry-run retries, cancellation and
    /// ExplainAsync sharing modes. Core retry flow is in ChatOrchestratorTests.
    /// </summary>
    [TestClass]
    public class ChatOrchestratorCoverageTests
    {
        private FakeSchemaProvider _schema;
        private FakeQueryExecutor _executor;
        private MockLlmProvider _llm;
        private ChatOrchestrator _orchestrator;

        private const string OkReply =
            "{\"status\":\"ok\",\"language\":\"fetchxml\",\"query\":\"<fetch top='5'><entity name='account'><attribute name='name'/>" +
            "<link-entity name='contact' from='contactid' to='primarycontactid' alias='pc'><attribute name='fullname'/></link-entity>" +
            "</entity></fetch>\",\"explanation\":\"Accounts with primary contact\"}";

        [TestInitialize]
        public void Setup()
        {
            _schema = new FakeSchemaProvider(TestSchemaFixture.CreateAccount(), TestSchemaFixture.CreateContact());
            _executor = new FakeQueryExecutor();
            _llm = new MockLlmProvider();
            _orchestrator = new ChatOrchestrator(_schema, _executor, _llm,
                new PromptBuilder(() => new DateTime(2026, 12, 23)));
        }

        [TestMethod]
        public void Constructor_NullSchemaOrExecutor_Throws()
        {
            Assert.ThrowsException<ArgumentNullException>(() => new ChatOrchestrator(null, _executor));
            Assert.ThrowsException<ArgumentNullException>(() => new ChatOrchestrator(_schema, null));
        }

        [TestMethod]
        public async Task GenerateAsync_EmptyMessage_ThrowsArgumentException()
        {
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                _orchestrator.GenerateAsync("  ", 8, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                _orchestrator.GenerateAsync(null, 8, CancellationToken.None));
        }

        [TestMethod]
        public async Task GenerateAsync_NoLlmProviderConfigured_ThrowsLlmException()
        {
            var noLlm = new ChatOrchestrator(_schema, _executor);
            LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                noLlm.GenerateAsync("Show accounts", 8, CancellationToken.None));
            StringAssert.Contains(ex.Message, "LLM provider is not configured");

            await Assert.ThrowsExceptionAsync<LlmException>(() =>
                _orchestrator.GenerateAsync("Show accounts", null, 8, CancellationToken.None));
        }

        [TestMethod]
        public async Task GenerateAsync_FirstAttemptSuccess_RecordsTraceTablesHistoryAndEntities()
        {
            _llm.EnqueueReply(OkReply);
            _executor.OnDryRun = xml => new QueryRunResult { RowCount = 3, ExecutedFetchXml = xml };

            OrchestratorResult result = await _orchestrator.GenerateAsync("  Show accounts  ", 8, CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.IsFalse(result.IsClarification);
            Assert.IsFalse(result.IsInfo);
            Assert.IsFalse(result.IsSqlUnsupported);
            Assert.AreEqual(1, result.AttemptsUsed);
            Assert.AreEqual(1, result.AttemptTrace.Count);
            StringAssert.Contains(result.AttemptTrace[0], "Validation and dry run succeeded (3 rows)");
            CollectionAssert.Contains(result.SelectedSchemaTables.ToArray(), "account");
            Assert.AreEqual(3, result.DryRunResult.RowCount);
            StringAssert.Contains(result.LastQuery, "<fetch");
            Assert.AreEqual(string.Empty, result.ErrorMessage);

            Assert.AreEqual(2, _orchestrator.History.Count);
            Assert.AreEqual("user", _orchestrator.History[0].Role);
            Assert.AreEqual("Show accounts", _orchestrator.History[0].Content); // trimmed
            Assert.AreEqual("assistant", _orchestrator.History[1].Role);
            Assert.IsTrue(_orchestrator.ConversationEntities.Contains("account"));
            Assert.IsTrue(_orchestrator.ConversationEntities.Contains("contact"));
        }

        [TestMethod]
        public async Task GenerateAsync_FollowUp_IncludesPriorHistoryInLlmCall()
        {
            _llm.EnqueueReply(OkReply);
            _llm.EnqueueReply(OkReply);

            await _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None);
            await _orchestrator.GenerateAsync("Now only active ones", 8, CancellationToken.None);

            Assert.AreEqual(2, _llm.Calls.Count);
            // Second call history: prior user + assistant + new user.
            Assert.AreEqual(3, _llm.Calls[1].History.Count);
            Assert.AreEqual("Show accounts", _llm.Calls[1].History[0].Content);
            Assert.AreEqual("Now only active ones", _llm.Calls[1].History[2].Content);
            Assert.AreEqual(4, _orchestrator.History.Count);
        }

        [TestMethod]
        public async Task NewChat_ClearsHistoryAndConversationEntities()
        {
            _llm.EnqueueReply(OkReply);
            await _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None);
            Assert.AreEqual(2, _orchestrator.History.Count);
            Assert.IsTrue(_orchestrator.ConversationEntities.Count > 0);

            _orchestrator.NewChat();

            Assert.AreEqual(0, _orchestrator.History.Count);
            Assert.AreEqual(0, _orchestrator.ConversationEntities.Count);
        }

        [TestMethod]
        public async Task GenerateAsync_ParseFailuresExhaustRetries_ReturnsFailureWithTrace()
        {
            for (int i = 0; i < 4; i++)
            {
                _llm.EnqueueReply("definitely not json");
            }

            OrchestratorResult result = await _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(4, result.AttemptsUsed);
            Assert.AreEqual(4, result.AttemptTrace.Count);
            Assert.IsTrue(result.AttemptTrace.All(t => t.Contains("JSON parse failed")));
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.IsNull(result.Generated);
            Assert.AreEqual(0, _orchestrator.History.Count);
            // Retry feedback was fed back to the model.
            Assert.IsTrue(_llm.Calls[1].History.Any(h => h.Content.Contains("could not be parsed")));
        }

        [TestMethod]
        public async Task GenerateAsync_DryRunFailuresExhaustRetries_ReturnsLastErrorAndQuery()
        {
            for (int i = 0; i < 4; i++)
            {
                _llm.EnqueueReply(OkReply);
            }

            _executor.OnDryRun = _ => throw new InvalidOperationException("Dataverse dry-run fault XYZ");

            OrchestratorResult result = await _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(4, result.AttemptsUsed);
            Assert.AreEqual("Dataverse dry-run fault XYZ", result.ErrorMessage);
            StringAssert.Contains(result.LastQuery, "<fetch");
            Assert.IsNotNull(result.Generated);
            Assert.AreEqual(0, _orchestrator.History.Count);
            Assert.IsTrue(_llm.Calls[1].History.Any(h => h.Content.Contains("Dataverse dry-run fault XYZ")));
        }

        [TestMethod]
        public async Task GenerateAsync_ClarifyInfoAndSql_AddToHistory()
        {
            _llm.EnqueueReply("{\"status\":\"clarify\",\"clarifying_question\":\"Which accounts?\"}");
            OrchestratorResult clarify = await _orchestrator.GenerateAsync("Show records", 8, CancellationToken.None);
            Assert.IsTrue(clarify.IsClarification);
            Assert.AreEqual(2, _orchestrator.History.Count);

            _llm.EnqueueReply("{\"status\":\"info\",\"explanation\":\"I build FetchXML.\"}");
            OrchestratorResult info = await _orchestrator.GenerateAsync("What do you do?", 8, CancellationToken.None);
            Assert.IsTrue(info.IsInfo);
            Assert.AreEqual(4, _orchestrator.History.Count);

            _llm.EnqueueReply("{\"status\":\"ok\",\"language\":\"sql\",\"query\":\"SELECT name FROM account\",\"explanation\":\"SQL\"}");
            OrchestratorResult sql = await _orchestrator.GenerateAsync("SQL please", 8, CancellationToken.None);
            Assert.IsTrue(sql.IsSqlUnsupported);
            StringAssert.Contains(sql.Note, "SQL execution is not supported");
            Assert.AreEqual(6, _orchestrator.History.Count);
        }

        [TestMethod]
        public async Task GenerateAsync_LlmThrows_Propagates()
        {
            _llm.EnqueueHandler((_, __) => throw new LlmException("provider down"));
            LlmException ex = await Assert.ThrowsExceptionAsync<LlmException>(() =>
                _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None));
            Assert.AreEqual("provider down", ex.Message);
            Assert.AreEqual(0, _orchestrator.History.Count);
        }

        [TestMethod]
        public async Task GenerateAsync_DryRunCancellation_PropagatesWithoutRetry()
        {
            _llm.EnqueueReply(OkReply);
            _executor.OnDryRun = _ => throw new OperationCanceledException();

            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
                _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None));
            Assert.AreEqual(1, _llm.Calls.Count);
        }

        [TestMethod]
        public async Task GenerateAsync_PreCancelledToken_ThrowsBeforeLlmCall()
        {
            _llm.EnqueueReply(OkReply);
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
                    _orchestrator.GenerateAsync("Show accounts", 8, cts.Token));
            }

            Assert.AreEqual(0, _llm.Calls.Count);
        }

        // ---------- ExplainAsync ----------

        private static QueryRunResult SampleResult(int rows, bool capped = false)
        {
            var table = new DataTable();
            table.Columns.Add("name", typeof(string));
            for (int i = 0; i < rows; i++)
            {
                table.Rows.Add($"Account {i}");
            }

            return new QueryRunResult
            {
                Table = table,
                RowCount = rows,
                WasCapped = capped,
                MaxRowsCap = capped ? rows : 0,
                ExecutedFetchXml = "<fetch><entity name='account'><attribute name='name'/></entity></fetch>"
            };
        }

        [TestMethod]
        public async Task ExplainAsync_NullArguments_Throw()
        {
            var settings = new AiSettings();
            await Assert.ThrowsExceptionAsync<ArgumentNullException>(() =>
                _orchestrator.ExplainAsync("q", null, settings, CancellationToken.None));
            await Assert.ThrowsExceptionAsync<ArgumentNullException>(() =>
                _orchestrator.ExplainAsync("q", SampleResult(1), null, CancellationToken.None));

            var noLlm = new ChatOrchestrator(_schema, _executor);
            await Assert.ThrowsExceptionAsync<LlmException>(() =>
                noLlm.ExplainAsync("q", SampleResult(1), settings, CancellationToken.None));
        }

        [TestMethod]
        public async Task ExplainAsync_SampleRows_IncludesRowsUpToLimitAndCappedNote()
        {
            var settings = new AiSettings { ResultSharing = ResultSharing.SampleRows, MaxRowsToSend = 2 };
            _llm.EnqueueReply("  Two sample accounts shown.  ");

            string explanation = await _orchestrator.ExplainAsync(
                null, SampleResult(5, capped: true), settings, CancellationToken.None);

            StringAssert.Contains(explanation, "[ResultSharing: SampleRows | 2 of 5 row(s) shared, capped at 5]");
            StringAssert.Contains(explanation, "Two sample accounts shown.");
            string prompt = _llm.Calls[0].History[0].Content;
            StringAssert.Contains(prompt, "Account 0");
            StringAssert.Contains(prompt, "Account 1");
            Assert.IsFalse(prompt.Contains("Account 4"));
            // Blank query text falls back to the executed FetchXML.
            StringAssert.Contains(prompt, "<fetch>");
        }

        [TestMethod]
        public async Task ExplainAsync_AllRows_IncludesEveryRow()
        {
            var settings = new AiSettings { ResultSharing = ResultSharing.AllRows, MaxRowsToSend = 1 };
            _llm.EnqueueReply("All rows explained.");

            string explanation = await _orchestrator.ExplainAsync(
                "<fetch/>", SampleResult(3), settings, CancellationToken.None);

            StringAssert.Contains(explanation, "[ResultSharing: AllRows | 3 of 3 row(s) shared]");
            StringAssert.Contains(_llm.Calls[0].History[0].Content, "Account 2");
        }

        [TestMethod]
        public async Task ExplainAsync_PreCancelledToken_Throws()
        {
            var settings = new AiSettings();
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
                    _orchestrator.ExplainAsync("q", SampleResult(1), settings, cts.Token));
            }
        }
    }
}
