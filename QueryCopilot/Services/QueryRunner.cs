using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using QueryCopilot.Models;

namespace QueryCopilot.Services
{
    /// <summary>
    /// Holds the tabular result and execution metadata from a FetchXML query run.
    /// </summary>
    public sealed class QueryRunResult
    {
        public DataTable Table { get; set; } = new DataTable();
        public int RowCount { get; set; }
        public bool WasCapped { get; set; }
        public int MaxRowsCap { get; set; }
        public bool IsAggregate { get; set; }
        public string ExecutedFetchXml { get; set; } = string.Empty;

        public string FormatRowCountLabel()
        {
            if (WasCapped)
            {
                return $"{RowCount} rows (capped at {MaxRowsCap})";
            }

            return RowCount == 1 ? "1 row" : $"{RowCount} rows";
        }
    }

    /// <summary>
    /// Validates, dry-runs, and executes read-only FetchXML queries against Dataverse.
    /// </summary>
    public interface IQueryExecutor
    {
        Task<IReadOnlyList<string>> ValidateAsync(string fetchXml, CancellationToken ct);
        Task<QueryRunResult> DryRunAsync(string fetchXml, CancellationToken ct);
        Task<QueryRunResult> RunAsync(string fetchXml, int maxRowsFetched, CancellationToken ct);
    }

    /// <summary>
    /// Validates FetchXML against schema metadata and executes read-only RetrieveMultiple queries.
    /// </summary>
    public sealed class QueryRunner : IQueryExecutor
    {
        private const int DataverseMaxPageSize = 5000;

        private readonly ISchemaProvider _schemaProvider;
        private readonly object _sync = new object();
        private IOrganizationService _service;
        private Func<FetchExpression, EntityCollection> _customExecutor;

        public QueryRunner(ISchemaProvider schemaProvider, IOrganizationService service = null)
        {
            _schemaProvider = schemaProvider ?? throw new ArgumentNullException(nameof(schemaProvider));
            _service = service;
        }

        public QueryRunner(ISchemaProvider schemaProvider, Func<FetchExpression, EntityCollection> executor)
        {
            _schemaProvider = schemaProvider ?? throw new ArgumentNullException(nameof(schemaProvider));
            _customExecutor = executor ?? throw new ArgumentNullException(nameof(executor));
        }

        public void SetService(IOrganizationService service)
        {
            lock (_sync)
            {
                _service = service;
            }
        }

        public async Task<IReadOnlyList<string>> ValidateAsync(string fetchXml, CancellationToken ct)
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(fetchXml))
            {
                problems.Add("FetchXML query is empty.");
                return problems;
            }

            XDocument doc;
            try
            {
                doc = XDocument.Parse(fetchXml, LoadOptions.None);
            }
            catch (XmlException ex)
            {
                problems.Add($"Invalid XML: {ex.Message}");
                return problems;
            }

