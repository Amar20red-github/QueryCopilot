using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using QueryCopilot.Infrastructure;
using QueryCopilot.Llm;
using QueryCopilot.Models;

namespace QueryCopilot.Services
{
    /// <summary>
    /// Represents the outcome of a single user prompt sent through <see cref="ChatOrchestrator"/>.
    /// </summary>
    public sealed class OrchestratorResult
    {
        public bool Success { get; set; }
        public bool IsClarification { get; set; }
        public bool IsInfo { get; set; }
        public bool IsSqlUnsupported { get; set; }
        public GeneratedQuery Generated { get; set; }
        public QueryRunResult DryRunResult { get; set; }
        public string LastQuery { get; set; } = string.Empty;
        public string ErrorMessage { get; set; } = string.Empty;
        public string Note { get; set; } = string.Empty;
        public int AttemptsUsed { get; set; }
        public IReadOnlyList<string> AttemptTrace { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> SelectedSchemaTables { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// Coordinates schema selection, prompt building, LLM calls, response parsing,
    /// FetchXML validation, and dry-run retries without any UI dependencies.
    /// </summary>
    public sealed class ChatOrchestrator
    {
        public const int MaxRetries = 3;

        private readonly ISchemaProvider _schemaProvider;
        private readonly IQueryExecutor _queryExecutor;
        private readonly PromptBuilder _promptBuilder;
        private readonly ILlmProvider _defaultLlmProvider;

        private readonly List<ChatTurn> _history = new List<ChatTurn>();
        private readonly HashSet<string> _conversationEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ChatOrchestrator(
            ISchemaProvider schemaProvider,
            IQueryExecutor queryExecutor,
            ILlmProvider defaultLlmProvider = null,
            PromptBuilder promptBuilder = null)
        {
            _schemaProvider = schemaProvider ?? throw new ArgumentNullException(nameof(schemaProvider));
            _queryExecutor = queryExecutor ?? throw new ArgumentNullException(nameof(queryExecutor));
            _defaultLlmProvider = defaultLlmProvider;
            _promptBuilder = promptBuilder ?? new PromptBuilder();
        }

        public IReadOnlyList<ChatTurn> History => _history.AsReadOnly();
        public IReadOnlyCollection<string> ConversationEntities => _conversationEntities.ToArray();

        public void NewChat()
        {
            _history.Clear();
            _conversationEntities.Clear();
        }

        public Task<OrchestratorResult> GenerateAsync(
            string userMessage,
            int schemaTableCount,
            CancellationToken ct)
        {
            return GenerateAsync(userMessage, _defaultLlmProvider, schemaTableCount, ct);
        }

        public Task<OrchestratorResult> GenerateAsync(
            string userMessage,
            ILlmProvider llmProvider,
            int schemaTableCount,
            CancellationToken ct)
        {
            return GenerateAsync(userMessage, llmProvider, schemaTableCount, null, null, ct);
        }

        public async Task<OrchestratorResult> GenerateAsync(
            string userMessage,
            ILlmProvider llmProvider,
            int schemaTableCount,
            AiSettings settings,
            string orgName,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(userMessage))
            {
                throw new ArgumentException("User message cannot be empty.", nameof(userMessage));
            }

            if (llmProvider == null)
            {
                throw new LlmException("LLM provider is not configured. Open Settings to configure a provider and model.");
            }

            string trimmedMessage = userMessage.Trim();
            IReadOnlyList<EntityInfo> schemaSlice = await _schemaProvider
                .SelectRelevantEntitiesAsync(trimmedMessage, _conversationEntities, schemaTableCount, ct)
                .ConfigureAwait(false);

            string[] selectedTables = schemaSlice.Select(e => e.LogicalName).ToArray();
            string systemPrompt = _promptBuilder.BuildSystemPrompt(settings, orgName, PromptBuilder.BuildSchemaText(schemaSlice));

            var attemptHistory = new List<ChatTurn>(_history.Count + 8);
            attemptHistory.AddRange(_history);
            attemptHistory.Add(new ChatTurn("user", trimmedMessage));

            var trace = new List<string>();
            GeneratedQuery lastParsed = null;
            string lastQuery = string.Empty;
            string lastError = string.Empty;

            int maxAttempts = 1 + MaxRetries;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                string rawReply = await llmProvider.CompleteAsync(systemPrompt, attemptHistory, ct).ConfigureAwait(false);

                if (!ResponseParser.TryParse(rawReply, out GeneratedQuery parsed, out string parseError))
                {
                    lastError = parseError;
                    trace.Add($"Attempt {attempt}: JSON parse failed - {parseError}");

                    if (attempt < maxAttempts)
                    {
                        attemptHistory.Add(new ChatTurn("assistant", rawReply));
                        attemptHistory.Add(new ChatTurn(
                            "user",
                            $"Your previous response could not be parsed: {parseError} Please re-send valid JSON only matching the required schema."));
                    }

                    continue;
                }

                lastParsed = parsed;
                if (!string.IsNullOrWhiteSpace(parsed.Query))
                {
                    lastQuery = parsed.Query;
                }

                if (string.Equals(parsed.Status, "clarify", StringComparison.OrdinalIgnoreCase))
                {
                    trace.Add($"Attempt {attempt}: Model asked a clarifying question.");
                    _history.Add(new ChatTurn("user", trimmedMessage));
                    _history.Add(new ChatTurn("assistant", rawReply));

                    return new OrchestratorResult
                    {
                        Success = true,
                        IsClarification = true,
                        Generated = parsed,
                        AttemptsUsed = attempt,
                        AttemptTrace = trace.ToArray(),
                        SelectedSchemaTables = selectedTables
                    };
                }

                if (string.Equals(parsed.Status, "info", StringComparison.OrdinalIgnoreCase))
                {
                    trace.Add($"Attempt {attempt}: Model returned an informational response.");
                    _history.Add(new ChatTurn("user", trimmedMessage));
                    _history.Add(new ChatTurn("assistant", rawReply));

                    return new OrchestratorResult
                    {
                        Success = true,
                        IsInfo = true,
                        Generated = parsed,
                        AttemptsUsed = attempt,
                        AttemptTrace = trace.ToArray(),
                        SelectedSchemaTables = selectedTables
                    };
                }

                if (string.Equals(parsed.Language, "sql", StringComparison.OrdinalIgnoreCase))
                {
                    trace.Add($"Attempt {attempt}: Model returned SQL (execution not supported in this phase).");
                    _history.Add(new ChatTurn("user", trimmedMessage));
                    _history.Add(new ChatTurn("assistant", rawReply));

                    return new OrchestratorResult
                    {
                        Success = true,
                        IsSqlUnsupported = true,
                        Generated = parsed,
                        LastQuery = parsed.Query,
                        Note = "SQL was generated, but SQL execution is not supported in this phase.",
                        AttemptsUsed = attempt,
                        AttemptTrace = trace.ToArray(),
                        SelectedSchemaTables = selectedTables
                    };
                }

                IReadOnlyList<string> problems = await _queryExecutor.ValidateAsync(parsed.Query, ct).ConfigureAwait(false);
                if (problems != null && problems.Count > 0)
                {
                    lastError = "Validation failed:" + Environment.NewLine + "- " + string.Join(Environment.NewLine + "- ", problems);
                    trace.Add($"Attempt {attempt}: Validation failed ({problems.Count} problem(s)) - {string.Join("; ", problems)}");

                    if (attempt < maxAttempts)
                    {
                        attemptHistory.Add(new ChatTurn("assistant", rawReply));
                        attemptHistory.Add(new ChatTurn(
                            "user",
                            $"The FetchXML query you generated failed validation with these exact errors:\n{lastError}\nFix the FetchXML using only valid schema tables/columns and reply with valid JSON only."));
                    }

                    continue;
                }

                try
                {
                    QueryRunResult dryRun = await _queryExecutor.DryRunAsync(parsed.Query, ct).ConfigureAwait(false);
                    trace.Add($"Attempt {attempt}: Validation and dry run succeeded ({dryRun.FormatRowCountLabel()}).");

                    foreach (string entityName in ExtractEntityNames(parsed.Query))
                    {
                        _conversationEntities.Add(entityName);
                    }

                    _history.Add(new ChatTurn("user", trimmedMessage));
                    _history.Add(new ChatTurn("assistant", rawReply));

                    return new OrchestratorResult
                    {
                        Success = true,
                        Generated = parsed,
                        DryRunResult = dryRun,
                        LastQuery = parsed.Query,
                        AttemptsUsed = attempt,
                        AttemptTrace = trace.ToArray(),
                        SelectedSchemaTables = selectedTables
                    };
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    trace.Add($"Attempt {attempt}: Dry run failed - {ex.Message}");

                    if (attempt < maxAttempts)
                    {
                        attemptHistory.Add(new ChatTurn("assistant", rawReply));
                        attemptHistory.Add(new ChatTurn(
                            "user",
                            $"Dry-run execution against Dataverse failed with this exact error:\n{ex.Message}\nFix the FetchXML and reply with valid JSON only."));
                    }
                }
            }

            return new OrchestratorResult
            {
                Success = false,
                Generated = lastParsed,
                LastQuery = lastQuery,
                ErrorMessage = string.IsNullOrWhiteSpace(lastError)
                    ? "Failed to produce a valid, runnable query."
                    : lastError,
                AttemptsUsed = maxAttempts,
                AttemptTrace = trace.ToArray(),
                SelectedSchemaTables = selectedTables
            };
        }

        public Task<string> ExplainAsync(
            string queryText,
            QueryRunResult runResult,
            AiSettings settings,
            CancellationToken ct)
        {
            return ExplainAsync(queryText, runResult, settings, _defaultLlmProvider, ct);
        }

        public async Task<string> ExplainAsync(
            string queryText,
            QueryRunResult runResult,
            AiSettings settings,
            ILlmProvider llmProvider,
            CancellationToken ct)
        {
            if (runResult == null)
            {
                throw new ArgumentNullException(nameof(runResult));
            }

            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            if (llmProvider == null)
            {
                throw new LlmException("LLM provider is not configured. Open Settings to configure a provider and model.");
            }

            ct.ThrowIfCancellationRequested();

            RedactedResultPayload redacted = ResultRedactor.Redact(
                runResult,
                settings.ResultSharing,
                settings.MaxRowsToSend);

            string systemPrompt = _promptBuilder.BuildExplainSystemPrompt(redacted.SharingMode);

            var userPrompt = new StringBuilder();
            userPrompt.AppendLine("Please explain the following Dataverse query and its returned results.");
            userPrompt.AppendLine();
            userPrompt.AppendLine("QUERY:");
            userPrompt.AppendLine(string.IsNullOrWhiteSpace(queryText) ? runResult.ExecutedFetchXml : queryText.Trim());
            userPrompt.AppendLine();
            userPrompt.AppendLine("RESULTS:");
            userPrompt.AppendLine(redacted.FormattedPayload);

            string explanation = await llmProvider
                .CompleteAsync(systemPrompt, new[] { new ChatTurn("user", userPrompt.ToString()) }, ct)
                .ConfigureAwait(false);

            string capNote = redacted.WasCapped ? $", capped at {redacted.MaxRowsCap}" : string.Empty;
            string sharingHeader = $"[ResultSharing: {redacted.SharingMode} | {redacted.RowsIncluded} of {redacted.TotalRowCount} row(s) shared{capNote}]";

            return $"{sharingHeader}{Environment.NewLine}{Environment.NewLine}{explanation?.Trim()}";
        }

        private static IEnumerable<string> ExtractEntityNames(string fetchXml)
        {
            if (string.IsNullOrWhiteSpace(fetchXml))
            {
                return Array.Empty<string>();
            }

            try
            {
                XDocument doc = XDocument.Parse(fetchXml);
                return doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(e.Name.LocalName, "link-entity", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Attributes()
                        .FirstOrDefault(a => string.Equals(a.Name.LocalName, "name", StringComparison.OrdinalIgnoreCase))
                        ?.Value?.Trim())
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (XmlException)
            {
                return Array.Empty<string>();
            }
        }
    }
}
