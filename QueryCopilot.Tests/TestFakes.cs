using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using QueryCopilot.Llm;
using QueryCopilot.Models;
using QueryCopilot.Services;

namespace QueryCopilot.Tests
{
    internal static class TestSchemaFixture
    {
        public static EntityInfo CreateAccount()
        {
            return new EntityInfo
            {
                LogicalName = "account",
                DisplayName = "Account",
                PrimaryIdAttribute = "accountid",
                PrimaryNameAttribute = "name",
                DetailsLoaded = true,
                Attributes = new[]
                {
                    new AttributeInfo { LogicalName = "accountid", DisplayName = "Account", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                    new AttributeInfo { LogicalName = "name", DisplayName = "Account Name", AttributeType = "String", IsPrimaryName = true },
                    new AttributeInfo { LogicalName = "accountnumber", DisplayName = "Account Number", AttributeType = "String" },
                    new AttributeInfo { LogicalName = "revenue", DisplayName = "Annual Revenue", AttributeType = "Money" },
                    new AttributeInfo
                    {
                        LogicalName = "statecode",
                        DisplayName = "Status",
                        AttributeType = "State",
                        Options = new[]
                        {
                            new OptionValueInfo(0, "Active"),
                            new OptionValueInfo(1, "Inactive")
                        }
                    },
                    new AttributeInfo
                    {
                        LogicalName = "industrycode",
                        DisplayName = "Industry",
                        AttributeType = "Picklist",
                        Options = new[]
                        {
                            new OptionValueInfo(1, "Accounting"),
                            new OptionValueInfo(2, "Agriculture")
                        }
                    },
                    new AttributeInfo
                    {
                        LogicalName = "primarycontactid",
                        DisplayName = "Primary Contact",
                        AttributeType = "Lookup",
                        Targets = new[] { "contact" }
                    },
                    new AttributeInfo
                    {
                        LogicalName = "ownerid",
                        DisplayName = "Owner",
                        AttributeType = "Owner",
                        Targets = new[] { "systemuser", "team" }
                    },
                    new AttributeInfo { LogicalName = "createdon", DisplayName = "Created On", AttributeType = "DateTime" },
                    new AttributeInfo { LogicalName = "modifiedon", DisplayName = "Modified On", AttributeType = "DateTime" }
                },
                ManyToOneRelationships = new[]
                {
                    new RelationshipInfo
                    {
                        SchemaName = "account_primary_contact",
                        ReferencingEntity = "account",
                        ReferencingAttribute = "primarycontactid",
                        ReferencedEntity = "contact",
                        ReferencedAttribute = "contactid"
                    },
                    new RelationshipInfo
                    {
                        SchemaName = "owner_accounts",
                        ReferencingEntity = "account",
                        ReferencingAttribute = "ownerid",
                        ReferencedEntity = "systemuser",
                        ReferencedAttribute = "systemuserid"
                    }
                }
            };
        }

        public static EntityInfo CreateContact()
        {
            return new EntityInfo
            {
                LogicalName = "contact",
                DisplayName = "Contact",
                PrimaryIdAttribute = "contactid",
                PrimaryNameAttribute = "fullname",
                DetailsLoaded = true,
                Attributes = new[]
                {
                    new AttributeInfo { LogicalName = "contactid", DisplayName = "Contact", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                    new AttributeInfo { LogicalName = "fullname", DisplayName = "Full Name", AttributeType = "String", IsPrimaryName = true },
                    new AttributeInfo { LogicalName = "emailaddress1", DisplayName = "Email", AttributeType = "String" },
                    new AttributeInfo { LogicalName = "statecode", DisplayName = "Status", AttributeType = "State" },
                    new AttributeInfo
                    {
                        LogicalName = "parentcustomerid",
                        DisplayName = "Company Name",
                        AttributeType = "Customer",
                        Targets = new[] { "account", "contact" }
                    }
                },
                ManyToOneRelationships = new[]
                {
                    new RelationshipInfo
                    {
                        SchemaName = "contact_customer_accounts",
                        ReferencingEntity = "contact",
                        ReferencingAttribute = "parentcustomerid",
                        ReferencedEntity = "account",
                        ReferencedAttribute = "accountid"
                    }
                }
            };
        }

        public static EntityInfo CreateOpportunity()
        {
            return new EntityInfo
            {
                LogicalName = "opportunity",
                DisplayName = "Opportunity",
                PrimaryIdAttribute = "opportunityid",
                PrimaryNameAttribute = "name",
                DetailsLoaded = true,
                Attributes = new[]
                {
                    new AttributeInfo { LogicalName = "opportunityid", DisplayName = "Opportunity", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                    new AttributeInfo { LogicalName = "name", DisplayName = "Topic", AttributeType = "String", IsPrimaryName = true },
                    new AttributeInfo { LogicalName = "estimatedvalue", DisplayName = "Est. Revenue", AttributeType = "Money" },
                    new AttributeInfo { LogicalName = "estimatedclosedate", DisplayName = "Est. Close Date", AttributeType = "DateTime" },
                    new AttributeInfo { LogicalName = "statecode", DisplayName = "Status", AttributeType = "State" },
                    new AttributeInfo
                    {
                        LogicalName = "parentaccountid",
                        DisplayName = "Account",
                        AttributeType = "Lookup",
                        Targets = new[] { "account" }
                    }
                },
                ManyToOneRelationships = new[]
                {
                    new RelationshipInfo
                    {
                        SchemaName = "opportunity_parent_account",
                        ReferencingEntity = "opportunity",
                        ReferencingAttribute = "parentaccountid",
                        ReferencedEntity = "account",
                        ReferencedAttribute = "accountid"
                    }
                }
            };
        }

        public static EntityInfo CreateSystemUser()
        {
            return new EntityInfo
            {
                LogicalName = "systemuser",
                DisplayName = "User",
                PrimaryIdAttribute = "systemuserid",
                PrimaryNameAttribute = "fullname",
                DetailsLoaded = true,
                Attributes = new[]
                {
                    new AttributeInfo { LogicalName = "systemuserid", DisplayName = "User", AttributeType = "Uniqueidentifier", IsPrimaryId = true },
                    new AttributeInfo { LogicalName = "fullname", DisplayName = "Full Name", AttributeType = "String", IsPrimaryName = true },
                    new AttributeInfo { LogicalName = "internalemailaddress", DisplayName = "Primary Email", AttributeType = "String" }
                }
            };
        }
    }

    internal sealed class FakeSchemaProvider : ISchemaProvider
    {
        private readonly Dictionary<string, EntityInfo> _entities = new Dictionary<string, EntityInfo>(StringComparer.OrdinalIgnoreCase);

        public FakeSchemaProvider(params EntityInfo[] entities)
        {
            foreach (EntityInfo entity in entities ?? Array.Empty<EntityInfo>())
            {
                _entities[entity.LogicalName] = entity;
            }
        }

        public bool IsLoaded => true;
        public int EntityCount => _entities.Count;
        public int DetailedEntityCount => _entities.Values.Count(e => e.DetailsLoaded);

        public Task LoadEntitiesAsync(CancellationToken ct) => Task.CompletedTask;
        public void Invalidate() { }

        public Task<IReadOnlyList<EntityInfo>> SelectRelevantEntitiesAsync(
            string userMessage,
            IEnumerable<string> conversationEntityNames,
            int maxTables,
            CancellationToken ct)
        {
            IReadOnlyList<EntityInfo> slice = _entities.Values.Take(maxTables > 0 ? maxTables : 8).ToArray();
            return Task.FromResult(slice);
        }

        public Task<EntityInfo> GetEntityDetailsAsync(string entityLogicalName, CancellationToken ct)
        {
            _entities.TryGetValue(entityLogicalName?.Trim() ?? string.Empty, out EntityInfo entity);
            return Task.FromResult(entity);
        }

        public bool TryGetEntity(string entityLogicalName, out EntityInfo entity)
        {
            return _entities.TryGetValue(entityLogicalName?.Trim() ?? string.Empty, out entity);
        }
    }

    internal sealed class FakeQueryExecutor : IQueryExecutor
    {
        public Func<string, IReadOnlyList<string>> OnValidate { get; set; }
        public Func<string, QueryRunResult> OnDryRun { get; set; }
        public Func<string, int, QueryRunResult> OnRun { get; set; }

        public Task<IReadOnlyList<string>> ValidateAsync(string fetchXml, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<string> problems = OnValidate != null
                ? OnValidate(fetchXml)
                : Array.Empty<string>();
            return Task.FromResult(problems);
        }

        public Task<QueryRunResult> DryRunAsync(string fetchXml, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            QueryRunResult result = OnDryRun != null
                ? OnDryRun(fetchXml)
                : new QueryRunResult { RowCount = 1, ExecutedFetchXml = fetchXml };
            return Task.FromResult(result);
        }

        public Task<QueryRunResult> RunAsync(string fetchXml, int maxRowsFetched, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            QueryRunResult result = OnRun != null
                ? OnRun(fetchXml, maxRowsFetched)
                : new QueryRunResult { RowCount = 0, ExecutedFetchXml = fetchXml };
            return Task.FromResult(result);
        }
    }

    internal sealed class MockLlmProvider : ILlmProvider
    {
        private readonly Queue<Func<string, IReadOnlyList<ChatTurn>, string>> _handlers =
            new Queue<Func<string, IReadOnlyList<ChatTurn>, string>>();

        public List<(string SystemPrompt, IReadOnlyList<ChatTurn> History)> Calls { get; } =
            new List<(string, IReadOnlyList<ChatTurn>)>();

        public void EnqueueReply(string reply)
        {
            _handlers.Enqueue((_, _) => reply);
        }

        public void EnqueueHandler(Func<string, IReadOnlyList<ChatTurn>, string> handler)
        {
            _handlers.Enqueue(handler);
        }

        public Task<string> CompleteAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((systemPrompt, history.Select(h => new ChatTurn(h.Role, h.Content)).ToArray()));

            if (_handlers.Count == 0)
            {
                throw new InvalidOperationException("No mocked LLM reply queued.");
            }

            string reply = _handlers.Dequeue()(systemPrompt, history);
            return Task.FromResult(reply);
        }
    }
}
