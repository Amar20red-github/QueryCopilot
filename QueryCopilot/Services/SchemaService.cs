using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Metadata.Query;
using Microsoft.Xrm.Sdk.Query;
using QueryCopilot.Models;

namespace QueryCopilot.Services
{
    /// <summary>
    /// Provides Dataverse entity and attribute metadata for prompt building and FetchXML validation.
    /// </summary>
    public interface ISchemaProvider
    {
        bool IsLoaded { get; }
        int EntityCount { get; }
        int DetailedEntityCount { get; }

        Task LoadEntitiesAsync(CancellationToken ct);
        void Invalidate();

        Task<IReadOnlyList<EntityInfo>> SelectRelevantEntitiesAsync(
            string userMessage,
            IEnumerable<string> conversationEntityNames,
            int maxTables,
            CancellationToken ct);

        Task<EntityInfo> GetEntityDetailsAsync(string entityLogicalName, CancellationToken ct);
        bool TryGetEntity(string entityLogicalName, out EntityInfo entity);
    }

    /// <summary>
    /// Loads, caches, and scores Dataverse metadata using RetrieveMetadataChanges.
    /// </summary>
    public sealed class SchemaService : ISchemaProvider
    {
        private const int DetailBatchSize = 25;
        private const int MaxAttributesPerSlicedEntity = 25;

        private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "and", "are", "as", "at", "be", "by", "can", "count", "do", "does",
            "find", "for", "from", "get", "give", "has", "have", "how", "in", "into", "is",
            "it", "its", "last", "list", "many", "me", "more", "most", "my", "no", "not",
            "now", "of", "on", "only", "or", "our", "records", "rows", "select", "show",
            "some", "than", "that", "the", "their", "them", "these", "this", "those", "to",
            "top", "total", "was", "were", "what", "when", "where", "which", "who", "with"
        };

