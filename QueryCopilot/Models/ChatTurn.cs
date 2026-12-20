namespace QueryCopilot.Models
{
    /// <summary>
    /// Represents a single turn in the chat conversation history.
    /// </summary>
    public sealed class ChatTurn
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;

        public ChatTurn()
        {
        }

        public ChatTurn(string role, string content)
        {
            Role = role ?? string.Empty;
            Content = content ?? string.Empty;
        }
    }
}
