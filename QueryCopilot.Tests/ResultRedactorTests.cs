using System;
using System.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Infrastructure;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class ResultRedactorTests
    {
        private static QueryRunResult CreateSampleRunResult(int rows, bool wasCapped = false, int cap = 5000)
        {
            var table = new DataTable();
            table.Columns.Add("name", typeof(string));
            table.Columns.Add("revenue", typeof(string));

            for (int i = 1; i <= rows; i++)
            {
                DataRow row = table.NewRow();
                row["name"] = $"Secret Customer {i}";
                row["revenue"] = $"${i * 1000}";
                table.Rows.Add(row);
            }

            return new QueryRunResult
            {
                Table = table,
                RowCount = rows,
                WasCapped = wasCapped,
                MaxRowsCap = cap
            };
        }

        [TestMethod]
        public void Redact_SchemaOnly_IncludesColumnsAndCountWithoutCellValues()
        {
            QueryRunResult result = CreateSampleRunResult(10);

            RedactedResultPayload payload = ResultRedactor.Redact(result, ResultSharing.SchemaOnly, maxRowsToSend: 5);

            Assert.AreEqual(ResultSharing.SchemaOnly, payload.SharingMode);
            Assert.AreEqual(10, payload.TotalRowCount);
            Assert.AreEqual(0, payload.RowsIncluded);
            Assert.AreEqual(2, payload.Columns.Count);
            Assert.IsFalse(payload.FormattedPayload.Contains("Secret Customer"));
            Assert.IsFalse(payload.FormattedPayload.Contains("BEGIN_UNTRUSTED_DATA"));
        }

        [TestMethod]
        public void Redact_SampleRows_RespectsMaxRowsToSendAndWrapsUntrustedMarkers()
        {
            QueryRunResult result = CreateSampleRunResult(10);

            RedactedResultPayload payload = ResultRedactor.Redact(result, ResultSharing.SampleRows, maxRowsToSend: 3);

            Assert.AreEqual(ResultSharing.SampleRows, payload.SharingMode);
            Assert.AreEqual(10, payload.TotalRowCount);
            Assert.AreEqual(3, payload.RowsIncluded);
            Assert.IsTrue(payload.FormattedPayload.Contains("BEGIN_UNTRUSTED_DATA"));
            Assert.IsTrue(payload.FormattedPayload.Contains("Secret Customer 1"));
            Assert.IsTrue(payload.FormattedPayload.Contains("Secret Customer 3"));
            Assert.IsFalse(payload.FormattedPayload.Contains("Secret Customer 4"));
        }

        [TestMethod]
        public void Redact_AllRowsWithCap_IncludesAllRowsAndCapMetadata()
        {
            QueryRunResult result = CreateSampleRunResult(5, wasCapped: true, cap: 5);

            RedactedResultPayload payload = ResultRedactor.Redact(result, ResultSharing.AllRows, maxRowsToSend: 2);

            Assert.AreEqual(ResultSharing.AllRows, payload.SharingMode);
            Assert.AreEqual(5, payload.RowsIncluded);
            Assert.IsTrue(payload.WasCapped);
            Assert.IsTrue(payload.FormattedPayload.Contains("Was capped at MaxRowsFetched: True"));
            Assert.IsTrue(payload.FormattedPayload.Contains("Secret Customer 5"));
        }
    }
}
