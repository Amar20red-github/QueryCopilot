using System;

namespace QueryCopilot.Infrastructure
{
    /// <summary>
    /// Controls how much query result data may be sent to the LLM during the Explain step.
    /// </summary>
    public enum ResultSharing
    {
        SchemaOnly = 0,
        SampleRows = 1,
        AllRows = 2
    }

    /// <summary>
    /// Persisted plugin configuration for LLM connection, privacy, and query limits.
    /// </summary>
    public class AiSettings
    {
        public const string ProviderAnthropic = "Anthropic";
        public const string ProviderOpenAiCompatible = "OpenAICompatible";

        public const string DefaultAnthropicBaseUrl = "https://api.anthropic.com";
        public const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";

        public string Provider { get; set; } = ProviderAnthropic;
        public string BaseUrl { get; set; } = DefaultAnthropicBaseUrl;
        public string Model { get; set; } = string.Empty;
        public string ProtectedApiKey { get; set; } = string.Empty;
        public int MaxTokens { get; set; } = 2048;
        public ResultSharing ResultSharing { get; set; } = ResultSharing.SchemaOnly;
        public int MaxRowsToSend { get; set; } = 20;
        public int MaxRowsFetched { get; set; } = 5000;
        public int SchemaTableCount { get; set; } = 8;
        public bool HasSeenSchemaNotice { get; set; }
        public string BusinessContext { get; set; } = string.Empty;
        public string CustomRolePrompt { get; set; }

        public AiSettings Clone()
        {
            return new AiSettings
            {
                Provider = Provider,
                BaseUrl = BaseUrl,
                Model = Model,
                ProtectedApiKey = ProtectedApiKey,
                MaxTokens = MaxTokens,
                ResultSharing = ResultSharing,
                MaxRowsToSend = MaxRowsToSend,
                MaxRowsFetched = MaxRowsFetched,
                SchemaTableCount = SchemaTableCount,
                HasSeenSchemaNotice = HasSeenSchemaNotice,
                BusinessContext = BusinessContext,
                CustomRolePrompt = CustomRolePrompt
            };
        }

        public static string GetDefaultBaseUrl(string provider)
        {
            return string.Equals(provider, ProviderOpenAiCompatible, StringComparison.OrdinalIgnoreCase)
                ? DefaultOpenAiBaseUrl
                : DefaultAnthropicBaseUrl;
        }
    }
}