            XElement root = doc.Root;
            if (root == null || !string.Equals(root.Name.LocalName, "fetch", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add("Root XML element must be <fetch>.");
                return problems;
            }

            if (doc.Descendants().Any(e => string.Equals(e.Name.LocalName, "all-attributes", StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add("<all-attributes/> is not allowed. Specify explicit <attribute name=\"...\" /> elements.");
            }

            List<XElement> entityElements = root.Elements()
                .Where(e => string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (entityElements.Count != 1)
            {
                problems.Add("<fetch> must contain exactly one <entity> element.");
                return problems;
            }

            XElement rootEntityElement = entityElements[0];
            string rootEntityName = GetAttr(rootEntityElement, "name");
            if (string.IsNullOrWhiteSpace(rootEntityName))
            {
                problems.Add("<entity> must specify a 'name' attribute.");
                return problems;
            }

            // Preload metadata for the root entity and every link-entity in the query.
            var referencedEntityNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootEntityName };
            foreach (XElement link in rootEntityElement.Descendants().Where(e => string.Equals(e.Name.LocalName, "link-entity", StringComparison.OrdinalIgnoreCase)))
            {
                string linkName = GetAttr(link, "name");
                if (!string.IsNullOrWhiteSpace(linkName))
                {
                    referencedEntityNames.Add(linkName);
                }
            }

            var entityMetadata = new Dictionary<string, EntityInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in referencedEntityNames)
            {
                ct.ThrowIfCancellationRequested();
                EntityInfo info = await _schemaProvider.GetEntityDetailsAsync(name, ct).ConfigureAwait(false);
                if (info == null)
                {
                    problems.Add($"Table '{name}' does not exist in Dataverse metadata.");
                }
                else
                {
                    entityMetadata[info.LogicalName] = info;
                }
            }

            // Collect link-entity aliases across the query so <condition entityname="..." /> and <order entityname="..." /> can be validated.
            var aliasMap = new Dictionary<string, EntityInfo>(StringComparer.OrdinalIgnoreCase);
            if (entityMetadata.TryGetValue(rootEntityName, out EntityInfo rootInfo))
            {
                string rootAlias = GetAttr(rootEntityElement, "alias");
                if (!string.IsNullOrWhiteSpace(rootAlias))
                {
                    aliasMap[rootAlias] = rootInfo;
                }
            }

            foreach (XElement link in rootEntityElement.Descendants().Where(e => string.Equals(e.Name.LocalName, "link-entity", StringComparison.OrdinalIgnoreCase)))
            {
                string linkName = GetAttr(link, "name");
                string linkAlias = GetAttr(link, "alias");
                string aliasKey = string.IsNullOrWhiteSpace(linkAlias) ? linkName : linkAlias;
                if (!string.IsNullOrWhiteSpace(linkName) &&
                    !string.IsNullOrWhiteSpace(aliasKey) &&
                    entityMetadata.TryGetValue(linkName, out EntityInfo linkInfo))
                {
                    aliasMap[aliasKey] = linkInfo;
                }
            }

            // Collect declared attribute aliases for aggregate <order alias="..." /> validation.
            var declaredAttributeAliases = new HashSet<string>(
                doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "attribute", StringComparison.OrdinalIgnoreCase))
                    .Select(e => GetAttr(e, "alias"))
                    .Where(a => !string.IsNullOrWhiteSpace(a)),
                StringComparer.OrdinalIgnoreCase);

