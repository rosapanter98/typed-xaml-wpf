using Microsoft.CodeAnalysis;
using Xunit;
using static TypedXaml.Wpf.Native.Tests.WpfComponentGeneratorTests;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfComponentEventTests
{
    [Fact]
    public void Supports_separate_owners_and_multiple_events()
    {
        var (assembly, result) = Compile("""
            using System.Windows;
            using TypedXaml.Wpf;
            [RoutedEvent("Submitted"), RoutedEvent("PreviewSubmitted", Strategy = RoutingStrategy.Tunnel)]
            public partial class Editor : UIElement
            {
                public void Submit() { RaisePreviewSubmitted(); RaiseSubmitted(); }
            }

            [RoutedEvent("Submitted", Strategy = RoutingStrategy.Direct)]
            public partial class Item : ContentElement
            {
                public void Submit() => RaiseSubmitted();
            }

            public class Listener
            {
                public void Attach(Editor editor, Item item, RoutedEventHandler listener)
                {
                    editor.Submitted += listener;
                    editor.PreviewSubmitted += listener;
                    item.Submitted += listener;
                    item.AddHandler(Editor.SubmittedEvent, listener);
                }
            }
            """);
        Assert.Empty(result.Diagnostics);
        Assert.DoesNotContain(assembly.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("[RoutedEvent(\"Done\")] class A : UIElement { }", "TX2506")]
    [InlineData("[RoutedEvent(\"Done\")] partial class A : DependencyObject { }", "TX2506")]
    [InlineData("[RoutedEvent(\"Done\")] partial class A<T> : UIElement { }", "TX2506")]
    [InlineData("[RoutedEvent(\"Bad name\")] partial class A : UIElement { }", "TX2506")]
    [InlineData("[RoutedEvent(\"Done\", Strategy = (RoutingStrategy)99)] partial class A : UIElement { }", "TX2506")]
    [InlineData("[RoutedEvent(\"Done\"), RoutedEvent(\"Done\")] partial class A : UIElement { }", "TX2504")]
    [InlineData("[RoutedEvent(\"Done\"), RoutedEvent(\"DoneEvent\")] partial class A : UIElement { }", "TX2504")]
    [InlineData("[RoutedEvent(\"Done\")] partial class A : B { } [RoutedEvent(\"Done\")] partial class B : UIElement { }", "TX2504")]
    [InlineData("[RoutedEvent(\"DoneEvent\")] partial class A : B { } [RoutedEvent(\"Done\")] partial class B : UIElement { }", "TX2504")]
    [InlineData("[RoutedEvent(\"MouseDown\")] partial class A : UIElement { }", "TX2504")]
    [InlineData("[RoutedEvent(\"Done\")] partial class A : UIElement { public int DoneEvent; }", "TX2504")]
    [InlineData("[RoutedEvent(\"Done\")] partial class A : UIElement { void RaiseDone() { } }", "TX2504")]
    public void Reports_invalid_declarations_at_the_attribute(string declaration, string expected)
    {
        var (_, result) = Compile("using TypedXaml.Wpf; using System.Windows;\n" + declaration);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(expected, diagnostic.Id);
        Assert.Equal(1, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }
}
