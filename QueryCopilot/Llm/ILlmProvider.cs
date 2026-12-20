using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using QueryCopilot.Models;

namespace QueryCopilot.Llm
{
    /// <summary>
    /// Abstraction over an LLM chat-completion provider.
    /// </summary>
    public interface ILlmProvider
    {
        Task<string> CompleteAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct);
    }
}
