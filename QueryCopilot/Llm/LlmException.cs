using System;
using System.Net;

namespace QueryCopilot.Llm
{
    /// <summary>
    /// Represents a sanitized, user-facing error returned while communicating with an LLM provider.
    /// </summary>
    public class LlmException : Exception
    {
        public HttpStatusCode? StatusCode { get; }

        public LlmException(string message)
            : base(message)
        {
        }

        public LlmException(string message, HttpStatusCode? statusCode)
            : base(message)
        {
            StatusCode = statusCode;
        }

        public LlmException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public LlmException(string message, HttpStatusCode? statusCode, Exception innerException)
            : base(message, innerException)
        {
            StatusCode = statusCode;
        }
    }
}
