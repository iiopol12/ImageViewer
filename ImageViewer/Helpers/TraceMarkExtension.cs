using System;
using System.Windows.Markup;

namespace ImageViewer.Helpers
{
    public sealed class TraceMarkExtension : MarkupExtension
    {
        public TraceMarkExtension()
        {
        }

        public TraceMarkExtension(string name)
        {
            Name = name;
        }

        public string Name { get; set; } = string.Empty;

        public override object? ProvideValue(IServiceProvider serviceProvider)
        {
            StartupTrace.Log($"XAML 標記：{Name}");
            return null;
        }
    }
}
