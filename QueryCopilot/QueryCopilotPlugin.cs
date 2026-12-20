using System.ComponentModel.Composition;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace QueryCopilot
{
    [Export(typeof(IXrmToolBoxPlugin)),
     ExportMetadata("Name", "Query Copilot"),
     ExportMetadata("Description", "Describe the data you want in plain language and get FetchXML."),
     ExportMetadata("SmallImageBase64", ""),
     ExportMetadata("BigImageBase64", ""),
     ExportMetadata("BackgroundColor", "Lavender"),
     ExportMetadata("PrimaryFontColor", "Black"),
     ExportMetadata("SecondaryFontColor", "Gray")]
    public class QueryCopilotPlugin : PluginBase
    {
        public override IXrmToolBoxPluginControl GetControl() => new QueryCopilotControl();
    }
}
