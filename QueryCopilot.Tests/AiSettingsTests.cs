using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Infrastructure;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class AiSettingsTests
    {
        [TestMethod]
        public void AiSettings_DefaultConstructor_InitializesWithDefaults()
        {
            var settings = new AiSettings();

            Assert.IsNotNull(settings, "Settings should not be null");
            Assert.AreEqual(string.Empty, settings.ProtectedApiKey, "ProtectedApiKey should be empty by default");
            Assert.AreEqual(AiSettings.DefaultAnthropicBaseUrl, settings.BaseUrl, "BaseUrl should default to the Anthropic URL");
            Assert.AreEqual(string.Empty, settings.Model, "Model should be empty by default");
            Assert.AreEqual(string.Empty, settings.BusinessContext, "Business context should be empty by default");
            Assert.IsNull(settings.CustomRolePrompt, "A null custom prompt should select the built-in prompt");
        }

        [TestMethod]
        public void AiSettings_MaxTokens_CanBeSetAndRetrieved()
        {
            var settings = new AiSettings { MaxTokens = 2048 };
            Assert.AreEqual(2048, settings.MaxTokens);

            settings.MaxTokens = 1024;
            Assert.AreEqual(1024, settings.MaxTokens);

            settings.MaxTokens = 4096;
            Assert.AreEqual(4096, settings.MaxTokens);
        }

        [TestMethod]
        public void AiSettings_ProtectedApiKey_CanBeSetAndRetrieved()
        {
            var settings = new AiSettings();
            string testKey = "encrypted-key";

            settings.ProtectedApiKey = testKey;

            Assert.AreEqual(testKey, settings.ProtectedApiKey);
        }

        [TestMethod]
        public void AiSettings_BaseUrl_CanBeSetAndRetrieved()
        {
            var settings = new AiSettings();
            string testUrl = "https://api.example.com/v1";

            settings.BaseUrl = testUrl;

            Assert.AreEqual(testUrl, settings.BaseUrl);
        }

        [TestMethod]
        public void AiSettings_Model_CanBeSetAndRetrieved()
        {
            var settings = new AiSettings();
            string testModel = "gpt-4-turbo";

            settings.Model = testModel;

            Assert.AreEqual(testModel, settings.Model);
        }

        [TestMethod]
        public void AiSettings_ResultSharing_CanBeSetAndRetrieved()
        {
            var settings = new AiSettings
            {
                ResultSharing = ResultSharing.SampleRows
            };

            Assert.AreEqual(ResultSharing.SampleRows, settings.ResultSharing);
        }

        [TestMethod]
        public void AiSettings_Provider_CanBeSetAndRetrieved()
        {
            var settings = new AiSettings
            {
                Provider = AiSettings.ProviderOpenAiCompatible
            };

            Assert.AreEqual(AiSettings.ProviderOpenAiCompatible, settings.Provider);
        }

        [TestMethod]
        public void AiSettings_Clone_CreatesIndependentCopy()
        {
            var settings1 = new AiSettings { Model = "gpt-4", Provider = AiSettings.ProviderOpenAiCompatible };
            var settings2 = settings1.Clone();

            Assert.AreEqual("gpt-4", settings2.Model);
            Assert.AreEqual(AiSettings.ProviderOpenAiCompatible, settings2.Provider);

            settings1.BusinessContext = "Sales operations";
            settings1.CustomRolePrompt = "Custom {SCHEMA}";
            settings2 = settings1.Clone();
            Assert.AreEqual("Sales operations", settings2.BusinessContext);
            Assert.AreEqual("Custom {SCHEMA}", settings2.CustomRolePrompt);

            settings2.Model = "claude-3";
            Assert.AreEqual("gpt-4", settings1.Model, "Original should not change");
        }

        [TestMethod]
        public void AiSettings_MultipleInstances_AreIndependent()
        {
            var settings1 = new AiSettings { ProtectedApiKey = "key1", Model = "model1" };
            var settings2 = new AiSettings { ProtectedApiKey = "key2", Model = "model2" };

            Assert.AreEqual("key1", settings1.ProtectedApiKey);
            Assert.AreEqual("key2", settings2.ProtectedApiKey);
            Assert.AreEqual("model1", settings1.Model);
            Assert.AreEqual("model2", settings2.Model);
        }
    }
}
