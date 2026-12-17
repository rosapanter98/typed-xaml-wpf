using System;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using XamlToCSharpGenerator.Core.Models;
using XamlToCSharpGenerator.WPF.Binding;
using XamlToCSharpGenerator.WPF.Framework;

namespace XamlToCSharpGenerator.WPF.Native;

internal sealed partial class WpfNativeMarkupRewriter
{
    // Emit ordinary WPF transitions on the template itself. Never change a running
    // control's style or overwrite a transition chosen by a template author.
    internal void ApplyVisualTransition(XamlObjectNode group, string whenTrue, string whenFalse,
        int duration, BindingContext context)
    {
        if (!elements.TryGetValue((group.Line, group.Column), out var matches) || matches.Length != 1)
            return;
        var element = matches[0];
        XNamespace wpf = WpfXmlNamespaces.Presentation;
        var name = wpf + "VisualStateGroup.Transitions";
        var transitions = element.Element(name);
        if (transitions != null && transitions.Annotation<GeneratedTransitions>() == null) return;
        if (transitions == null)
        {
            if (element.Attribute("Transitions") != null) return;
            transitions = new XElement(name);
            transitions.AddAnnotation(new GeneratedTransitions());
            element.AddFirst(transitions);
        }

        var value = TimeSpan.FromMilliseconds(duration).ToString("c", CultureInfo.InvariantCulture);
        Add(whenTrue, whenFalse);
        Add(whenFalse, whenTrue);

        void Add(string from, string to)
        {
            if (transitions.Elements().Any(e => (string?)e.Attribute("From") == from && (string?)e.Attribute("To") == to))
                return;
            transitions.Add(new XElement(wpf + "VisualTransition", new XAttribute("From", from),
                new XAttribute("To", to), new XAttribute("GeneratedDuration", value)));
        }
    }

    private sealed class GeneratedTransitions { }
}