            ValidateEntityNode(rootEntityElement, entityMetadata, aliasMap, declaredAttributeAliases, problems);
            return problems;
        }

        public async Task<QueryRunResult> DryRunAsync(string fetchXml, CancellationToken ct)
        {
            XDocument doc = ParseFetchRoot(fetchXml, out XElement root);
            bool isAggregate = IsAggregateQuery(root);

            string dryRunXml;
            if (isAggregate)
            {
                dryRunXml = fetchXml;
            }
            else
            {
                RemoveAttributeIgnoreCase(root, "count");
                RemoveAttributeIgnoreCase(root, "page");
                RemoveAttributeIgnoreCase(root, "paging-cookie");
                SetAttributeIgnoreCase(root, "top", "1");
                dryRunXml = doc.ToString(SaveOptions.DisableFormatting);
            }

            EntityCollection collection = await ExecuteRetrieveMultipleAsync(dryRunXml, isAggregate, ct).ConfigureAwait(false);
            IReadOnlyList<string> expectedColumns = ExtractExpectedColumns(root);
            var entities = collection?.Entities?.ToList() ?? new List<Entity>();
            DataTable table = BuildDataTable(entities, expectedColumns);

            return new QueryRunResult
            {
                Table = table,
                RowCount = table.Rows.Count,
                WasCapped = false,
                MaxRowsCap = isAggregate ? 0 : 1,
                IsAggregate = isAggregate,
                ExecutedFetchXml = dryRunXml
            };
        }

        public async Task<QueryRunResult> RunAsync(string fetchXml, int maxRowsFetched, CancellationToken ct)
        {
            if (maxRowsFetched <= 0)
            {
                maxRowsFetched = DataverseMaxPageSize;
            }

            XDocument doc = ParseFetchRoot(fetchXml, out XElement root);
            bool isAggregate = IsAggregateQuery(root);
            IReadOnlyList<string> expectedColumns = ExtractExpectedColumns(root);

            if (isAggregate)
            {
                EntityCollection aggregateResult = await ExecuteRetrieveMultipleAsync(fetchXml, isAggregate: true, ct).ConfigureAwait(false);
                var aggEntities = aggregateResult?.Entities?.ToList() ?? new List<Entity>();
                DataTable aggTable = BuildDataTable(aggEntities, expectedColumns);

                return new QueryRunResult
                {
                    Table = aggTable,
                    RowCount = aggTable.Rows.Count,
                    WasCapped = false,
                    MaxRowsCap = maxRowsFetched,
                    IsAggregate = true,
                    ExecutedFetchXml = fetchXml
                };
            }

            string topValue = GetAttr(root, "top");
            if (!string.IsNullOrWhiteSpace(topValue) && int.TryParse(topValue, out int requestedTop) && requestedTop > 0)
            {
                if (requestedTop <= DataverseMaxPageSize && requestedTop <= maxRowsFetched)
                {
                    EntityCollection singleResult = await ExecuteRetrieveMultipleAsync(fetchXml, isAggregate: false, ct).ConfigureAwait(false);
                    var singleEntities = singleResult?.Entities?.ToList() ?? new List<Entity>();
                    DataTable singleTable = BuildDataTable(singleEntities, expectedColumns);

                    return new QueryRunResult
                    {
                        Table = singleTable,
                        RowCount = singleTable.Rows.Count,
                        WasCapped = false,
                        MaxRowsCap = maxRowsFetched,
                        IsAggregate = false,
                        ExecutedFetchXml = fetchXml
                    };
                }

                // If top exceeds maxRowsFetched or Dataverse page size, switch to capped paging.
                maxRowsFetched = Math.Min(requestedTop, maxRowsFetched);
                RemoveAttributeIgnoreCase(root, "top");
            }

            var allEntities = new List<Entity>();
            int pageNumber = 1;
            string pagingCookie = null;
            bool moreRecords = false;
            string lastExecutedXml = fetchXml;

            while (allEntities.Count < maxRowsFetched)
            {
                ct.ThrowIfCancellationRequested();

                int remaining = maxRowsFetched - allEntities.Count;
                int pageSize = Math.Min(DataverseMaxPageSize, remaining);

                SetAttributeIgnoreCase(root, "page", pageNumber.ToString());
                SetAttributeIgnoreCase(root, "count", pageSize.ToString());
                if (!string.IsNullOrEmpty(pagingCookie))
                {
                    SetAttributeIgnoreCase(root, "paging-cookie", pagingCookie);
                }
                else
                {
                    RemoveAttributeIgnoreCase(root, "paging-cookie");
                }

                lastExecutedXml = doc.ToString(SaveOptions.DisableFormatting);
                EntityCollection pageResult = await ExecuteRetrieveMultipleAsync(lastExecutedXml, isAggregate: false, ct).ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();

                if (pageResult?.Entities != null && pageResult.Entities.Count > 0)
                {
                    foreach (Entity entity in pageResult.Entities)
                    {
                        if (allEntities.Count >= maxRowsFetched)
                        {
                            break;
                        }

                        allEntities.Add(entity);
                    }
                }

                moreRecords = pageResult != null && pageResult.MoreRecords;
                pagingCookie = pageResult?.PagingCookie;

                if (!moreRecords || string.IsNullOrEmpty(pagingCookie) || pageResult.Entities == null || pageResult.Entities.Count == 0)
                {
                    break;
                }

                pageNumber++;
            }

            DataTable table = BuildDataTable(allEntities, expectedColumns);
            bool wasCapped = moreRecords && allEntities.Count >= maxRowsFetched;

            return new QueryRunResult
            {
                Table = table,
                RowCount = table.Rows.Count,
                WasCapped = wasCapped,
                MaxRowsCap = maxRowsFetched,
                IsAggregate = false,
                ExecutedFetchXml = lastExecutedXml
            };
        }

        private async Task<EntityCollection> ExecuteRetrieveMultipleAsync(string fetchXml, bool isAggregate, CancellationToken ct)
        {
            Func<FetchExpression, EntityCollection> executor = GetExecutor();

            try
            {
                return await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    return executor(new FetchExpression(fetchXml));
                }, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (FaultException<OrganizationServiceFault> ex)
            {
                throw WrapDataverseException(ex, isAggregate);
            }
            catch (Exception ex)
            {
                throw WrapDataverseException(ex, isAggregate);
            }
        }

        private Func<FetchExpression, EntityCollection> GetExecutor()
        {
            lock (_sync)
            {
                if (_customExecutor != null)
                {
                    return _customExecutor;
                }

                if (_service == null)
                {
                    throw new InvalidOperationException("Not connected to a Dataverse environment.");
                }

                IOrganizationService service = _service;
                return fetch => service.RetrieveMultiple(fetch);
            }
        }

        private static InvalidOperationException WrapDataverseException(Exception ex, bool isAggregate)
        {
            string message = ex.Message ?? "Dataverse query execution failed.";
            if (isAggregate)
            {
                bool isAggregateLimit =
                    message.IndexOf("AggregateQueryRecordLimit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("50000", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    message.IndexOf("50,000", StringComparison.OrdinalIgnoreCase) >= 0;

                string guidance = isAggregateLimit
                    ? "Dataverse enforces a 50,000-record limit on aggregate queries. Add narrower filter conditions and retry."
                    : "Note: Dataverse aggregate queries cannot process more than 50,000 matching records.";

                return new InvalidOperationException($"{message} {guidance}", ex);
            }

            return new InvalidOperationException(message, ex);
        }

        private static void ValidateEntityNode(
            XElement entityElement,
            Dictionary<string, EntityInfo> entityMetadata,
            Dictionary<string, EntityInfo> aliasMap,
            HashSet<string> declaredAttributeAliases,
            List<string> problems)
        {
            string entityName = GetAttr(entityElement, "name");
            entityMetadata.TryGetValue(entityName, out EntityInfo currentEntity);

            foreach (XElement child in entityElement.Elements())
            {
                string tag = child.Name.LocalName;

                if (string.Equals(tag, "attribute", StringComparison.OrdinalIgnoreCase))
                {
                    string attrName = GetAttr(child, "name");
                    if (string.IsNullOrWhiteSpace(attrName))
                    {
                        problems.Add($"<attribute> inside '{entityName}' must specify a 'name' attribute.");
                    }
                    else if (currentEntity != null && !HasAttribute(currentEntity, attrName))
                    {
                        problems.Add($"Column '{attrName}' does not exist on table '{currentEntity.LogicalName}'.");
                    }
                }
                else if (string.Equals(tag, "filter", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateFilterNode(child, currentEntity, aliasMap, problems);
                }
                else if (string.Equals(tag, "order", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateOrderNode(child, currentEntity, aliasMap, declaredAttributeAliases, problems);
                }
                else if (string.Equals(tag, "link-entity", StringComparison.OrdinalIgnoreCase))
                {
                    string linkedName = GetAttr(child, "name");
                    string fromAttr = GetAttr(child, "from");
                    string toAttr = GetAttr(child, "to");

                    if (string.IsNullOrWhiteSpace(linkedName))
                    {
                        problems.Add($"<link-entity> inside '{entityName}' must specify a 'name' attribute.");
                    }

                    if (string.IsNullOrWhiteSpace(fromAttr) || string.IsNullOrWhiteSpace(toAttr))
                    {
                        problems.Add($"<link-entity name='{linkedName}'> must specify both 'from' and 'to' attributes.");
                    }
                    else
                    {
                        if (entityMetadata.TryGetValue(linkedName, out EntityInfo linkedEntity) && !HasAttribute(linkedEntity, fromAttr))
                        {
                            problems.Add($"<link-entity name='{linkedName}'> 'from' column '{fromAttr}' does not exist on table '{linkedEntity.LogicalName}'.");
                        }

                        if (currentEntity != null && !HasAttribute(currentEntity, toAttr))
                        {
                            problems.Add($"<link-entity name='{linkedName}'> 'to' column '{toAttr}' does not exist on parent table '{currentEntity.LogicalName}'.");
                        }
                    }

                    ValidateEntityNode(child, entityMetadata, aliasMap, declaredAttributeAliases, problems);
                }
            }
        }

        private static void ValidateFilterNode(
            XElement filterElement,
            EntityInfo enclosingEntity,
            Dictionary<string, EntityInfo> aliasMap,
            List<string> problems)
        {
            foreach (XElement child in filterElement.Elements())
            {
                string tag = child.Name.LocalName;
                if (string.Equals(tag, "filter", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateFilterNode(child, enclosingEntity, aliasMap, problems);
                }
                else if (string.Equals(tag, "condition", StringComparison.OrdinalIgnoreCase))
                {
                    string attrName = GetAttr(child, "attribute");
                    string entityAlias = GetAttr(child, "entityname");

                    if (string.IsNullOrWhiteSpace(attrName))
                    {
                        problems.Add("<condition> must specify an 'attribute' attribute.");
                        continue;
                    }

                    EntityInfo targetEntity = enclosingEntity;
                    if (!string.IsNullOrWhiteSpace(entityAlias))
                    {
                        if (!aliasMap.TryGetValue(entityAlias, out targetEntity))
                        {
                            problems.Add($"<condition> references unknown link-entity alias '{entityAlias}'.");
                            continue;
                        }
                    }

                    if (targetEntity != null && !HasAttribute(targetEntity, attrName))
                    {
                        problems.Add($"Condition column '{attrName}' does not exist on table '{targetEntity.LogicalName}'.");
                    }
                }
            }
        }

        private static void ValidateOrderNode(
            XElement orderElement,
            EntityInfo enclosingEntity,
            Dictionary<string, EntityInfo> aliasMap,
            HashSet<string> declaredAttributeAliases,
            List<string> problems)
        {
            string orderAlias = GetAttr(orderElement, "alias");
            string orderAttr = GetAttr(orderElement, "attribute");
            string entityAlias = GetAttr(orderElement, "entityname");

            if (!string.IsNullOrWhiteSpace(orderAlias) && string.IsNullOrWhiteSpace(orderAttr))
            {
                if (declaredAttributeAliases.Count > 0 && !declaredAttributeAliases.Contains(orderAlias))
                {
                    problems.Add($"<order alias='{orderAlias}'> does not match any <attribute alias='...' /> in the query.");
                }

                return;
            }

            if (string.IsNullOrWhiteSpace(orderAttr))
            {
                problems.Add("<order> must specify either an 'attribute' or an aggregate 'alias'.");
                return;
            }

            EntityInfo targetEntity = enclosingEntity;
            if (!string.IsNullOrWhiteSpace(entityAlias))
            {
                if (!aliasMap.TryGetValue(entityAlias, out targetEntity))
                {
                    problems.Add($"<order> references unknown link-entity alias '{entityAlias}'.");
                    return;
                }
            }

            if (targetEntity != null && !HasAttribute(targetEntity, orderAttr))
            {
                problems.Add($"Order column '{orderAttr}' does not exist on table '{targetEntity.LogicalName}'.");
            }
        }

        private static bool HasAttribute(EntityInfo entity, string attributeLogicalName)
        {
            if (entity == null || string.IsNullOrWhiteSpace(attributeLogicalName))
            {
                return false;
            }

            if (string.Equals(entity.PrimaryIdAttribute, attributeLogicalName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entity.PrimaryNameAttribute, attributeLogicalName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return entity.Attributes.Any(a => string.Equals(a.LogicalName, attributeLogicalName, StringComparison.OrdinalIgnoreCase));
        }

        private static XDocument ParseFetchRoot(string fetchXml, out XElement root)
        {
            if (string.IsNullOrWhiteSpace(fetchXml))
            {
                throw new InvalidOperationException("FetchXML query is empty.");
            }

            XDocument doc;
            try
            {
                doc = XDocument.Parse(fetchXml, LoadOptions.None);
            }
            catch (XmlException ex)
            {
                throw new InvalidOperationException($"Invalid FetchXML XML: {ex.Message}", ex);
            }

            root = doc.Root;
            if (root == null || !string.Equals(root.Name.LocalName, "fetch", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Root XML element must be <fetch>.");
            }

            return doc;
        }

        private static bool IsAggregateQuery(XElement fetchRoot)
        {
            string aggregate = GetAttr(fetchRoot, "aggregate");
            return string.Equals(aggregate, "true", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(aggregate, "1", StringComparison.OrdinalIgnoreCase);
        }

        private static IReadOnlyList<string> ExtractExpectedColumns(XElement fetchRoot)
        {
            var columns = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            XElement entityElement = fetchRoot.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase));
            if (entityElement == null)
            {
                return columns;
            }

            CollectEntityColumns(entityElement, prefix: null, columns, seen);
            return columns;
        }

        private static void CollectEntityColumns(XElement element, string prefix, List<string> columns, HashSet<string> seen)
        {
            foreach (XElement child in element.Elements())
            {
                if (string.Equals(child.Name.LocalName, "attribute", StringComparison.OrdinalIgnoreCase))
                {
                    string alias = GetAttr(child, "alias");
                    string name = GetAttr(child, "name");
                    string colName = !string.IsNullOrWhiteSpace(alias)
                        ? alias
                        : string.IsNullOrWhiteSpace(prefix) ? name : $"{prefix}.{name}";

                    if (!string.IsNullOrWhiteSpace(colName) && seen.Add(colName))
                    {
                        columns.Add(colName);
                    }
                }
                else if (string.Equals(child.Name.LocalName, "link-entity", StringComparison.OrdinalIgnoreCase))
                {
                    string linkAlias = GetAttr(child, "alias");
                    string linkName = GetAttr(child, "name");
                    string nextPrefix = !string.IsNullOrWhiteSpace(linkAlias) ? linkAlias : linkName;
                    CollectEntityColumns(child, nextPrefix, columns, seen);
                }
            }
        }

        public static DataTable BuildDataTable(IReadOnlyList<Entity> entities, IReadOnlyList<string> preferredColumnOrder = null)
        {
            var table = new DataTable();
            var columnSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (preferredColumnOrder != null)
            {
                foreach (string col in preferredColumnOrder)
                {
                    if (!string.IsNullOrWhiteSpace(col) && columnSet.Add(col))
                    {
                        table.Columns.Add(col, typeof(string));
                    }
                }
            }

            if (entities != null)
            {
                foreach (Entity entity in entities)
                {
                    if (entity == null)
                    {
                        continue;
                    }

                    foreach (string key in entity.Attributes.Keys)
                    {
                        if (columnSet.Add(key))
                        {
                            table.Columns.Add(key, typeof(string));
                        }
                    }
                }

                foreach (Entity entity in entities)
                {
                    if (entity == null)
                    {
                        continue;
                    }

                    DataRow row = table.NewRow();
                    foreach (DataColumn column in table.Columns)
                    {
                        if (!entity.Attributes.TryGetValue(column.ColumnName, out object rawValue) || rawValue == null)
                        {
                            row[column] = DBNull.Value;
                            continue;
                        }

                        entity.FormattedValues.TryGetValue(column.ColumnName, out string formatted);
                        row[column] = FormatAttributeValue(rawValue, formatted);
                    }

                    table.Rows.Add(row);
                }
            }

            return table;
        }

        private static object FormatAttributeValue(object rawValue, string formattedValue)
        {
            if (rawValue == null)
            {
                return DBNull.Value;
            }

            if (rawValue is AliasedValue aliased)
            {
                return FormatAttributeValue(aliased.Value, formattedValue);
            }

            if (rawValue is OptionSetValue opt)
            {
                return !string.IsNullOrEmpty(formattedValue) ? formattedValue : opt.Value.ToString();
            }

            if (rawValue is OptionSetValueCollection optCollection)
            {
                if (!string.IsNullOrEmpty(formattedValue))
                {
                    return formattedValue;
                }

                return string.Join("; ", optCollection.Select(o => o.Value.ToString()));
            }

            if (rawValue is EntityReference entityRef)
            {
                if (!string.IsNullOrEmpty(formattedValue))
                {
                    return formattedValue;
                }

                return !string.IsNullOrEmpty(entityRef.Name) ? entityRef.Name : entityRef.Id.ToString();
            }

            if (rawValue is Money money)
            {
                return !string.IsNullOrEmpty(formattedValue) ? formattedValue : money.Value.ToString("G");
            }

            if (rawValue is DateTime dt)
            {
                return !string.IsNullOrEmpty(formattedValue) ? formattedValue : dt.ToString("yyyy-MM-dd HH:mm:ss");
            }

            if (rawValue is bool b)
            {
                return !string.IsNullOrEmpty(formattedValue) ? formattedValue : b.ToString();
            }

            if (!string.IsNullOrEmpty(formattedValue) && !(rawValue is string))
            {
                return formattedValue;
            }

            return rawValue.ToString();
        }

        private static string GetAttr(XElement element, string attributeName)
        {
            XAttribute attr = element?.Attributes()
                .FirstOrDefault(a => string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase));
            return attr?.Value?.Trim() ?? string.Empty;
        }

        private static void SetAttributeIgnoreCase(XElement element, string attributeName, string value)
        {
            RemoveAttributeIgnoreCase(element, attributeName);
            element.SetAttributeValue(attributeName, value);
        }

        private static void RemoveAttributeIgnoreCase(XElement element, string attributeName)
        {
            List<XAttribute> matches = element.Attributes()
                .Where(a => string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (XAttribute attr in matches)
            {
                attr.Remove();
            }
        }
    }
}
