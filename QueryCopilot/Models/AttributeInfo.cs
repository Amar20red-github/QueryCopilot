using System;
using System.Collections.Generic;

namespace QueryCopilot.Models
{
    /// <summary>
    /// Represents a single option value and label for a picklist, state, status, or boolean attribute.
    /// </summary>
    public sealed class OptionValueInfo
    {
        public int Value { get; set; }
        public string Label { get; set; } = string.Empty;

        public OptionValueInfo()
        {
        }

        public OptionValueInfo(int value, string label)
        {
            Value = value;
            Label = label ?? string.Empty;
        }
    }

    /// <summary>
    /// Represents metadata for a single Dataverse table column.
    /// </summary>
    public sealed class AttributeInfo
    {
        public string LogicalName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string AttributeType { get; set; } = string.Empty;
        public bool IsPrimaryId { get; set; }
        public bool IsPrimaryName { get; set; }
        public IReadOnlyList<string> Targets { get; set; } = Array.Empty<string>();
        public IReadOnlyList<OptionValueInfo> Options { get; set; } = Array.Empty<OptionValueInfo>();
    }

    /// <summary>
    /// Represents a Dataverse many-to-one (N:1) relationship for FetchXML link-entity joins.
    /// </summary>
    public sealed class RelationshipInfo
    {
        public string SchemaName { get; set; } = string.Empty;
        public string ReferencingEntity { get; set; } = string.Empty;
        public string ReferencingAttribute { get; set; } = string.Empty;
        public string ReferencedEntity { get; set; } = string.Empty;
        public string ReferencedAttribute { get; set; } = string.Empty;
    }
}
