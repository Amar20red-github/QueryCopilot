using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QueryCopilot.Models;

namespace QueryCopilot.Services
{
    /// <summary>
    /// Extracts and validates the JSON contract from raw LLM responses.
    /// </summary>
    public static class ResponseParser
    {
        public static bool TryParse(string rawResponse, out GeneratedQuery result, out string error)
        {
            result = null;

            if (string.IsNullOrWhiteSpace(rawResponse))
            {
                error = "The model returned an empty response.";
                return false;
            }

            JObject obj = null;
            string lastJsonError = null;

            foreach (string candidate in ExtractBalancedJsonObjects(rawResponse))
            {
                try
                {
                    obj = JObject.Parse(candidate);
                    break;
                }
                catch (JsonException ex)
                {
                    lastJsonError = ex.Message;
                }
            }

            if (obj == null)
            {
                error = string.IsNullOrWhiteSpace(lastJsonError)
                    ? "No JSON object was found in the model's response."
                    : $"Could not parse JSON object from the model's response: {lastJsonError}";
                return false;
            }

            string status = obj["status"]?.ToString()?.Trim().ToLowerInvariant();
            if (status != "ok" && status != "clarify" && status != "info")
            {
                error = "JSON field 'status' must be \"ok\", \"clarify\", or \"info\".";
                return false;
            }

            string language = obj["language"]?.ToString()?.Trim().ToLowerInvariant() ?? string.Empty;
            string query = obj["query"]?.ToString()?.Trim() ?? string.Empty;
            string explanation = obj["explanation"]?.ToString()?.Trim() ?? string.Empty;
            string clarifyingQuestion = obj["clarifying_question"]?.ToString()?.Trim() ?? string.Empty;

            var assumptions = new List<string>();
            if (obj["assumptions"] is JArray assumptionsArray)
            {
                foreach (JToken item in assumptionsArray)
                {
                    string text = item?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        assumptions.Add(text);
                    }
                }
            }

            if (status == "info")
            {
                if (string.IsNullOrWhiteSpace(explanation))
                {
                    error = "JSON field 'explanation' is required when status is \"info\".";
                    return false;
                }

                result = new GeneratedQuery
                {
                    Status = "info",
                    Language = "fetchxml",
                    Query = string.Empty,
                    Explanation = explanation,
                    Assumptions = assumptions.ToArray(),
                    ClarifyingQuestion = string.Empty
                };
                error = null;
                return true;
            }

            if (status == "clarify")
            {
                if (string.IsNullOrWhiteSpace(clarifyingQuestion))
                {
                    error = "JSON field 'clarifying_question' is required when status is \"clarify\".";
                    return false;
                }

                result = new GeneratedQuery
                {
                    Status = "clarify",
                    Language = string.IsNullOrWhiteSpace(language) ? "fetchxml" : language,
                    Query = query,
                    Explanation = explanation,
                    Assumptions = assumptions.ToArray(),
                    ClarifyingQuestion = clarifyingQuestion
                };
                error = null;
                return true;
            }

            if (language != "fetchxml" && language != "sql")
            {
                error = "JSON field 'language' must be \"fetchxml\" or \"sql\" when status is \"ok\".";
                return false;
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                error = "JSON field 'query' is required when status is \"ok\".";
                return false;
            }

            result = new GeneratedQuery
            {
                Status = "ok",
                Language = language,
                Query = query,
                Explanation = explanation,
                Assumptions = assumptions.ToArray(),
                ClarifyingQuestion = clarifyingQuestion
            };
            error = null;
            return true;
        }

        private static IEnumerable<string> ExtractBalancedJsonObjects(string text)
        {
            int index = 0;
            while (index < text.Length)
            {
                int start = text.IndexOf('{', index);
                if (start < 0)
                {
                    yield break;
                }

                int depth = 0;
                bool inString = false;
                bool escaped = false;
                int end = -1;

                for (int i = start; i < text.Length; i++)
                {
                    char c = text[i];

                    if (inString)
                    {
                        if (escaped)
                        {
                            escaped = false;
                        }
                        else if (c == '\\')
                        {
                            escaped = true;
                        }
                        else if (c == '"')
                        {
                            inString = false;
                        }

                        continue;
                    }

                    if (c == '"')
                    {
                        inString = true;
                    }
                    else if (c == '{')
                    {
                        depth++;
                    }
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            end = i;
                            break;
                        }
                    }
                }

                if (end >= start)
                {
                    yield return text.Substring(start, end - start + 1);
                    index = end + 1;
                }
                else
                {
                    yield break;
                }
            }
        }
    }
}
