using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class QueryRunnerValidationTests
    {
        private FakeSchemaProvider _schema;
        private QueryRunner _runner;

        [TestInitialize]
        public void Setup()
        {
            _schema = new FakeSchemaProvider(
                TestSchemaFixture.CreateAccount(),
                TestSchemaFixture.CreateContact(),
                TestSchemaFixture.CreateOpportunity());
            _runner = new QueryRunner(_schema);
        }

        [TestMethod]
        public async Task ValidateAsync_ValidQueryWithLinkEntityAndEntityNameCondition_ReturnsNoProblems()
        {
            string xml = @"
<fetch top=""10"">
  <entity name=""ACCOUNT"">
    <attribute name=""Name"" />
    <attribute name=""revenue"" />
    <link-entity name=""contact"" from=""contactid"" to=""primarycontactid"" link-type=""outer"" alias=""pc"">
      <attribute name=""fullname"" />
    </link-entity>
    <filter>
      <condition attribute=""statecode"" operator=""eq"" value=""0"" />
      <condition entityname=""pc"" attribute=""emailaddress1"" operator=""not-null"" />
    </filter>
    <order attribute=""name"" descending=""false"" />
  </entity>
</fetch>";

            IReadOnlyList<string> problems = await _runner.ValidateAsync(xml, CancellationToken.None);
            Assert.AreEqual(0, problems.Count, string.Join("; ", problems));
        }

        [TestMethod]
        public async Task ValidateAsync_AggregateQueryWithOrderAlias_ReturnsNoProblems()
        {
            string xml = @"
<fetch aggregate=""true"">
  <entity name=""account"">
    <attribute name=""accountid"" aggregate=""count"" alias=""total_accounts"" />
    <attribute name=""industrycode"" groupby=""true"" alias=""industry"" />
    <order alias=""total_accounts"" descending=""true"" />
  </entity>
</fetch>";

            IReadOnlyList<string> problems = await _runner.ValidateAsync(xml, CancellationToken.None);
            Assert.AreEqual(0, problems.Count, string.Join("; ", problems));
        }

        [TestMethod]
        public async Task ValidateAsync_AllAttributesAndInvalidNames_ReturnsClearProblems()
        {
            string xml = @"
<fetch>
  <entity name=""account"">
    <all-attributes />
    <attribute name=""does_not_exist"" />
    <link-entity name=""contact"" from=""bad_from"" to=""bad_to"" alias=""c"">
      <attribute name=""fullname"" />
    </link-entity>
    <filter>
      <condition attribute=""bad_filter_col"" operator=""eq"" value=""1"" />
      <condition entityname=""missing_alias"" attribute=""fullname"" operator=""not-null"" />
    </filter>
    <order attribute=""bad_order_col"" />
  </entity>
</fetch>";

            IReadOnlyList<string> problems = await _runner.ValidateAsync(xml, CancellationToken.None);

            Assert.IsTrue(problems.Count >= 6);
            string joined = string.Join("\n", problems);
            Assert.IsTrue(joined.Contains("<all-attributes/>"));
            Assert.IsTrue(joined.Contains("does_not_exist"));
            Assert.IsTrue(joined.Contains("bad_from"));
            Assert.IsTrue(joined.Contains("bad_to"));
            Assert.IsTrue(joined.Contains("bad_filter_col"));
            Assert.IsTrue(joined.Contains("missing_alias"));
            Assert.IsTrue(joined.Contains("bad_order_col"));
        }

        [TestMethod]
        public async Task ValidateAsync_InvalidXmlOrNonFetchRoot_ReturnsProblem()
        {
            IReadOnlyList<string> badXml = await _runner.ValidateAsync("<fetch><entity name='account'>", CancellationToken.None);
            Assert.AreEqual(1, badXml.Count);
            Assert.IsTrue(badXml[0].Contains("Invalid XML"));

            IReadOnlyList<string> wrongRoot = await _runner.ValidateAsync("<query><entity name='account' /></query>", CancellationToken.None);
            Assert.AreEqual(1, wrongRoot.Count);
            Assert.IsTrue(wrongRoot[0].Contains("<fetch>"));

            IReadOnlyList<string> missingTable = await _runner.ValidateAsync("<fetch><entity name='nonexistent_table'><attribute name='id' /></entity></fetch>", CancellationToken.None);
            Assert.AreEqual(1, missingTable.Count);
            Assert.IsTrue(missingTable[0].Contains("nonexistent_table"));
        }

        [TestMethod]
        public async Task RunAsync_PagingAndFormattedValues_RespectsCapAndFormatsCells()
        {
            int callCount = 0;
            var runner = new QueryRunner(_schema, fetch =>
            {
                callCount++;
                var col = new EntityCollection();
                var e = new Entity("account", Guid.NewGuid());
                e["name"] = $"Account {callCount}";
                e["statecode"] = new OptionSetValue(0);
                e.FormattedValues["statecode"] = "Active";
                e["revenue"] = new Money(50000m);
                e.FormattedValues["revenue"] = "$50,000.00";
                e["pc.fullname"] = new AliasedValue("contact", "fullname", "Jane Doe");
                col.Entities.Add(e);
                col.MoreRecords = true;
                col.PagingCookie = $"cookie-{callCount}";
                return col;
            });

            string xml = @"<fetch><entity name=""account""><attribute name=""name"" /><attribute name=""statecode"" /><attribute name=""revenue"" /></entity></fetch>";
            QueryRunResult result = await runner.RunAsync(xml, maxRowsFetched: 2, CancellationToken.None);

            Assert.AreEqual(2, callCount);
            Assert.AreEqual(2, result.RowCount);
            Assert.IsTrue(result.WasCapped);
            Assert.AreEqual("2 rows (capped at 2)", result.FormatRowCountLabel());
            Assert.AreEqual("Active", result.Table.Rows[0]["statecode"]);
            Assert.AreEqual("$50,000.00", result.Table.Rows[0]["revenue"]);
            Assert.AreEqual("Jane Doe", result.Table.Rows[0]["pc.fullname"]);
        }
    }
}
