using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using QueryCopilot.Infrastructure;

namespace QueryCopilot.Services
{
    /// <summary>
    /// Represents a query result payload redacted according to the configured <see cref="ResultSharing"/> mode.
    /// </summary>
    public sealed class RedactedResultPayload
    {
        public ResultSharing SharingMode { get; set; }
        public IReadOnlyList<string> Columns { get; set; } = Array.Empty<string>();
        public int TotalRowCount { get; set; }
        public int RowsIncluded { get; set; }
        public bool WasCapped { get; set; }
        public int MaxRowsCap { get; set; }
        public string FormattedPayload { get; set; } = string.Empty;
    }

    /// <summary>
    /// Redacts and formats <see cref="QueryRunResult"/> rows before sending them to an LLM for explanation.
    /// </summary>
    public static class ResultRedactor
    {
        public static RedactedResultPayload Redact(
            QueryRunResult runResult,
            ResultSharing sharingMode,
            int maxRowsToSend)
        {
            if (runResult == null)
            {
                throw new ArgumentNullException(nameof(runResult));
            }

            DataTable table = runResult.Table ?? new DataTable();
            string[] columns = table.Columns
                .Cast<DataColumn>()
                .Select(c => c.ColumnName)
                .ToArray();

            int totalRows = runResult.RowCount > 0 ? runResult.RowCount : table.Rows.Count;
            int rowsToInclude = 0;

            if (sharingMode == ResultSharing.SampleRows)
            {
                int limit = maxRowsToSend > 0 ? maxRowsToSend : 20;
                rowsToInclude = Math.Min(table.Rows.Count, limit);
            }
            else if (sharingMode == ResultSharing.AllRows)
            {
                rowsToInclude = table.Rows.Count;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"ResultSharing mode: {sharingMode}");
            sb.AppendLine($"Total rows returned: {totalRows}");
            sb.AppendLine($"Rows included in payload: {rowsToInclude}");
            sb.AppendLine($"Was capped at MaxRowsFetched: {runResult.WasCapped}");
            if (runResult.WasCapped && runResult.MaxRowsCap > 0)
            {
                sb.AppendLine($"Row cap limit: {runResult.MaxRowsCap}");
            }

            sb.AppendLine($"Columns ({columns.Length}): {(columns.Length == 0 ? "(none)" : string.Join(", ", columns))}");

            if (rowsToInclude > 0 && columns.Length > 0)
            {
                var rowsArray = new JArray();
                for (int i = 0; i < rowsToInclude; i++)
                {
                    DataRow row = table.Rows[i];
                    var rowObj = new JObject();
                    foreach (string col in columns)
                    {
                        object val = row[col];
                        rowObj[col] = val == null || val == DBNull.Value
                            ? JValue.CreateNull()
                            : new JValue(val.ToString());
                    }

                    rowsArray.Add(rowObj);
                }

                sb.AppendLine();
                sb.AppendLine("BEGIN_UNTRUSTED_DATA");
                sb.AppendLine(rowsArray.ToString(Formatting.Indented));
                sb.AppendLine("END_UNTRUSTED_DATA");
            }
            else
            {
                sb.AppendLine();
                sb.AppendLine(sharingMode == ResultSharing.SchemaOnly
                    ? "No row values were shared because ResultSharing is set to SchemaOnly."
                    : "No rows were returned by the query.");
            }

            return new RedactedResultPayload
            {
                SharingMode = sharingMode,
                Columns = columns,
                TotalRowCount = totalRows,
                RowsIncluded = rowsToInclude,
                WasCapped = runResult.WasCapped,
                MaxRowsCap = runResult.MaxRowsCap,
                FormattedPayload = sb.ToString().Trim()
            };
        }
    }
}
