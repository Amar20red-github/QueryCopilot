using System;
using System.Collections.Generic;

namespace QueryCopilot.Models
{
    /// <summary>
    /// Represents metadata for a Dataverse table (lightweight header or detailed with attributes and relationships).
    /// </summary>
    public sealed class EntityInfo
    {
        public string LogicalName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string PrimaryIdAttribute { get; set; } = string.Empty;
        public string PrimaryNameAttribute { get; set; } = string.Empty;
        public bool DetailsLoaded { get; set; }
        public IReadOnlyList<AttributeInfo> Attributes { get; set; } = Array.Empty<AttributeInfo>();
        public IReadOnlyList<RelationshipInfo> ManyToOneRelationships { get; set; } = Array.Empty<RelationshipInfo>();
    }
}
