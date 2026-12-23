using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using QueryCopilot.Models;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    /// <summary>
    /// Additional SchemaService coverage: preloaded state, invalidation, metadata
    /// loading/mapping through a fake IOrganizationService, and relevance selection
    /// edge cases. Ranking basics are in SchemaServiceTests.
    /// </summary>
    [TestClass]
    public class SchemaServiceCoverageTests
    {
        private sealed class FakeOrganizationService : IOrganizationService
        {
            public Func<OrganizationRequest, OrganizationResponse> OnExecute { get; set; }
            public List<OrganizationRequest> Requests { get; } = new List<OrganizationRequest>();

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                Requests.Add(request);
                if (OnExecute == null)
                {
                    throw new InvalidOperationException("No fake Execute handler configured.");
                }

                return OnExecute(request);
            }

            public Guid Create(Entity entity) => throw new NotImplementedException();
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotImplementedException();
            public void Update(Entity entity) => throw new NotImplementedException();
            public void Delete(string entityName, Guid id) => throw new NotImplementedException();
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
            public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotImplementedException();
        }

        private static RetrieveMetadataChangesResponse MetadataResponse(params EntityMetadata[] entities)
        {
            var metadataCollection = new EntityMetadataCollection();
            metadataCollection.AddRange(entities);

            var response = new RetrieveMetadataChangesResponse();
            response.Results["EntityMetadata"] = metadataCollection;
            return response;
        }

        private static EntityMetadata Header(string logicalName, string displayName = null,
            bool? isPrivate = null, bool? isIntersect = null)
        {
            var metadata = new EntityMetadata
            {
                LogicalName = logicalName,
                DisplayName = displayName == null ? null : new Label(displayName, 1033)
            };
            SetMetadataProperty(metadata, nameof(EntityMetadata.PrimaryIdAttribute), logicalName + "id");
            SetMetadataProperty(metadata, nameof(EntityMetadata.PrimaryNameAttribute), "name");
            SetMetadataProperty(metadata, nameof(EntityMetadata.IsPrivate), isPrivate);
            SetMetadataProperty(metadata, nameof(EntityMetadata.IsIntersect), isIntersect);
            return metadata;
        }

        private static void SetMetadataProperty(object metadata, string propertyName, object value)
        {
            PropertyInfo property = metadata.GetType().GetProperty(propertyName);
            MethodInfo setter = property?.GetSetMethod(nonPublic: true);
            if (setter == null)
            {
                throw new InvalidOperationException($"Metadata property '{propertyName}' has no setter.");
            }

            setter.Invoke(metadata, new[] { value });
        }

        private static TAttribute CreateAttribute<TAttribute>(TAttribute attribute, string propertyName, object value)
            where TAttribute : AttributeMetadata
        {
            SetMetadataProperty(attribute, propertyName, value);
            return attribute;
        }

        // ---------- Preloaded state ----------

        [TestMethod]
        public void PreloadedConstructor_IgnoresNullAndBlankEntitiesAndCountsDetailed()
        {
            var notDetailed = new EntityInfo { LogicalName = "lead", DetailsLoaded = false };
            var service = new SchemaService(new EntityInfo[]
            {
                null,
                new EntityInfo { LogicalName = "  " },
                TestSchemaFixture.CreateAccount(),
                notDetailed
            });

            Assert.IsTrue(service.IsLoaded);
            Assert.AreEqual(2, service.EntityCount);
            Assert.AreEqual(1, service.DetailedEntityCount);
        }

        [TestMethod]
        public void PreloadedConstructor_NullEnumerable_IsLoadedAndEmpty()
        {
            var service = new SchemaService((IEnumerable<EntityInfo>)null);
            Assert.IsTrue(service.IsLoaded);
            Assert.AreEqual(0, service.EntityCount);
            Assert.AreEqual(0, service.DetailedEntityCount);
        }

        [TestMethod]
        public void TryGetEntity_TrimsAndIsCaseInsensitive()
        {
            var service = new SchemaService(new[] { TestSchemaFixture.CreateAccount() });

            Assert.IsTrue(service.TryGetEntity("  ACCOUNT ", out EntityInfo found));
            Assert.AreEqual("account", found.LogicalName);
            Assert.IsFalse(service.TryGetEntity("contact", out EntityInfo missing));
            Assert.IsNull(missing);
            Assert.IsFalse(service.TryGetEntity(" ", out EntityInfo blank));
            Assert.IsNull(blank);
            Assert.IsFalse(service.TryGetEntity(null, out EntityInfo nullName));
            Assert.IsNull(nullName);
        }

        [TestMethod]
        public void Invalidate_ClearsEntitiesAndLoadedFlag()
        {
            var service = new SchemaService(new[] { TestSchemaFixture.CreateAccount() });
            service.Invalidate();

            Assert.IsFalse(service.IsLoaded);
            Assert.AreEqual(0, service.EntityCount);
            Assert.IsFalse(service.TryGetEntity("account", out _));
        }

        [TestMethod]
        public void SetService_SameInstanceKeepsCache_DifferentInstanceClears()
        {
            var fake = new FakeOrganizationService();
            var service = new SchemaService(new[] { TestSchemaFixture.CreateAccount() });

            // First SetService changes from null -> fake, so cache clears.
            service.SetService(fake);
            Assert.IsFalse(service.IsLoaded);
            Assert.AreEqual(0, service.EntityCount);

            // Setting the same instance again is a no-op (still cleared, no throw).
            service.SetService(fake);
            Assert.AreEqual(0, service.EntityCount);

            // A different instance also clears (state stays unloaded).
            service.SetService(new FakeOrganizationService());
            Assert.IsFalse(service.IsLoaded);
        }

        // ---------- Loading via fake service ----------

        [TestMethod]
        public async Task LoadEntitiesAsync_NoService_ThrowsNotConnected()
        {
            var service = new SchemaService();
            Assert.IsFalse(service.IsLoaded);
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                service.LoadEntitiesAsync(CancellationToken.None));
            StringAssert.Contains(ex.Message, "Not connected");
        }

        [TestMethod]
        public async Task LoadEntitiesAsync_FiltersPrivateIntersectAndBlank_KeepsHeaders()
        {
            var fake = new FakeOrganizationService
            {
                OnExecute = _ => MetadataResponse(
                    Header("account", "Account"),
                    Header("contact", "Contact"),
                    Header("secretthing", "Secret", isPrivate: true),
                    Header("accountcontact", "Intersect", isIntersect: true),
                    Header("  "),
                    null)
            };
            var service = new SchemaService(fake);

            await service.LoadEntitiesAsync(CancellationToken.None);

            Assert.IsTrue(service.IsLoaded);
            Assert.AreEqual(2, service.EntityCount);
            Assert.AreEqual(0, service.DetailedEntityCount);
            Assert.IsTrue(service.TryGetEntity("account", out EntityInfo account));
            Assert.AreEqual("Account", account.DisplayName);
            Assert.AreEqual("accountid", account.PrimaryIdAttribute);
            Assert.IsFalse(account.DetailsLoaded);
            Assert.IsFalse(service.TryGetEntity("secretthing", out _));
            Assert.IsFalse(service.TryGetEntity("accountcontact", out _));
            Assert.AreEqual(1, fake.Requests.Count);
            Assert.IsInstanceOfType(fake.Requests[0], typeof(RetrieveMetadataChangesRequest));
        }

        [TestMethod]
        public async Task LoadEntitiesAsync_PreCancelled_Throws()
        {
            var fake = new FakeOrganizationService { OnExecute = _ => MetadataResponse(Header("account")) };
            var service = new SchemaService(fake);
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsExceptionAsync<TaskCanceledException>(() =>
                    service.LoadEntitiesAsync(cts.Token));
            }
        }

        [TestMethod]
        public async Task GetEntityDetailsAsync_BlankOrUnknown_ReturnsNull()
        {
            var service = new SchemaService(new[] { TestSchemaFixture.CreateAccount() });
            Assert.IsNull(await service.GetEntityDetailsAsync(" ", CancellationToken.None));
            Assert.IsNull(await service.GetEntityDetailsAsync(null, CancellationToken.None));
            Assert.IsNull(await service.GetEntityDetailsAsync("nonexistent", CancellationToken.None));

            EntityInfo account = await service.GetEntityDetailsAsync(" ACCOUNT ", CancellationToken.None);
            Assert.IsNotNull(account);
            Assert.IsTrue(account.DetailsLoaded);
        }

        [TestMethod]
        public async Task GetEntityDetailsAsync_NotDetailedAndNoService_ThrowsNotConnected()
        {
            var service = new SchemaService(new[]
            {
                new EntityInfo { LogicalName = "account", DetailsLoaded = false }
            });
            InvalidOperationException ex = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                service.GetEntityDetailsAsync("account", CancellationToken.None));
            StringAssert.Contains(ex.Message, "Not connected");
        }

        [TestMethod]
        public async Task GetEntityDetailsAsync_LoadsAndMapsAttributesOptionsTargetsAndRelationships()
        {
            var detailed = Header("account", "Account");
            SetMetadataProperty(detailed, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                CreateAttribute(new StringAttributeMetadata { LogicalName = "name", DisplayName = new Label("Account Name", 1033) }, nameof(AttributeMetadata.IsPrimaryName), true),
                CreateAttribute(new UniqueIdentifierAttributeMetadata { LogicalName = "accountid" }, nameof(AttributeMetadata.IsPrimaryId), true),
                new LookupAttributeMetadata
                {
                    LogicalName = "primarycontactid",
                    DisplayName = new Label("Primary Contact", 1033),
                    Targets = new[] { "contact", " " }
                },
                new PicklistAttributeMetadata
                {
                    LogicalName = "statecode",
                    DisplayName = new Label("Status", 1033),
                    OptionSet = new OptionSetMetadata(new OptionMetadataCollection
                    {
                        new OptionMetadata(new Label("Active", 1033), 0),
                        new OptionMetadata(new Label("Inactive", 1033), 1)
                    })
                },
                new BooleanAttributeMetadata
                {
                    LogicalName = "donotemail",
                    OptionSet = new BooleanOptionSetMetadata(
                        new OptionMetadata(new Label("Do Not Allow", 1033), 1),
                        new OptionMetadata(new Label("Allow", 1033), 0))
                },
                // Skipped: attribute-of (virtual) and not valid for read.
                CreateAttribute(new StringAttributeMetadata { LogicalName = "name_base" }, nameof(AttributeMetadata.AttributeOf), "name"),
                CreateAttribute(new StringAttributeMetadata { LogicalName = "hidden" }, nameof(AttributeMetadata.IsValidForRead), false),
                null,
                new StringAttributeMetadata { LogicalName = " " }
            });
            SetMetadataProperty(detailed, nameof(EntityMetadata.ManyToOneRelationships), new[]
            {
                new OneToManyRelationshipMetadata
                {
                    SchemaName = "account_primary_contact",
                    ReferencingEntity = "account",
                    ReferencingAttribute = "primarycontactid",
                    ReferencedEntity = "contact",
                    ReferencedAttribute = "contactid"
                },
                // Skipped: incomplete relationship.
                new OneToManyRelationshipMetadata { ReferencingAttribute = "", ReferencedEntity = "contact", ReferencedAttribute = "contactid" }
            });

            int executeCalls = 0;
            var fake = new FakeOrganizationService
            {
                OnExecute = _ =>
                {
                    executeCalls++;
                    // First call: header load. Second call: detail batch.
                    return executeCalls == 1
                        ? MetadataResponse(Header("account", "Account"))
                        : MetadataResponse(detailed);
                }
            };
            var service = new SchemaService(fake);

            EntityInfo account = await service.GetEntityDetailsAsync("account", CancellationToken.None);

            Assert.IsNotNull(account);
            Assert.IsTrue(account.DetailsLoaded);
            Assert.AreEqual(1, service.DetailedEntityCount);
            string[] attrNames = account.Attributes.Select(a => a.LogicalName).ToArray();
            CollectionAssert.AreEqual(
                new[] { "accountid", "donotemail", "name", "primarycontactid", "statecode" }, attrNames);

            AttributeInfo lookup = account.Attributes.First(a => a.LogicalName == "primarycontactid");
            CollectionAssert.AreEqual(new[] { "contact" }, lookup.Targets.ToArray());

            AttributeInfo state = account.Attributes.First(a => a.LogicalName == "statecode");
            Assert.AreEqual(2, state.Options.Count);
            Assert.AreEqual("Active", state.Options[0].Label);
            Assert.AreEqual(0, state.Options[0].Value);

            AttributeInfo boolean = account.Attributes.First(a => a.LogicalName == "donotemail");
            Assert.AreEqual(2, boolean.Options.Count);
            Assert.AreEqual("Do Not Allow", boolean.Options[0].Label);

            Assert.AreEqual(1, account.ManyToOneRelationships.Count);
            Assert.AreEqual("contact", account.ManyToOneRelationships[0].ReferencedEntity);

            // Second call uses the cache: no more Execute calls.
            await service.GetEntityDetailsAsync("account", CancellationToken.None);
            Assert.AreEqual(2, executeCalls);
        }

        // ---------- SelectRelevantEntitiesAsync edge cases ----------

        private static SchemaService PreloadedService()
        {
            return new SchemaService(new[]
            {
                TestSchemaFixture.CreateAccount(),
                TestSchemaFixture.CreateContact(),
                TestSchemaFixture.CreateOpportunity(),
                TestSchemaFixture.CreateSystemUser(),
                new EntityInfo
                {
                    LogicalName = "incident",
                    DisplayName = "Case",
                    PrimaryIdAttribute = "incidentid",
                    PrimaryNameAttribute = "title",
                    DetailsLoaded = true,
                    Attributes = new[]
                    {
                        new AttributeInfo { LogicalName = "incidentid", DisplayName = "Case", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                        new AttributeInfo { LogicalName = "title", DisplayName = "Case Title", AttributeType = "String", IsPrimaryName = true }
                    }
                },
                new EntityInfo
                {
                    LogicalName = "lead",
                    DisplayName = "Lead",
                    PrimaryIdAttribute = "leadid",
                    PrimaryNameAttribute = "subject",
                    DetailsLoaded = true,
                    Attributes = new[]
                    {
                        new AttributeInfo { LogicalName = "leadid", DisplayName = "Lead", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                        new AttributeInfo { LogicalName = "subject", DisplayName = "Topic", AttributeType = "String", IsPrimaryName = true }
                    }
                }
            });
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_EmptySchema_ReturnsEmpty()
        {
            var service = new SchemaService(new EntityInfo[0]);
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "show accounts", null, 8, CancellationToken.None);
            Assert.AreEqual(0, selected.Count);
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_NoMatch_FallsBackToCoreEntities()
        {
            SchemaService service = PreloadedService();
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "zzzqqq unknownthing", null, 8, CancellationToken.None);

            Assert.IsTrue(selected.Count > 0);
            Assert.IsTrue(selected.Count <= 5);
            Assert.IsTrue(selected.All(e =>
                new[] { "account", "contact", "opportunity", "incident", "lead", "task" }.Contains(e.LogicalName)));
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_StopWordsOnly_FallsBack()
        {
            SchemaService service = PreloadedService();
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "show me the records", null, 3, CancellationToken.None);
            Assert.IsTrue(selected.Count > 0);
            Assert.IsTrue(selected.Count <= 3);
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_NonPositiveMaxTables_UsesDefault()
        {
            SchemaService service = PreloadedService();
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "accounts contacts opportunities", null, 0, CancellationToken.None);
            Assert.IsTrue(selected.Count > 0);
            Assert.IsTrue(selected.Count <= 8);
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_ConversationTablesKeptBeyondMaxTables()
        {
            SchemaService service = PreloadedService();
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "revenue", new[] { "opportunity", "contact" }, 1, CancellationToken.None);

            Assert.IsTrue(selected.Any(e => e.LogicalName == "opportunity"));
            Assert.IsTrue(selected.Any(e => e.LogicalName == "contact"));
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_PluralAndOptionLabelMatching()
        {
            SchemaService service = PreloadedService();
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "active accounts", null, 2, CancellationToken.None);

            Assert.AreEqual("account", selected[0].LogicalName);
            // "active" matches the statecode option label, so the column is kept.
            Assert.IsTrue(selected[0].Attributes.Any(a => a.LogicalName == "statecode"));
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_LinkedContactExpanded_NoisySystemUserNotAutoAdded()
        {
            SchemaService service = PreloadedService();
            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "account revenue", null, 8, CancellationToken.None);

            Assert.IsTrue(selected.Any(e => e.LogicalName == "account"));
            // contact is a non-noisy lookup target of account -> auto-expanded.
            Assert.IsTrue(selected.Any(e => e.LogicalName == "contact"));
            // systemuser is a noisy auto-expand target with no token match -> not added.
            Assert.IsFalse(selected.Any(e => e.LogicalName == "systemuser"));
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_SlicesWideEntityKeepingPrimaryAndMatchingColumns()
        {
            var attributes = new List<AttributeInfo>
            {
                new AttributeInfo { LogicalName = "wideid", DisplayName = "Wide", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                new AttributeInfo { LogicalName = "name", DisplayName = "Name", AttributeType = "String", IsPrimaryName = true },
                new AttributeInfo { LogicalName = "revenue", DisplayName = "Annual Revenue", AttributeType = "Money" }
            };
            for (int i = 0; i < 60; i++)
            {
                attributes.Add(new AttributeInfo
                {
                    LogicalName = $"customfield{i:D2}",
                    DisplayName = $"Custom Field {i}",
                    AttributeType = "String"
                });
            }

            var wide = new EntityInfo
            {
                LogicalName = "wide",
                DisplayName = "Wide Table",
                PrimaryIdAttribute = "wideid",
                PrimaryNameAttribute = "name",
                DetailsLoaded = true,
                Attributes = attributes.ToArray()
            };
            var service = new SchemaService(new[] { wide });

            IReadOnlyList<EntityInfo> selected = await service.SelectRelevantEntitiesAsync(
                "wide revenue", null, 8, CancellationToken.None);

            Assert.AreEqual(1, selected.Count);
            Assert.IsTrue(selected[0].Attributes.Count <= 25,
                $"Expected sliced attributes <= 25, got {selected[0].Attributes.Count}");
            Assert.IsTrue(selected[0].Attributes.Any(a => a.LogicalName == "wideid"));
            Assert.IsTrue(selected[0].Attributes.Any(a => a.LogicalName == "name"));
            Assert.IsTrue(selected[0].Attributes.Any(a => a.LogicalName == "revenue"));
        }

        [TestMethod]
        public async Task SelectRelevantEntitiesAsync_NotLoadedAndNoService_ThrowsNotConnected()
        {
            var service = new SchemaService();
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                service.SelectRelevantEntitiesAsync("accounts", null, 8, CancellationToken.None));
        }
    }
}
