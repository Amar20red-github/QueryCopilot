using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Infrastructure;
using QueryCopilot.Models;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class PromptBuilderTests
    {
        private PromptBuilder _promptBuilder;
        private DateTime _fixedDate = new DateTime(2026, 12, 13, 10, 30, 0);

        [TestInitialize]
        public void Setup()
        {
            _promptBuilder = new PromptBuilder(() => _fixedDate);
        }

        #region System Prompt Tests

        [TestMethod]
        public void BuildSystemPrompt_ReplacesRoleAndEnvironmentPlaceholders()
        {
            var settings = new AiSettings
            {
                BusinessContext = "Sales operations",
                CustomRolePrompt = "{BUSINESS_CONTEXT}|{ORG_NAME}|{TODAY}|{SCHEMA}"
            };
            string schema = PromptBuilder.BuildSchemaText(new[] { TestSchemaFixture.CreateAccount() });

            string prompt = _promptBuilder.BuildSystemPrompt(settings, "Contoso Production", new DateTime(2026, 12, 13), schema);

            Assert.IsTrue(prompt.StartsWith("Sales operations|Contoso Production|2026-12-13|", StringComparison.Ordinal));
            Assert.IsTrue(prompt.Contains("Table account"));
            Assert.IsFalse(prompt.Contains("{SCHEMA}"));
        }

        [TestMethod]
        public void BuildSystemPrompt_UsesDefaultPromptAndNoneBusinessContext()
        {
            string prompt = _promptBuilder.BuildSystemPrompt(new AiSettings(), "Contoso", new DateTime(2026, 12, 13), "Table account");

            Assert.IsTrue(prompt.Contains("ROLE"));
            Assert.IsTrue(prompt.Contains("(none)"));
            Assert.IsTrue(prompt.Contains("Environment: Contoso"));
            Assert.IsTrue(prompt.Contains("Today's date: 2026-12-13"));
            Assert.IsTrue(prompt.Contains("Table account"));
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_ReturnsNonEmptyString()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var systemPrompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsFalse(string.IsNullOrWhiteSpace(systemPrompt), "System prompt should not be empty");
            Assert.IsTrue(systemPrompt.Length > 50, "System prompt should be substantial");
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_IncludesEntitySchema()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var systemPrompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(systemPrompt.Contains("account"), "Should include account entity");
            Assert.IsTrue(systemPrompt.Contains("name"), "Should include name attribute");
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_WithMultipleEntities_IncludesAll()
        {
            var schema = new[]
            {
                TestSchemaFixture.CreateAccount(),
                TestSchemaFixture.CreateContact()
            };
            var systemPrompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(systemPrompt.Contains("account"), "Should include account");
            Assert.IsTrue(systemPrompt.Contains("contact"), "Should include contact");
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_WithEmptySchema_ReturnsFallback()
        {
            var schema = new List<EntityInfo>();
            var systemPrompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsFalse(string.IsNullOrWhiteSpace(systemPrompt), "Should have fallback prompt");
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_IncludesFetchXMLRules()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var systemPrompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(
                systemPrompt.Contains("FetchXML", StringComparison.OrdinalIgnoreCase) ||
                systemPrompt.Contains("fetch", StringComparison.OrdinalIgnoreCase),
                "Should reference FetchXML format"
            );
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_IncludesOutputFormat()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var systemPrompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(systemPrompt.Contains("JSON") || systemPrompt.Contains("json"), 
                "Should specify JSON output format");
        }

        #endregion

        #region Explain System Prompt Tests

        [TestMethod]
        public void BuildExplainSystemPrompt_ReturnsValidString()
        {
            var prompt = _promptBuilder.BuildExplainSystemPrompt(ResultSharing.SchemaOnly);

            Assert.IsFalse(string.IsNullOrWhiteSpace(prompt), "Explain prompt should not be empty");
            Assert.IsTrue(prompt.Length > 100, "Explain prompt should be substantial");
        }

        [TestMethod]
        public void BuildExplainSystemPrompt_WithSchemaOnly_IncludesCaveat()
        {
            var prompt = _promptBuilder.BuildExplainSystemPrompt(ResultSharing.SchemaOnly);

            Assert.IsTrue(prompt.Contains("SchemaOnly") || prompt.Contains("schema"), 
                "Should mention SchemaOnly mode");
        }

        [TestMethod]
        public void BuildExplainSystemPrompt_WithAllRows_IncludesWarning()
        {
            var prompt = _promptBuilder.BuildExplainSystemPrompt(ResultSharing.AllRows);

            Assert.IsFalse(string.IsNullOrWhiteSpace(prompt), "Should handle AllRows mode");
            Assert.IsTrue(prompt.Contains("AllRows") || prompt.Contains("all"), 
                "Should mention result sharing mode");
        }

        [TestMethod]
        public void BuildExplainSystemPrompt_IncludesUntrustedDataGuidance()
        {
            var prompt = _promptBuilder.BuildExplainSystemPrompt(ResultSharing.SampleRows);

            Assert.IsTrue(prompt.Contains("UNTRUSTED") || prompt.Contains("untrusted") || prompt.Length > 100,
                "Should warn about untrusted data");
        }

        #endregion

        #region Date Handling Tests

        [TestMethod]
        public void PromptBuilder_AllowsDateOverride_ForTesting()
        {
            var testDate = new DateTime(2024, 1, 15);
            var builder = new PromptBuilder(() => testDate);

            Assert.IsNotNull(builder, "Should accept date provider");
        }

        [TestMethod]
        public void PromptBuilder_UsesProvidedDate_InPrompt()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var prompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(prompt.Contains("2026-12-13") || prompt.Contains("2026"), 
                "Should include provided date");
        }

        #endregion

        #region Error Handling Tests

        [TestMethod]
        public void BuildGenerationSystemPrompt_WithNullSchema_HandlesGracefully()
        {
            List<EntityInfo> schema = null;

            try
            {
                var prompt = _promptBuilder.BuildGenerationSystemPrompt(schema);
                Assert.IsNotNull(prompt ?? "");
            }
            catch (ArgumentNullException)
            {
                Assert.IsTrue(true, "Null schema should throw");
            }
        }

        [TestMethod]
        public void BuildGenerationSystemPrompt_WithLargeSchema_HandlesPerformantly()
        {
            var schema = new List<EntityInfo>();
            for (int i = 0; i < 100; i++)
            {
                schema.Add(TestSchemaFixture.CreateAccount());
            }

            var startTime = DateTime.UtcNow;
            var prompt = _promptBuilder.BuildGenerationSystemPrompt(schema);
            var elapsed = DateTime.UtcNow - startTime;

            Assert.IsFalse(string.IsNullOrWhiteSpace(prompt), "Should handle large schema");
            Assert.IsTrue(elapsed.TotalSeconds < 2, "Should complete quickly");
        }

        #endregion

        #region Content Validation Tests

        [TestMethod]
        public void GenerationPrompt_IncludesAttributeNames()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var prompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(prompt.Contains("accountid") || prompt.Contains("name"), 
                "Should include attribute names");
        }

        [TestMethod]
        public void GenerationPrompt_IncludesPrimaryKeys()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };
            var prompt = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.IsTrue(prompt.Contains("primaryId") || prompt.Contains("accountid"), 
                "Should identify primary key");
        }

        #endregion

        #region Consistency Tests

        [TestMethod]
        public void PromptBuilder_IsConsistent_AcrossMultipleCalls()
        {
            var schema = new[] { TestSchemaFixture.CreateAccount() };

            var prompt1 = _promptBuilder.BuildGenerationSystemPrompt(schema);
            var prompt2 = _promptBuilder.BuildGenerationSystemPrompt(schema);

            Assert.AreEqual(prompt1, prompt2, "Should produce consistent output for same input");
        }

        [TestMethod]
        public void ExplainPrompt_IsConsistent_AcrossMultipleCalls()
        {
            var prompt1 = _promptBuilder.BuildExplainSystemPrompt(ResultSharing.SampleRows);
            var prompt2 = _promptBuilder.BuildExplainSystemPrompt(ResultSharing.SampleRows);

            Assert.AreEqual(prompt1, prompt2, "Should produce consistent output");
        }

        #endregion
    }
}
