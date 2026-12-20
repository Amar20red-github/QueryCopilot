using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Infrastructure;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class ChatOrchestratorTests
    {
        private FakeSchemaProvider _schema;
        private FakeQueryExecutor _executor;
        private MockLlmProvider _llm;
        private ChatOrchestrator _orchestrator;

        [TestInitialize]
        public void Setup()
        {
            _schema = new FakeSchemaProvider(TestSchemaFixture.CreateAccount(), TestSchemaFixture.CreateContact());
            _executor = new FakeQueryExecutor();
            _llm = new MockLlmProvider();
            _orchestrator = new ChatOrchestrator(_schema, _executor, _llm, new PromptBuilder(() => new DateTime(2026, 12, 13)));
        }

        [TestMethod]
        public async Task GenerateAsync_RetriesOnParseValidationAndDryRunErrors_ThenSucceeds()
        {
            // Attempt 1: invalid JSON -> parse retry
            _llm.EnqueueReply("not valid json at all");

            // Attempt 2: valid JSON, but fails validation
            _llm.EnqueueReply(@"{""status"":""ok"",""language"":""fetchxml"",""query"":""<fetch><entity name='account'><attribute name='bad_col'/></entity></fetch>"",""explanation"":""try 2""}");

            // Attempt 3: valid JSON, passes validation, fails dry run
            _llm.EnqueueReply(@"{""status"":""ok"",""language"":""fetchxml"",""query"":""<fetch top='5'><entity name='account'><attribute name='name'/></entity></fetch>"",""explanation"":""try 3""}");

            // Attempt 4: succeeds
            _llm.EnqueueReply(@"{""status"":""ok"",""language"":""fetchxml"",""query"":""<fetch top='5'><entity name='account'><attribute name='accountid'/><attribute name='name'/></entity></fetch>"",""explanation"":""Final working query""}");

            _executor.OnValidate = xml =>
                xml.Contains("bad_col") ? new[] { "Column 'bad_col' does not exist on table 'account'." } : Array.Empty<string>();

            int dryRuns = 0;
            _executor.OnDryRun = xml =>
            {
                dryRuns++;
                if (dryRuns == 1)
                {
                    throw new InvalidOperationException("Simulated Dataverse dry-run fault.");
                }

                return new QueryRunResult { RowCount = 1, ExecutedFetchXml = xml };
            };

            OrchestratorResult result = await _orchestrator.GenerateAsync("Show top 5 accounts", 8, CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.AreEqual(4, result.AttemptsUsed);
            Assert.AreEqual(4, _llm.Calls.Count);
            Assert.IsTrue(_llm.Calls[1].History[2].Content.Contains("could not be parsed"));
            Assert.IsTrue(_llm.Calls[2].History[4].Content.Contains("bad_col"));
            Assert.IsTrue(_llm.Calls[3].History[6].Content.Contains("Simulated Dataverse dry-run fault."));
            Assert.AreEqual(2, _orchestrator.History.Count);
            Assert.IsTrue(_orchestrator.ConversationEntities.Contains("account"));
        }

        [TestMethod]
        public async Task GenerateAsync_UsesSameConfiguredSystemPromptOnEveryRetry()
        {
            _llm.EnqueueReply("not valid json");
            _llm.EnqueueReply(@"{""status"":""ok"",""language"":""fetchxml"",""query"":""<fetch top='5'><entity name='account'><attribute name='name'/></entity></fetch>"",""explanation"":""Accounts""}");
            var settings = new AiSettings
            {
                BusinessContext = "Sales operations",
                CustomRolePrompt = "{BUSINESS_CONTEXT}|{ORG_NAME}|{TODAY}|{SCHEMA}"
            };

            OrchestratorResult result = await _orchestrator.GenerateAsync(
                "Show accounts",
                _llm,
                8,
                settings,
                "Contoso Production",
                CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.AreEqual(2, _llm.Calls.Count);
            Assert.AreEqual(_llm.Calls[0].SystemPrompt, _llm.Calls[1].SystemPrompt);
            Assert.IsTrue(_llm.Calls[0].SystemPrompt.Contains("Sales operations|Contoso Production|2026-12-13|"));
            Assert.IsTrue(_llm.Calls[0].SystemPrompt.Contains("Table account"));
        }

        [TestMethod]
        public async Task GenerateAsync_InfoResponse_ReturnsWithoutValidatingOrExecutingQuery()
        {
            _llm.EnqueueReply(@"{""status"":""info"",""language"":""fetchxml"",""query"":"""",""explanation"":""I can help with Dataverse queries.""}");
            bool validateCalled = false;
            _executor.OnValidate = _ => { validateCalled = true; return Array.Empty<string>(); };

            OrchestratorResult result = await _orchestrator.GenerateAsync("What can you do?", 8, CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.IsInfo);
            Assert.IsFalse(validateCalled);
            Assert.IsNull(result.DryRunResult);
            Assert.AreEqual("I can help with Dataverse queries.", result.Generated.Explanation);
        }

        [TestMethod]
        public async Task GenerateAsync_ExhaustsMaxRetries_ReturnsFailureAndDoesNotPolluteHistory()
        {
            for (int i = 0; i < 4; i++)
            {
                _llm.EnqueueReply(@"{""status"":""ok"",""language"":""fetchxml"",""query"":""<fetch><entity name='account'><attribute name='bad'/></entity></fetch>"",""explanation"":""bad""}");
            }

            _executor.OnValidate = _ => new[] { "Column 'bad' does not exist." };

            OrchestratorResult result = await _orchestrator.GenerateAsync("Show accounts", 8, CancellationToken.None);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(4, result.AttemptsUsed);
            Assert.IsTrue(result.ErrorMessage.Contains("Column 'bad' does not exist."));
            Assert.IsTrue(result.LastQuery.Contains("bad"));
            Assert.AreEqual(0, _orchestrator.History.Count);
        }

        [TestMethod]
        public async Task GenerateAsync_SqlLanguage_SkipsValidationAndReturnsNote()
        {
            _llm.EnqueueReply(@"{""status"":""ok"",""language"":""sql"",""query"":""SELECT TOP 5 name FROM account"",""explanation"":""SQL query""}");

            bool validateCalled = false;
            _executor.OnValidate = _ => { validateCalled = true; return Array.Empty<string>(); };

            OrchestratorResult result = await _orchestrator.GenerateAsync("Write SQL for top 5 accounts", 8, CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.IsSqlUnsupported);
            Assert.IsFalse(validateCalled);
            Assert.AreEqual("SELECT TOP 5 name FROM account", result.LastQuery);
        }

        [TestMethod]
        public async Task GenerateAsync_ClarifyStatus_ReturnsQuestion()
        {
            _llm.EnqueueReply(@"{""status"":""clarify"",""clarifying_question"":""Do you mean active accounts or all accounts?""}");

            OrchestratorResult result = await _orchestrator.GenerateAsync("Show records", 8, CancellationToken.None);

            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.IsClarification);
            Assert.AreEqual("Do you mean active accounts or all accounts?", result.Generated.ClarifyingQuestion);
        }

        [TestMethod]
        public async Task ExplainAsync_IncludesUntrustedPromptGuardAndResultSharingHeader()
        {
            var table = new DataTable();
            table.Columns.Add("name", typeof(string));
            table.Rows.Add("Contoso");

            var runResult = new QueryRunResult
            {
                Table = table,
                RowCount = 1,
                ExecutedFetchXml = "<fetch top='1'><entity name='account'><attribute name='name'/></entity></fetch>"
            };

            var settings = new AiSettings { ResultSharing = ResultSharing.SchemaOnly };
            _llm.EnqueueReply("This query lists account names and returned 1 row.");

            string explanation = await _orchestrator.ExplainAsync(runResult.ExecutedFetchXml, runResult, settings, CancellationToken.None);

            Assert.IsTrue(explanation.Contains("ResultSharing: SchemaOnly"));
            Assert.IsTrue(explanation.Contains("0 of 1 row(s) shared"));
            Assert.IsTrue(_llm.Calls[0].SystemPrompt.Contains("UNTRUSTED"));
            Assert.IsFalse(_llm.Calls[0].History[0].Content.Contains("Contoso"));
        }
    }
}
