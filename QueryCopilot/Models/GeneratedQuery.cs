using System;
using System.Collections.Generic;

namespace QueryCopilot.Models
{
    /// <summary>
    /// Structured JSON response returned by the LLM for a query generation turn.
    /// </summary>
    public sealed class GeneratedQuery
    {
        public string Status { get; set; } = string.Empty;
        public string Language { get; set; } = string.Empty;
        public string Query { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
        public IReadOnlyList<string> Assumptions { get; set; } = Array.Empty<string>();
        public string ClarifyingQuestion { get; set; } = string.Empty;
    }
}
