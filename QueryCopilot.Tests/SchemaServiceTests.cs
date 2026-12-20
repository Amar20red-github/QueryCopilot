using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using QueryCopilot.Models;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    [TestClass]
    public class SchemaServiceTests
    {
        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_ExactMatchBeatsPrefixAndIncludesLinkedTable()
        {
            var customTable = new EntityInfo
            {
                LogicalName = "new_accountabilitylog",
                DisplayName = "Accountability Log",
                PrimaryIdAttribute = "new_accountabilitylogid",
                PrimaryNameAttribute = "new_name",
                DetailsLoaded = true,
                Attributes = new[]
                {
                    new AttributeInfo { LogicalName = "new_accountabilitylogid", DisplayName = "ID", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                    new AttributeInfo { LogicalName = "new_name", DisplayName = "Name", AttributeType = "String", IsPrimaryName = true }
                }
            };

            var service = new SchemaService(new[]
            {
                customTable,
                TestSchemaFixture.CreateAccount(),
                TestSchemaFixture.CreateContact(),
                TestSchemaFixture.CreateOpportunity(),
                TestSchemaFixture.CreateSystemUser()
            });

            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "Show active accounts with annual revenue and their primary contact",
                conversationEntityNames: null,
                maxTables: 2,
                CancellationToken.None);

            Assert.AreEqual(2, selected.Count);
            Assert.AreEqual("account", selected[0].LogicalName);
            Assert.AreEqual("contact", selected[1].LogicalName);
            Assert.IsTrue(selected[0].Attributes.Any(a => a.LogicalName == "revenue"));
            Assert.IsTrue(selected[0].Attributes.Any(a => a.LogicalName == "primarycontactid"));
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_AlwaysKeepsConversationTables()
        {
            var service = new SchemaService(new[]
            {
                TestSchemaFixture.CreateAccount(),
                TestSchemaFixture.CreateContact(),
                TestSchemaFixture.CreateOpportunity(),
                TestSchemaFixture.CreateSystemUser()
            });

            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "Filter by estimated close date this month",
                conversationEntityNames: new[] { "opportunity" },
                maxTables: 3,
                CancellationToken.None);

            Assert.IsTrue(selected.Any(e => e.LogicalName == "opportunity"));
            EntityInfo opp = selected.First(e => e.LogicalName == "opportunity");
            Assert.IsTrue(opp.Attributes.Any(a => a.LogicalName == "estimatedclosedate"));
        }
    }
}