        private static readonly HashSet<string> CommonEntityColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "statecode", "statuscode", "ownerid", "createdon", "modifiedon"
        };

        private static readonly HashSet<string> NoisyAutoExpandTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "organization", "transactioncurrency", "businessunit", "systemuser", "team"
        };

        private static readonly string[] FallbackCoreEntities =
        {
            "account", "contact", "opportunity", "incident", "lead", "task"
        };

        private readonly object _sync = new object();
        private readonly Dictionary<string, EntityInfo> _entities = new Dictionary<string, EntityInfo>(StringComparer.OrdinalIgnoreCase);
        private IOrganizationService _service;
        private bool _isLoaded;

        public SchemaService(IOrganizationService service = null)
        {
            _service = service;
        }

        public SchemaService(IEnumerable<EntityInfo> preloadedEntities)
        {
            if (preloadedEntities != null)
            {
                foreach (EntityInfo entity in preloadedEntities)
                {
                    if (entity != null && !string.IsNullOrWhiteSpace(entity.LogicalName))
                    {
                        _entities[entity.LogicalName] = entity;
                    }
                }
            }

            _isLoaded = true;
        }

        public bool IsLoaded
        {
            get { lock (_sync) { return _isLoaded; } }
        }

        public int EntityCount
        {
            get { lock (_sync) { return _entities.Count; } }
        }

        public int DetailedEntityCount
        {
            get { lock (_sync) { return _entities.Values.Count(e => e.DetailsLoaded); } }
        }

        public void SetService(IOrganizationService service)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_service, service))
                {
                    _service = service;
                    _entities.Clear();
                    _isLoaded = false;
                }
            }
        }

        public void Invalidate()
        {
            lock (_sync)
            {
                _entities.Clear();
                _isLoaded = false;
            }
        }

        public bool TryGetEntity(string entityLogicalName, out EntityInfo entity)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName))
            {
                entity = null;
                return false;
            }

            lock (_sync)
            {
                return _entities.TryGetValue(entityLogicalName.Trim(), out entity);
            }
        }

        public async Task LoadEntitiesAsync(CancellationToken ct)
        {
            IOrganizationService service = GetRequiredService();

            var request = new RetrieveMetadataChangesRequest
            {
                Query = new EntityQueryExpression
                {
                    Properties = new MetadataPropertiesExpression(
                        "LogicalName",
                        "DisplayName",
                        "PrimaryIdAttribute",
                        "PrimaryNameAttribute",
                        "IsPrivate",
                        "IsIntersect")
                }
            };

            var response = (RetrieveMetadataChangesResponse)await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return service.Execute(request);
            }, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();

            var loaded = new List<EntityInfo>();
            if (response?.EntityMetadata != null)
            {
                foreach (EntityMetadata em in response.EntityMetadata)
                {
                    if (em == null || string.IsNullOrWhiteSpace(em.LogicalName))
                    {
                        continue;
                    }

                    if (em.IsPrivate == true || em.IsIntersect == true)
                    {
                        continue;
                    }

                    loaded.Add(new EntityInfo
                    {
                        LogicalName = em.LogicalName,
                        DisplayName = GetLabelText(em.DisplayName),
                        PrimaryIdAttribute = em.PrimaryIdAttribute ?? string.Empty,
                        PrimaryNameAttribute = em.PrimaryNameAttribute ?? string.Empty,
                        DetailsLoaded = false
                    });
                }
            }

            lock (_sync)
            {
                _entities.Clear();
                foreach (EntityInfo item in loaded)
                {
                    _entities[item.LogicalName] = item;
                }

                _isLoaded = true;
            }
        }

        public async Task<EntityInfo> GetEntityDetailsAsync(string entityLogicalName, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName))
            {
                return null;
            }

            if (!IsLoaded)
            {
                await LoadEntitiesAsync(ct).ConfigureAwait(false);
            }

            string trimmed = entityLogicalName.Trim();
            await EnsureEntityDetailsAsync(new[] { trimmed }, ct).ConfigureAwait(false);

            lock (_sync)
            {
                _entities.TryGetValue(trimmed, out EntityInfo entity);
                return entity;
            }
        }

        public async Task<IReadOnlyList<EntityInfo>> SelectRelevantEntitiesAsync(
            string userMessage,
            IEnumerable<string> conversationEntityNames,
            int maxTables,
            CancellationToken ct)
        {
            if (maxTables <= 0)
            {
                maxTables = 8;
            }

            if (!IsLoaded)
            {
                await LoadEntitiesAsync(ct).ConfigureAwait(false);
            }

            List<EntityInfo> snapshot;
            lock (_sync)
            {
                snapshot = _entities.Values.ToList();
            }

            if (snapshot.Count == 0)
            {
                return Array.Empty<EntityInfo>();
            }

            IReadOnlyList<string> tokens = Tokenize(userMessage);
            var conversationSet = new HashSet<string>(
                (conversationEntityNames ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)),
                StringComparer.OrdinalIgnoreCase);

            // Stage 1: Score all entities (including any already-cached columns) and pick initial candidates.
            var initialScored = snapshot
                .Select(e => new
                {
                    Entity = e,
                    IsConversation = conversationSet.Contains(e.LogicalName),
                    Score = ScoreEntity(e, tokens)
                })
                .OrderByDescending(x => x.IsConversation ? 1 : 0)
                .ThenByDescending(x => x.Score)
                .ThenBy(x => x.Entity.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var candidateNames = new List<string>();
            var candidateSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in initialScored.Where(x => x.IsConversation))
            {
                if (candidateSet.Add(item.Entity.LogicalName))
                {
                    candidateNames.Add(item.Entity.LogicalName);
                }
            }

            int initialLimit = Math.Max(maxTables, candidateNames.Count);
            foreach (var item in initialScored.Where(x => !x.IsConversation && x.Score > 0))
            {
                if (candidateNames.Count >= initialLimit)
                {
                    break;
                }

                if (candidateSet.Add(item.Entity.LogicalName))
                {
                    candidateNames.Add(item.Entity.LogicalName);
                }
            }

            if (candidateNames.Count == 0)
            {
                foreach (string fallback in FallbackCoreEntities)
                {
                    if (candidateNames.Count >= Math.Min(maxTables, 5))
                    {
                        break;
                    }

                    if (TryGetEntity(fallback, out EntityInfo found) && candidateSet.Add(found.LogicalName))
                    {
                        candidateNames.Add(found.LogicalName);
                    }
                }
            }

            await EnsureEntityDetailsAsync(candidateNames, ct).ConfigureAwait(false);

            // Stage 2: Expand lookup targets from top hits where target/lookup matches or room remains.
            var detailedCandidates = new List<EntityInfo>();
            lock (_sync)
            {
                foreach (string name in candidateNames)
                {
                    if (_entities.TryGetValue(name, out EntityInfo entity))
                    {
                        detailedCandidates.Add(entity);
                    }
                }
            }

            var linkedAdditions = new List<(string LogicalName, int Score)>();
            foreach (EntityInfo source in detailedCandidates.Take(4))
            {
                foreach (RelationshipInfo rel in source.ManyToOneRelationships)
                {
                    if (string.IsNullOrWhiteSpace(rel.ReferencedEntity) || candidateSet.Contains(rel.ReferencedEntity))
                    {
                        continue;
                    }

                    if (!TryGetEntity(rel.ReferencedEntity, out EntityInfo targetEntity))
                    {
                        continue;
                    }

                    int linkScore = ScoreEntity(targetEntity, tokens);
                    AttributeInfo lookupAttr = source.Attributes.FirstOrDefault(a =>
                        string.Equals(a.LogicalName, rel.ReferencingAttribute, StringComparison.OrdinalIgnoreCase));
                    if (lookupAttr != null)
                    {
                        linkScore += ScoreAttribute(lookupAttr, tokens);
                    }

                    if (linkScore > 0 || !NoisyAutoExpandTargets.Contains(targetEntity.LogicalName))
                    {
                        int effectiveScore = linkScore > 0 ? linkScore + 25 : 5;
                        linkedAdditions.Add((targetEntity.LogicalName, effectiveScore));
                    }
                }
            }

            var finalNames = new List<string>(candidateNames.Take(maxTables));
            var finalSet = new HashSet<string>(finalNames, StringComparer.OrdinalIgnoreCase);

            // Ensure all conversation entities remain included even if maxTables was small.
            foreach (string conv in conversationSet)
            {
                if (TryGetEntity(conv, out EntityInfo convEntity) && finalSet.Add(convEntity.LogicalName))
                {
                    finalNames.Add(convEntity.LogicalName);
                }
            }

            foreach (var linked in linkedAdditions
                .GroupBy(x => x.LogicalName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (LogicalName: g.Key, Score: g.Max(x => x.Score)))
                .OrderByDescending(x => x.Score))
            {
                if (finalNames.Count >= maxTables)
                {
                    break;
                }

                if (finalSet.Add(linked.LogicalName))
                {
                    finalNames.Add(linked.LogicalName);
                }
            }

            await EnsureEntityDetailsAsync(finalNames, ct).ConfigureAwait(false);

            // Stage 3: Build compact slices containing only relevant columns + primary id/name + link keys.
            var result = new List<EntityInfo>();
            lock (_sync)
            {
                foreach (string name in finalNames)
                {
                    if (_entities.TryGetValue(name, out EntityInfo fullEntity))
                    {
                        result.Add(SliceEntityForPrompt(fullEntity, tokens, finalSet));
                    }
                }
            }

            return result;
        }

        private async Task EnsureEntityDetailsAsync(IEnumerable<string> entityLogicalNames, CancellationToken ct)
        {
            List<string> missing;
            lock (_sync)
            {
                missing = (entityLogicalNames ?? Enumerable.Empty<string>())
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(n => _entities.TryGetValue(n, out EntityInfo e) && !e.DetailsLoaded)
                    .ToList();
            }

            if (missing.Count == 0)
            {
                return;
            }

            IOrganizationService service = GetRequiredService();

            for (int offset = 0; offset < missing.Count; offset += DetailBatchSize)
            {
                ct.ThrowIfCancellationRequested();

                string[] batch = missing.Skip(offset).Take(DetailBatchSize).ToArray();
                var request = new RetrieveMetadataChangesRequest
                {
                    Query = new EntityQueryExpression
                    {
                        Criteria = new MetadataFilterExpression(LogicalOperator.And)
                        {
                            Conditions =
                            {
                                new MetadataConditionExpression("LogicalName", MetadataConditionOperator.In, batch)
                            }
                        },
                        Properties = new MetadataPropertiesExpression(
                            "LogicalName",
                            "DisplayName",
                            "PrimaryIdAttribute",
                            "PrimaryNameAttribute",
                            "Attributes",
                            "ManyToOneRelationships"),
                        AttributeQuery = new AttributeQueryExpression
                        {
                            Properties = new MetadataPropertiesExpression(
                                "LogicalName",
                                "DisplayName",
                                "AttributeType",
                                "AttributeTypeName",
                                "AttributeOf",
                                "IsPrimaryId",
                                "IsPrimaryName",
                                "IsValidForRead",
                                "OptionSet",
                                "Targets")
                        },
                        RelationshipQuery = new RelationshipQueryExpression
                        {
                            Properties = new MetadataPropertiesExpression(
                                "SchemaName",
                                "ReferencingEntity",
                                "ReferencingAttribute",
                                "ReferencedEntity",
                                "ReferencedAttribute")
                        }
                    }
                };

                var response = (RetrieveMetadataChangesResponse)await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    return service.Execute(request);
                }, ct).ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();

                if (response?.EntityMetadata == null)
                {
                    continue;
                }

                lock (_sync)
                {
                    foreach (EntityMetadata em in response.EntityMetadata)
                    {
                        if (em == null || string.IsNullOrWhiteSpace(em.LogicalName))
                        {
                            continue;
                        }

                        EntityInfo updated = MapDetailedEntity(em);
                        _entities[updated.LogicalName] = updated;
                    }
                }
            }
        }

        private IOrganizationService GetRequiredService()
        {
            lock (_sync)
            {
                if (_service == null)
                {
                    throw new InvalidOperationException("Not connected to a Dataverse environment.");
                }

                return _service;
            }
        }

        private static EntityInfo MapDetailedEntity(EntityMetadata em)
        {
            var attributes = new List<AttributeInfo>();
            if (em.Attributes != null)
            {
                foreach (AttributeMetadata attr in em.Attributes)
                {
                    if (attr == null || string.IsNullOrWhiteSpace(attr.LogicalName))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(attr.AttributeOf) || attr.IsValidForRead == false)
                    {
                        continue;
                    }

                    attributes.Add(new AttributeInfo
                    {
                        LogicalName = attr.LogicalName,
                        DisplayName = GetLabelText(attr.DisplayName),
                        AttributeType = attr.AttributeType?.ToString() ?? attr.AttributeTypeName?.Value ?? string.Empty,
                        IsPrimaryId = attr.IsPrimaryId == true || string.Equals(attr.LogicalName, em.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase),
                        IsPrimaryName = attr.IsPrimaryName == true || string.Equals(attr.LogicalName, em.PrimaryNameAttribute, StringComparison.OrdinalIgnoreCase),
                        Targets = ExtractLookupTargets(attr),
                        Options = ExtractOptions(attr)
                    });
                }
            }

            var relationships = new List<RelationshipInfo>();
            if (em.ManyToOneRelationships != null)
            {
                foreach (OneToManyRelationshipMetadata rel in em.ManyToOneRelationships)
                {
                    if (rel == null ||
                        string.IsNullOrWhiteSpace(rel.ReferencingAttribute) ||
                        string.IsNullOrWhiteSpace(rel.ReferencedEntity) ||
                        string.IsNullOrWhiteSpace(rel.ReferencedAttribute))
                    {
                        continue;
                    }

                    relationships.Add(new RelationshipInfo
                    {
                        SchemaName = rel.SchemaName ?? string.Empty,
                        ReferencingEntity = rel.ReferencingEntity ?? em.LogicalName,
                        ReferencingAttribute = rel.ReferencingAttribute,
                        ReferencedEntity = rel.ReferencedEntity,
                        ReferencedAttribute = rel.ReferencedAttribute
                    });
                }
            }

            return new EntityInfo
            {
                LogicalName = em.LogicalName,
                DisplayName = GetLabelText(em.DisplayName),
                PrimaryIdAttribute = em.PrimaryIdAttribute ?? string.Empty,
                PrimaryNameAttribute = em.PrimaryNameAttribute ?? string.Empty,
                DetailsLoaded = true,
                Attributes = attributes
                    .OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                ManyToOneRelationships = relationships
                    .OrderBy(r => r.ReferencingAttribute, StringComparer.OrdinalIgnoreCase)
                    .ToArray()
            };
        }

        private static IReadOnlyList<string> ExtractLookupTargets(AttributeMetadata attr)
        {
            if (attr is LookupAttributeMetadata lookup && lookup.Targets != null && lookup.Targets.Length > 0)
            {
                return lookup.Targets.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
            }

            return Array.Empty<string>();
        }

        private static IReadOnlyList<OptionValueInfo> ExtractOptions(AttributeMetadata attr)
        {
            if (attr is EnumAttributeMetadata enumAttr && enumAttr.OptionSet?.Options != null)
            {
                return enumAttr.OptionSet.Options
                    .Where(o => o != null && o.Value.HasValue)
                    .Select(o => new OptionValueInfo(o.Value.Value, GetLabelText(o.Label)))
                    .ToArray();
            }

            if (attr is BooleanAttributeMetadata boolAttr && boolAttr.OptionSet != null)
            {
                var list = new List<OptionValueInfo>(2);
                if (boolAttr.OptionSet.TrueOption != null)
                {
                    list.Add(new OptionValueInfo(
                        boolAttr.OptionSet.TrueOption.Value ?? 1,
                        GetLabelText(boolAttr.OptionSet.TrueOption.Label)));
                }

                if (boolAttr.OptionSet.FalseOption != null)
                {
                    list.Add(new OptionValueInfo(
                        boolAttr.OptionSet.FalseOption.Value ?? 0,
                        GetLabelText(boolAttr.OptionSet.FalseOption.Label)));
                }

                return list.ToArray();
            }

            return Array.Empty<OptionValueInfo>();
        }

        private static string GetLabelText(Label label)
        {
            if (label == null)
            {
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(label.UserLocalizedLabel?.Label))
            {
                return label.UserLocalizedLabel.Label;
            }

            if (label.LocalizedLabels != null)
            {
                LocalizedLabel first = label.LocalizedLabels.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l?.Label));
                if (first != null)
                {
                    return first.Label;
                }
            }

            return string.Empty;
        }

        private static EntityInfo SliceEntityForPrompt(
            EntityInfo fullEntity,
            IReadOnlyList<string> tokens,
            HashSet<string> includedEntities)
        {
            if (!fullEntity.DetailsLoaded || fullEntity.Attributes.Count == 0)
            {
                return fullEntity;
            }

            var relevantRelAttrs = new HashSet<string>(
                fullEntity.ManyToOneRelationships
                    .Where(r => includedEntities.Contains(r.ReferencedEntity))
                    .Select(r => r.ReferencingAttribute),
                StringComparer.OrdinalIgnoreCase);

            var scoredAttrs = fullEntity.Attributes
                .Select(attr =>
                {
                    bool isPrimary = attr.IsPrimaryId ||
                                     attr.IsPrimaryName ||
                                     string.Equals(attr.LogicalName, fullEntity.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(attr.LogicalName, fullEntity.PrimaryNameAttribute, StringComparison.OrdinalIgnoreCase);
                    bool isJoinKey = relevantRelAttrs.Contains(attr.LogicalName);
                    bool isCommon = CommonEntityColumns.Contains(attr.LogicalName);
                    int matchScore = ScoreAttribute(attr, tokens);

                    int priority =
                        (isPrimary ? 10000 : 0) +
                        (isJoinKey ? 5000 : 0) +
                        (matchScore * 10) +
                        (isCommon ? 200 : 0);

                    return new
                    {
                        Attribute = attr,
                        MustKeep = isPrimary || isJoinKey || matchScore > 0,
                        Priority = priority
                    };
                })
                .OrderByDescending(x => x.Priority)
                .ThenBy(x => x.Attribute.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var selectedAttributes = new List<AttributeInfo>();
            foreach (var item in scoredAttrs)
            {
                if (item.MustKeep || selectedAttributes.Count < MaxAttributesPerSlicedEntity)
                {
                    selectedAttributes.Add(item.Attribute);
                    if (selectedAttributes.Count >= MaxAttributesPerSlicedEntity && !item.MustKeep)
                    {
                        break;
                    }
                }
            }

            var selectedAttrSet = new HashSet<string>(
                selectedAttributes.Select(a => a.LogicalName),
                StringComparer.OrdinalIgnoreCase);

            RelationshipInfo[] selectedRelationships = fullEntity.ManyToOneRelationships
                .Where(r => includedEntities.Contains(r.ReferencedEntity) || selectedAttrSet.Contains(r.ReferencingAttribute))
                .ToArray();

            return new EntityInfo
            {
                LogicalName = fullEntity.LogicalName,
                DisplayName = fullEntity.DisplayName,
                PrimaryIdAttribute = fullEntity.PrimaryIdAttribute,
                PrimaryNameAttribute = fullEntity.PrimaryNameAttribute,
                DetailsLoaded = true,
                Attributes = selectedAttributes.ToArray(),
                ManyToOneRelationships = selectedRelationships
            };
        }

        private static IReadOnlyList<string> Tokenize(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return Array.Empty<string>();
            }

            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var current = new List<char>();

            void Flush()
            {
                if (current.Count == 0)
                {
                    return;
                }

                string word = new string(current.ToArray()).ToLowerInvariant();
                current.Clear();

                if (word.Length < 2 || StopWords.Contains(word))
                {
                    return;
                }

                tokens.Add(word);

                if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
                {
                    tokens.Add(word.Substring(0, word.Length - 3) + "y");
                }
                else if (word.Length > 3 && word.EndsWith("s", StringComparison.Ordinal) && !word.EndsWith("ss", StringComparison.Ordinal))
                {
                    tokens.Add(word.Substring(0, word.Length - 1));
                }
            }

            foreach (char ch in text)
            {
                if (char.IsLetterOrDigit(ch) || ch == '_')
                {
                    current.Add(ch);
                }
                else
                {
                    Flush();
                }
            }

            Flush();
            return tokens.ToArray();
        }

        private static int ScoreEntity(EntityInfo entity, IReadOnlyList<string> tokens)
        {
            if (tokens.Count == 0)
            {
                return 0;
            }

            int score = ScoreNameAgainstTokens(entity.LogicalName, entity.DisplayName, tokens, exactWeight: 120, wordWeight: 80, prefixWeight: 45, containsWeight: 20);

            if (entity.DetailsLoaded && entity.Attributes.Count > 0)
            {
                int attrContribution = entity.Attributes
                    .Select(a => ScoreAttribute(a, tokens))
                    .Where(s => s > 0)
                    .OrderByDescending(s => s)
                    .Take(3)
                    .Sum();

                score += attrContribution / 2;
            }

            return score;
        }

        private static int ScoreAttribute(AttributeInfo attr, IReadOnlyList<string> tokens)
        {
            if (tokens.Count == 0)
            {
                return 0;
            }

            int score = ScoreNameAgainstTokens(attr.LogicalName, attr.DisplayName, tokens, exactWeight: 80, wordWeight: 55, prefixWeight: 30, containsWeight: 12);

            if (attr.Options != null && attr.Options.Count > 0)
            {
                int bestOptionScore = 0;
                foreach (OptionValueInfo opt in attr.Options)
                {
                    if (string.IsNullOrWhiteSpace(opt.Label))
                    {
                        continue;
                    }

                    int optScore = ScoreTextAgainstTokens(opt.Label, tokens, exactWeight: 50, wordWeight: 35, prefixWeight: 15, containsWeight: 8);
                    if (optScore > bestOptionScore)
                    {
                        bestOptionScore = optScore;
                    }
                }

                score += bestOptionScore;
            }

            return score;
        }

        private static int ScoreNameAgainstTokens(
            string logicalName,
            string displayName,
            IReadOnlyList<string> tokens,
            int exactWeight,
            int wordWeight,
            int prefixWeight,
            int containsWeight)
        {
            int logicalScore = ScoreTextAgainstTokens(logicalName, tokens, exactWeight, wordWeight, prefixWeight, containsWeight);
            int displayScore = ScoreTextAgainstTokens(displayName, tokens, exactWeight, wordWeight, prefixWeight, containsWeight);
            return Math.Max(logicalScore, displayScore);
        }

        private static int ScoreTextAgainstTokens(
            string text,
            IReadOnlyList<string> tokens,
            int exactWeight,
            int wordWeight,
            int prefixWeight,
            int containsWeight)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }

            string normalized = text.Trim();
            string[] parts = normalized.Split(new[] { ' ', '_', '-', '/', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
            int best = 0;

            foreach (string token in tokens)
            {
                if (string.Equals(normalized, token, StringComparison.OrdinalIgnoreCase))
                {
                    best = Math.Max(best, exactWeight);
                    continue;
                }

                foreach (string part in parts)
                {
                    if (string.Equals(part, token, StringComparison.OrdinalIgnoreCase))
                    {
                        best = Math.Max(best, wordWeight);
                    }
                    else if (part.StartsWith(token, StringComparison.OrdinalIgnoreCase) ||
                             token.StartsWith(part, StringComparison.OrdinalIgnoreCase))
                    {
                        best = Math.Max(best, prefixWeight);
                    }
                    else if (part.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        best = Math.Max(best, containsWeight);
                    }
                }
            }

            return best;
        }
    }
}
