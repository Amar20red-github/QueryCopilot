using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    /// <summary>
    /// Execution, paging, aggregate, error-path and result-formatting tests for
    /// QueryRunner. Schema validation itself is covered by QueryRunnerValidationTests.
    /// </summary>
    [TestClass]
    public class QueryRunnerTests
    {
        private FakeSchemaProvider _schema;

        private const string AccountXml =
            "<fetch><entity name=\"account\"><attribute name=\"name\" /><attribute name=\"revenue\" /></entity></fetch>";

        [TestInitialize]
        public void Setup()
        {
            _schema = new FakeSchemaProvider(
                TestSchemaFixture.CreateAccount(),
                TestSchemaFixture.CreateContact());
        }

        private static Entity Account(string name)
        {
            var e = new Entity("account", Guid.NewGuid());
            e["name"] = name;
            return e;
        }

        private static EntityCollection Page(bool moreRecords, string cookie, params Entity[] entities)
        {
            var col = new EntityCollection();
            foreach (Entity e in entities)
            {
                col.Entities.Add(e);
            }

            col.MoreRecords = moreRecords;
            col.PagingCookie = cookie;
            return col;
        }

        // ---------- Construction / connection state ----------

        [TestMethod]
        public void Constructor_NullSchema_Throws()
        {
            Assert.ThrowsException<ArgumentNullException>(() => new QueryRunner(null));
            Assert.ThrowsException<ArgumentNullException>(() =>
                new QueryRunner(null, fetch => new EntityCollection()));
        }

        [TestMethod]
        public void Constructor_NullExecutor_Throws()
        {
            Assert.ThrowsException<ArgumentNullException>(() =>
                new QueryRunner(_schema, (Func<FetchExpression, EntityCollection>)null));
        }

        [TestMethod]
        public async Task RunAsync_NotConnected_ThrowsInvalidOperation()
        {
            var runner = new QueryRunner(_schema);
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.RunAsync(AccountXml, 100, CancellationToken.None));
            StringAssert.Contains(ex.Message, "Not connected");
        }

        [TestMethod]
        public async Task DryRunAsync_NotConnected_ThrowsInvalidOperation()
        {
            var runner = new QueryRunner(_schema);
            runner.SetService(null);
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.DryRunAsync(AccountXml, CancellationToken.None));
            StringAssert.Contains(ex.Message, "Not connected");
        }

        // ---------- Invalid input ----------

        [TestMethod]
        public async Task RunAsync_EmptyXml_Throws()
        {
            var runner = new QueryRunner(_schema, fetch => new EntityCollection());
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.RunAsync("  ", 100, CancellationToken.None));
            StringAssert.Contains(ex.Message, "FetchXML query is empty");
        }

        [TestMethod]
        public async Task RunAsync_MalformedXml_ThrowsWithInner()
        {
            var runner = new QueryRunner(_schema, fetch => new EntityCollection());
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.RunAsync("<fetch><entity>", 100, CancellationToken.None));
            StringAssert.Contains(ex.Message, "Invalid FetchXML XML");
            Assert.IsNotNull(ex.InnerException);
        }

        [TestMethod]
        public async Task DryRunAsync_WrongRoot_Throws()
        {
            var runner = new QueryRunner(_schema, fetch => new EntityCollection());
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.DryRunAsync("<query />", CancellationToken.None));
            StringAssert.Contains(ex.Message, "Root XML element must be <fetch>");
        }

        // ---------- Dry run ----------

        [TestMethod]
        public async Task DryRunAsync_NonAggregate_SetsTopOneAndStripsPaging()
        {
            string executed = null;
            var runner = new QueryRunner(_schema, fetch =>
            {
                executed = fetch.Query;
                return Page(false, null, Account("Contoso"));
            });

            string xml = "<fetch count=\"50\" page=\"3\" paging-cookie=\"abc\">" +
                         "<entity name=\"account\"><attribute name=\"name\" /></entity></fetch>";
            QueryRunResult result = await runner.DryRunAsync(xml, CancellationToken.None);

            StringAssert.Contains(executed, "top=\"1\"");
            Assert.IsFalse(executed.Contains("count="));
            Assert.IsFalse(executed.Contains("page="));
            Assert.IsFalse(executed.Contains("paging-cookie"));
            Assert.AreEqual(1, result.RowCount);
            Assert.AreEqual(1, result.MaxRowsCap);
            Assert.IsFalse(result.IsAggregate);
            Assert.IsFalse(result.WasCapped);
            Assert.AreEqual(executed, result.ExecutedFetchXml);
            Assert.AreEqual("Contoso", result.Table.Rows[0]["name"]);
        }

        [TestMethod]
        public async Task DryRunAsync_Aggregate_RunsQueryUnchanged()
        {
            string executed = null;
            var runner = new QueryRunner(_schema, fetch =>
            {
                executed = fetch.Query;
                var e = new Entity("account");
                e["total"] = new AliasedValue("account", "accountid", 42);
                return Page(false, null, e);
            });

            string xml = "<fetch aggregate=\"true\"><entity name=\"account\">" +
                         "<attribute name=\"accountid\" aggregate=\"count\" alias=\"total\" /></entity></fetch>";
            QueryRunResult result = await runner.DryRunAsync(xml, CancellationToken.None);

            Assert.AreEqual(xml, executed);
            Assert.IsTrue(result.IsAggregate);
            Assert.AreEqual(0, result.MaxRowsCap);
            Assert.AreEqual(1, result.RowCount);
            Assert.AreEqual("42", result.Table.Rows[0]["total"]);
        }

        [TestMethod]
        public async Task DryRunAsync_NullCollection_ReturnsEmptyTableWithExpectedColumns()
        {
            var runner = new QueryRunner(_schema, fetch => null);
            QueryRunResult result = await runner.DryRunAsync(AccountXml, CancellationToken.None);

            Assert.AreEqual(0, result.RowCount);
            Assert.IsTrue(result.Table.Columns.Contains("name"));
            Assert.IsTrue(result.Table.Columns.Contains("revenue"));
        }

        // ---------- Run: top / aggregate / paging ----------

        [TestMethod]
        public async Task RunAsync_TopWithinCap_SingleCallWithOriginalXml()
        {
            int calls = 0;
            string executed = null;
            var runner = new QueryRunner(_schema, fetch =>
            {
                calls++;
                executed = fetch.Query;
                return Page(false, null, Account("A"), Account("B"));
            });

            string xml = "<fetch top=\"10\"><entity name=\"account\"><attribute name=\"name\" /></entity></fetch>";
            QueryRunResult result = await runner.RunAsync(xml, 100, CancellationToken.None);

            Assert.AreEqual(1, calls);
            Assert.AreEqual(xml, executed);
            Assert.AreEqual(2, result.RowCount);
            Assert.IsFalse(result.WasCapped);
            Assert.AreEqual(100, result.MaxRowsCap);
        }

        [TestMethod]
        public async Task RunAsync_TopExceedsCap_SwitchesToCappedPaging()
        {
            var executedQueries = new List<string>();
            var runner = new QueryRunner(_schema, fetch =>
            {
                executedQueries.Add(fetch.Query);
                return Page(true, "cookie-1", Account("A"), Account("B"), Account("C"));
            });

            string xml = "<fetch top=\"1000\"><entity name=\"account\"><attribute name=\"name\" /></entity></fetch>";
            QueryRunResult result = await runner.RunAsync(xml, 3, CancellationToken.None);

            Assert.AreEqual(1, executedQueries.Count);
            Assert.IsFalse(executedQueries[0].Contains("top="));
            StringAssert.Contains(executedQueries[0], "count=\"3\"");
            StringAssert.Contains(executedQueries[0], "page=\"1\"");
            Assert.AreEqual(3, result.RowCount);
            Assert.IsTrue(result.WasCapped);
            Assert.AreEqual(3, result.MaxRowsCap);
        }

        [TestMethod]
        public async Task RunAsync_Paging_FollowsCookieUntilNoMoreRecords()
        {
            var executedQueries = new List<string>();
            int call = 0;
            var runner = new QueryRunner(_schema, fetch =>
            {
                executedQueries.Add(fetch.Query);
                call++;
                return call == 1
                    ? Page(true, "cookie-1", Account("A"), Account("B"))
                    : Page(false, null, Account("C"));
            });

            QueryRunResult result = await runner.RunAsync(AccountXml, 100, CancellationToken.None);

            Assert.AreEqual(2, call);
            StringAssert.Contains(executedQueries[0], "page=\"1\"");
            Assert.IsFalse(executedQueries[0].Contains("paging-cookie"));
            StringAssert.Contains(executedQueries[1], "page=\"2\"");
            StringAssert.Contains(executedQueries[1], "paging-cookie=\"cookie-1\"");
            Assert.AreEqual(3, result.RowCount);
            Assert.IsFalse(result.WasCapped);
            Assert.AreEqual("C", result.Table.Rows[2]["name"]);
        }

        [TestMethod]
        public async Task RunAsync_Paging_MoreRecordsButNoCookie_Stops()
        {
            int calls = 0;
            var runner = new QueryRunner(_schema, fetch =>
            {
                calls++;
                return Page(true, null, Account("A"));
            });

            QueryRunResult result = await runner.RunAsync(AccountXml, 100, CancellationToken.None);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(1, result.RowCount);
            Assert.IsFalse(result.WasCapped);
        }

        [TestMethod]
        public async Task RunAsync_Paging_EmptyPage_Stops()
        {
            int calls = 0;
            var runner = new QueryRunner(_schema, fetch =>
            {
                calls++;
                return Page(true, "cookie-1");
            });

            QueryRunResult result = await runner.RunAsync(AccountXml, 100, CancellationToken.None);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(0, result.RowCount);
        }

        [TestMethod]
        public async Task RunAsync_NonPositiveMaxRows_DefaultsToDataversePageSize()
        {
            string executed = null;
            var runner = new QueryRunner(_schema, fetch =>
            {
                executed = fetch.Query;
                return Page(false, null, Account("A"));
            });

            QueryRunResult result = await runner.RunAsync(AccountXml, 0, CancellationToken.None);
            StringAssert.Contains(executed, "count=\"5000\"");
            Assert.AreEqual(5000, result.MaxRowsCap);
        }

        [TestMethod]
        public async Task RunAsync_Aggregate_SingleCallAndFlagged()
        {
            int calls = 0;
            var runner = new QueryRunner(_schema, fetch =>
            {
                calls++;
                var e = new Entity("account");
                e["industry"] = new AliasedValue("account", "industrycode", new OptionSetValue(1));
                e.FormattedValues["industry"] = "Accounting";
                e["total"] = new AliasedValue("account", "accountid", 7);
                return Page(false, null, e);
            });

            string xml = "<fetch aggregate=\"1\"><entity name=\"account\">" +
                         "<attribute name=\"industrycode\" groupby=\"true\" alias=\"industry\" />" +
                         "<attribute name=\"accountid\" aggregate=\"count\" alias=\"total\" /></entity></fetch>";
            QueryRunResult result = await runner.RunAsync(xml, 100, CancellationToken.None);

            Assert.AreEqual(1, calls);
            Assert.IsTrue(result.IsAggregate);
            Assert.IsFalse(result.WasCapped);
            Assert.AreEqual(xml, result.ExecutedFetchXml);
            Assert.AreEqual("Accounting", result.Table.Rows[0]["industry"]);
            Assert.AreEqual("7", result.Table.Rows[0]["total"]);
        }

        [TestMethod]
        public async Task RunAsync_LinkEntityColumns_UseAliasPrefixAndExpectedOrder()
        {
            var runner = new QueryRunner(_schema, fetch =>
            {
                var e = Account("Contoso");
                e["pc.fullname"] = new AliasedValue("contact", "fullname", "Jane Doe");
                return Page(false, null, e);
            });

            string xml = "<fetch top=\"5\"><entity name=\"account\"><attribute name=\"name\" />" +
                         "<link-entity name=\"contact\" from=\"contactid\" to=\"primarycontactid\" alias=\"pc\">" +
                         "<attribute name=\"fullname\" /></link-entity></entity></fetch>";
            QueryRunResult result = await runner.RunAsync(xml, 100, CancellationToken.None);

            Assert.AreEqual("name", result.Table.Columns[0].ColumnName);
            Assert.AreEqual("pc.fullname", result.Table.Columns[1].ColumnName);
            Assert.AreEqual("Jane Doe", result.Table.Rows[0]["pc.fullname"]);
        }

        // ---------- Run: errors & cancellation ----------

        [TestMethod]
        public async Task RunAsync_ExecutorThrows_WrappedAsInvalidOperationWithInner()
        {
            var boom = new InvalidOperationException("Dataverse said no");
            var runner = new QueryRunner(_schema, fetch => throw boom);

            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.RunAsync(AccountXml, 100, CancellationToken.None));
            Assert.AreEqual("Dataverse said no", ex.Message);
            Assert.AreSame(boom, ex.InnerException);
        }

        [TestMethod]
        public async Task RunAsync_AggregateLimitError_AddsGuidance()
        {
            var runner = new QueryRunner(_schema, fetch =>
                throw new InvalidOperationException("AggregateQueryRecordLimit exceeded"));

            string xml = "<fetch aggregate=\"true\"><entity name=\"account\">" +
                         "<attribute name=\"accountid\" aggregate=\"count\" alias=\"total\" /></entity></fetch>";
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.RunAsync(xml, 100, CancellationToken.None));
            StringAssert.Contains(ex.Message, "50,000-record limit");
            StringAssert.Contains(ex.Message, "narrower filter");
        }

        [TestMethod]
        public async Task RunAsync_AggregateOtherError_AddsLimitNote()
        {
            var runner = new QueryRunner(_schema, fetch =>
                throw new InvalidOperationException("some aggregate failure"));

            string xml = "<fetch aggregate=\"true\"><entity name=\"account\">" +
                         "<attribute name=\"accountid\" aggregate=\"count\" alias=\"total\" /></entity></fetch>";
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                runner.RunAsync(xml, 100, CancellationToken.None));
            StringAssert.Contains(ex.Message, "some aggregate failure");
            StringAssert.Contains(ex.Message, "cannot process more than 50,000");
        }

        [TestMethod]
        public async Task RunAsync_PreCancelledToken_ThrowsOperationCanceled()
        {
            var runner = new QueryRunner(_schema, fetch => Page(false, null, Account("A")));
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
                    runner.RunAsync(AccountXml, 100, cts.Token));
            }
        }

        // ---------- QueryRunResult label ----------

        [TestMethod]
        public void FormatRowCountLabel_CoversZeroOneManyAndCapped()
        {
            Assert.AreEqual("0 rows", new QueryRunResult { RowCount = 0 }.FormatRowCountLabel());
            Assert.AreEqual("1 row", new QueryRunResult { RowCount = 1 }.FormatRowCountLabel());
            Assert.AreEqual("25 rows", new QueryRunResult { RowCount = 25 }.FormatRowCountLabel());
            Assert.AreEqual("5000 rows (capped at 5000)",
                new QueryRunResult { RowCount = 5000, WasCapped = true, MaxRowsCap = 5000 }.FormatRowCountLabel());
        }

        // ---------- BuildDataTable formatting ----------

        [TestMethod]
        public void BuildDataTable_NullOrEmptyEntities_ReturnsPreferredColumnsOnly()
        {
            DataTable fromNull = QueryRunner.BuildDataTable(null, new[] { "name", "revenue" });
            Assert.AreEqual(2, fromNull.Columns.Count);
            Assert.AreEqual(0, fromNull.Rows.Count);

            DataTable fromEmpty = QueryRunner.BuildDataTable(new List<Entity>());
            Assert.AreEqual(0, fromEmpty.Columns.Count);
            Assert.AreEqual(0, fromEmpty.Rows.Count);
        }

        [TestMethod]
        public void BuildDataTable_FormatsAllAttributeTypes()
        {
            var id = Guid.NewGuid();
            var e = new Entity("account", id);
            e["name"] = "Contoso";
            e.FormattedValues["name"] = "SHOULD BE IGNORED FOR STRINGS";
            e["statecode"] = new OptionSetValue(0); // no formatted value
            e["industrycode"] = new OptionSetValue(1);
            e.FormattedValues["industrycode"] = "Accounting";
            e["tags"] = new OptionSetValueCollection { new OptionSetValue(1), new OptionSetValue(2) };
            e["primarycontactid"] = new EntityReference("contact", Guid.NewGuid()) { Name = "Jane Doe" };
            e["ownerid"] = new EntityReference("systemuser", id); // no name -> id
            e["revenue"] = new Money(1234.5m);
            e["createdon"] = new DateTime(2026, 12, 20, 10, 30, 0);
            e["isactive"] = true;
            e["employees"] = 250;
            e.FormattedValues["employees"] = "250 people";
            e["pc.fullname"] = new AliasedValue("contact", "fullname", "Jane Doe");
            e["emptyvalue"] = null;

            DataTable table = QueryRunner.BuildDataTable(new[] { e }, new[] { "name", "missingcolumn" });

            Assert.AreEqual(1, table.Rows.Count);
            DataRow row = table.Rows[0];
            Assert.AreEqual("name", table.Columns[0].ColumnName);
            Assert.AreEqual("missingcolumn", table.Columns[1].ColumnName);
            Assert.AreEqual(DBNull.Value, row["missingcolumn"]);
            Assert.AreEqual("Contoso", row["name"]);
            Assert.AreEqual("0", row["statecode"]);
            Assert.AreEqual("Accounting", row["industrycode"]);
            Assert.AreEqual("1; 2", row["tags"]);
            Assert.AreEqual("Jane Doe", row["primarycontactid"]);
            Assert.AreEqual(id.ToString(), row["ownerid"]);
            Assert.AreEqual("1234.5", row["revenue"]);
            Assert.AreEqual("2026-12-20 10:30:00", row["createdon"]);
            Assert.AreEqual("True", row["isactive"]);
            Assert.AreEqual("250 people", row["employees"]);
            Assert.AreEqual("Jane Doe", row["pc.fullname"]);
            Assert.AreEqual(DBNull.Value, row["emptyvalue"]);
        }

        [TestMethod]
        public void BuildDataTable_FormattedValuesWinForMoneyDateBoolAndReference()
        {
            var e = new Entity("account", Guid.NewGuid());
            e["revenue"] = new Money(50000m);
            e.FormattedValues["revenue"] = "$50,000.00";
            e["createdon"] = new DateTime(2026, 1, 2);
            e.FormattedValues["createdon"] = "02/01/2026";
            e["isactive"] = false;
            e.FormattedValues["isactive"] = "No";
            e["primarycontactid"] = new EntityReference("contact", Guid.NewGuid());
            e.FormattedValues["primarycontactid"] = "Jane (formatted)";
            e["tags"] = new OptionSetValueCollection { new OptionSetValue(3) };
            e.FormattedValues["tags"] = "Three";

            DataRow row = QueryRunner.BuildDataTable(new[] { e }).Rows[0];
            Assert.AreEqual("$50,000.00", row["revenue"]);
            Assert.AreEqual("02/01/2026", row["createdon"]);
            Assert.AreEqual("No", row["isactive"]);
            Assert.AreEqual("Jane (formatted)", row["primarycontactid"]);
            Assert.AreEqual("Three", row["tags"]);
        }

        [TestMethod]
        public void BuildDataTable_MultipleEntities_UnionsColumnsAndFillsMissingWithDbNull()
        {
            var first = Account("A");
            first["revenue"] = new Money(10m);
            var second = Account("B");
            second["accountnumber"] = "ACC-2";

            DataTable table = QueryRunner.BuildDataTable(new List<Entity> { first, null, second });

            Assert.AreEqual(2, table.Rows.Count);
            Assert.IsTrue(table.Columns.Contains("revenue"));
            Assert.IsTrue(table.Columns.Contains("accountnumber"));
            Assert.AreEqual(DBNull.Value, table.Rows[0]["accountnumber"]);
            Assert.AreEqual(DBNull.Value, table.Rows[1]["revenue"]);
            Assert.AreEqual("ACC-2", table.Rows[1]["accountnumber"]);
        }
    }
}
