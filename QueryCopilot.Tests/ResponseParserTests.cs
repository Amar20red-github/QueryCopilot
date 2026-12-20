using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Models;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class ResponseParserTests
    {
        [TestMethod]
        public void TryParse_ValidBareJson_Succeeds()
        {
            string json = @"{
              ""status"": ""ok"",
              ""language"": ""fetchxml"",
              ""query"": ""<fetch top=\""5\""><entity name=\""account\""><attribute name=\""name\"" /></entity></fetch>"",
              ""explanation"": ""Returns top 5 accounts."",
              ""assumptions"": [""Used account name only""],
              ""clarifying_question"": """"
            }";

            bool ok = ResponseParser.TryParse(json, out GeneratedQuery result, out string error);

            Assert.IsTrue(ok, error);
            Assert.IsNull(error);
            Assert.IsNotNull(result);
            Assert.AreEqual("ok", result.Status);
            Assert.AreEqual("fetchxml", result.Language);
            Assert.IsTrue(result.Query.Contains("<fetch"));
            Assert.AreEqual("Returns top 5 accounts.", result.Explanation);
            Assert.AreEqual(1, result.Assumptions.Count);
        }

        [TestMethod]
        public void TryParse_CodeFenceAndProseWithBracesInsideString_ExtractsFirstBalancedJson()
        {
            string raw = "Here is the query you asked for:\r\n" +
                         "```json\r\n" +
                         "{\r\n" +
                         "  \"status\": \"ok\",\r\n" +
                         "  \"language\": \"fetchxml\",\r\n" +
                         "  \"query\": \"<fetch top='10'><entity name='account'><attribute name='name' /></entity></fetch>\",\r\n" +
                         "  \"explanation\": \"Matches {active} accounts safely.\",\r\n" +
                         "  \"assumptions\": [],\r\n" +
                         "  \"clarifying_question\": \"\"\r\n" +
                         "}\r\n" +
                         "```\r\n" +
                         "Let me know if you want extra columns.";

            bool ok = ResponseParser.TryParse(raw, out GeneratedQuery result, out string error);

            Assert.IsTrue(ok, error);
            Assert.AreEqual("ok", result.Status);
            Assert.AreEqual("Matches {active} accounts safely.", result.Explanation);
        }

        [TestMethod]
        public void TryParse_InfoStatus_AcceptsCodeFencesAndDoesNotRequireQuery()
        {
            string response = "Response:\n```json\n{ \"status\": \"info\", \"language\": \"fetchxml\", \"query\": \"\", \"explanation\": \"I can help with Dataverse queries.\" }\n```";

            bool ok = ResponseParser.TryParse(response, out GeneratedQuery parsed, out string error);

            Assert.IsTrue(ok, error);
            Assert.AreEqual("info", parsed.Status);
            Assert.AreEqual(string.Empty, parsed.Query);
            Assert.AreEqual("I can help with Dataverse queries.", parsed.Explanation);
        }

        [TestMethod]
        public void TryParse_ClarifyStatus_RequiresClarifyingQuestion()
        {
            string validClarify = @"{ ""status"": ""clarify"", ""clarifying_question"": ""Which table should I query?"" }";
            Assert.IsTrue(ResponseParser.TryParse(validClarify, out GeneratedQuery parsed, out _));
            Assert.AreEqual("clarify", parsed.Status);
            Assert.AreEqual("Which table should I query?", parsed.ClarifyingQuestion);

            string missingQuestion = @"{ ""status"": ""clarify"", ""clarifying_question"": """" }";
            Assert.IsFalse(ResponseParser.TryParse(missingQuestion, out _, out string err));
            Assert.IsTrue(err.Contains("clarifying_question"));
        }

        [TestMethod]
        public void TryParse_InvalidInputs_ReturnClearErrors()
        {
            Assert.IsFalse(ResponseParser.TryParse("", out _, out string emptyErr));
            Assert.IsTrue(emptyErr.Contains("empty"));

            Assert.IsFalse(ResponseParser.TryParse("plain prose without json", out _, out string noJsonErr));
            Assert.IsTrue(noJsonErr.Contains("No JSON object"));

            Assert.IsFalse(ResponseParser.TryParse(@"{ ""status"": ""ok"", ""language"": ""fetchxml"" }", out _, out string missingQueryErr));
            Assert.IsTrue(missingQueryErr.Contains("query"));

            Assert.IsFalse(ResponseParser.TryParse(@"{ ""status"": ""unknown"", ""language"": ""fetchxml"", ""query"": ""x"" }", out _, out string badStatusErr));
            Assert.IsTrue(badStatusErr.Contains("status"));
        }
    }
}
