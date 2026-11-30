using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Native.WPF.Compiler;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeUnnamedEventProofTests
{
    private const string RootSource = "namespace ProofApp { public partial class View { } }";
    private const string ReceiverSource = "namespace Custom { public class Widget { public event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } } }";
    private static readonly ImmutableArray<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(new[] { typeof(System.Windows.Controls.Button).Assembly.Location,
                typeof(System.Windows.RoutedEventHandler).Assembly.Location, typeof(System.Windows.DependencyObject).Assembly.Location })
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();

    [Theory]
    [InlineData("System.Windows.Controls.Button", "Click", "System.Windows.Controls.Primitives.ButtonBase")]
    [InlineData("System.Windows.Controls.MenuItem", "Click", "System.Windows.Controls.MenuItem")]
    [InlineData("System.Windows.Controls.Button", "Loaded", "System.Windows.FrameworkElement")]
    public void ActualWpfClassAndInheritedEvents_KeepExactReceiverAndDeclaringIdentities(string type, string eventName, string owner)
    {
        var compilation = Create(RootSource);
        var descriptor = Descriptor(compilation, type, eventName);
        var receiver = Assert.Single(Proof(compilation, [descriptor]).Elements("Receiver"));
        Assert.Equal("global::" + type, (string?)receiver.Attribute("ReceiverType"));
        Assert.Equal(type, (string?)receiver.Attribute("CastType"));
        Assert.Equal("global::" + owner, (string?)receiver.Attribute("EventDeclaringType"));
        AssertDescriptor(descriptor, receiver);
        Assert.Single(compilation.SyntaxTrees);
        Assert.Empty(compilation.GetTypeByMetadataName("ProofApp.View")!.GetMembers("__WxsgCSharpEventProof"));
    }

    [Fact]
    public void SourceReceiverAndMultipleFrameworkReceivers_AreProvenWithoutHandlerLookupOrApplicationCompilation()
    {
        var compilation = Create("""
            namespace ProofApp { public partial class View { public View() { InitializeComponent(); } } }
            namespace Custom {
                public class Base { public event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } }
                public class Widget : Base { }
            }
            """);
        Assert.Contains(compilation.GetDiagnostics(), diagnostic => diagnostic.Id == "CS0103");
        var descriptors = new[] { Descriptor(compilation, "Custom.Widget", "Fire"),
            Descriptor(compilation, "System.Windows.Controls.Button", "Click"), Descriptor(compilation, "System.Windows.Controls.MenuItem", "Click") };
        var proof = Proof(compilation, descriptors);
        Assert.Equal(3, proof.Elements("Receiver").Count());
        Assert.Equal("global::Custom.Base", (string?)proof.Elements("Receiver").First().Attribute("EventDeclaringType"));
        foreach (var pair in descriptors.Zip(proof.Elements("Receiver"))) AssertDescriptor(pair.First, pair.Second);
        Assert.Single(compilation.SyntaxTrees);
    }

    [Fact]
    public void NonnullableSourceEvent_WithWarningsAsErrors_RetainsReceiverProof()
    {
        var compilation = Create(RootSource + ReceiverSource).WithOptions(
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable,
                generalDiagnosticOption: ReportDiagnostic.Error));
        Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var descriptor = Descriptor(compilation, "Custom.Widget", "Fire");
        AssertDescriptor(descriptor, Assert.Single(Proof(compilation, [descriptor]).Elements("Receiver")));
        Assert.Single(compilation.SyntaxTrees);
    }

    [Theory]
    [InlineData("namespace-shadow")]
    [InlineData("type-shadow")]
    [InlineData("source-shadow")]
    [InlineData("global-alias")]
    public void CastBindingShadows_AreRejectedWhileTheExistingRootDelegateProofStillSucceeds(string shape)
    {
        var original = Create(RootSource + ReceiverSource);
        var descriptor = Descriptor(original, shape == "source-shadow" ? "System.Windows.Controls.Button" : "Custom.Widget",
            shape == "source-shadow" ? "Click" : "Fire");
        var shadow = shape switch
        {
            "namespace-shadow" => "namespace ProofApp.Custom { public class Widget { } }",
            "type-shadow" => "namespace ProofApp { public partial class View { public class Custom { public class Widget { } } } }",
            "source-shadow" => "namespace System.Windows.Controls { public class Button { public event global::System.Windows.RoutedEventHandler Click { add { } remove { } } } }",
            _ => "global using Custom = Aliases.Custom; namespace Aliases.Custom { public class Widget { } }"
        };
        var compilation = original.AddSyntaxTrees(CSharpSyntaxTree.ParseText(shadow));
        Assert.NotEmpty(NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken));
        Assert.Empty(Proof(compilation, [descriptor]).Elements("Receiver"));
        Assert.Equal(2, compilation.SyntaxTrees.Count());
    }

    [Theory]
    [InlineData("property")]
    [InlineData("field")]
    [InlineData("static")]
    [InlineData("inaccessible")]
    [InlineData("wrong-delegate")]
    [InlineData("struct")]
    [InlineData("interface")]
    [InlineData("ambiguous-event")]
    public void NonInstanceOrNonEventBindingsAndUnsupportedReceiverTypes_ProduceNoReceiverChild(string shape)
    {
        var declaration = shape switch
        {
            "property" => "public class Widget { public global::System.Windows.RoutedEventHandler Fire { get; set; } }",
            "field" => "public class Widget { public global::System.Windows.RoutedEventHandler Fire; }",
            "static" => "public class Widget { public static event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } }",
            "inaccessible" => "public class Widget { private event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } }",
            "wrong-delegate" => "public class Widget { public event global::System.EventHandler Fire { add { } remove { } } }",
            "struct" => "public struct Widget { public event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } }",
            "interface" => "public interface Widget { event global::System.Windows.RoutedEventHandler Fire; }",
            _ => "public class Widget { public event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } public event global::System.Windows.RoutedEventHandler Fire { add { } remove { } } }"
        };
        var compilation = Create(RootSource + "namespace Custom { " + declaration + " }");
        Assert.Empty(Proof(compilation, [Descriptor(compilation, "Custom.Widget", "Fire")]).Elements("Receiver"));
    }

    [Theory]
    [InlineData("receiver-type")]
    [InlineData("receiver-assembly")]
    [InlineData("event-name")]
    [InlineData("event-owner")]
    [InlineData("owner-assembly")]
    [InlineData("delegate-name")]
    [InlineData("delegate-assembly")]
    [InlineData("handler-name")]
    [InlineData("line")]
    [InlineData("column")]
    public void MalformedSyntaxAndMismatchedDescriptorIdentity_AreOmittedWithoutDamagingRootProof(string shape)
    {
        var compilation = Create(RootSource + ReceiverSource);
        var descriptor = Descriptor(compilation, "Custom.Widget", "Fire");
        descriptor = shape switch
        {
            "receiver-type" => descriptor with { ReceiverType = "global::Custom.Widget; __target.ToString()" },
            "receiver-assembly" => descriptor with { ReceiverAssemblyIdentity = "Other, Version=1.0.0.0" },
            "event-name" => descriptor with { EventName = "Fire; __target" },
            "event-owner" => descriptor with { EventDeclaringType = "global::Custom.Other" },
            "owner-assembly" => descriptor with { EventDeclaringAssemblyIdentity = "Other, Version=1.0.0.0" },
            "delegate-name" => descriptor with { DelegateType = "global::System.EventHandler" },
            "delegate-assembly" => descriptor with { DelegateAssemblyIdentity = "Other, Version=1.0.0.0" },
            "handler-name" => descriptor with { Handler = "MissingHandler()" },
            "line" => descriptor with { OriginalLine = 0 },
            _ => descriptor with { OriginalColumn = 0 }
        };
        Assert.Empty(Proof(compilation, [descriptor]).Elements("Receiver"));
        Assert.Single(compilation.SyntaxTrees);
    }

    [Fact]
    public void GenericCastSyntax_IsNotInterpolatedAndDoesNotBlockAnotherValidReceiver()
    {
        var compilation = Create(RootSource + ReceiverSource);
        var valid = Descriptor(compilation, "Custom.Widget", "Fire");
        var generic = valid with { ReceiverType = "global::Custom.Widget<int>" };
        AssertDescriptor(valid, Assert.Single(Proof(compilation, [generic, valid]).Elements("Receiver")));
    }

    [Fact]
    public void NullAndEmptyReceiverLists_PreserveTheExistingVersionOneProofBytes()
    {
        var compilation = Create(RootSource);
        var original = NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken);
        Assert.Equal(original, NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken, []));
        Assert.Empty(Decode(original).Elements());
    }

    [Fact]
    public void Cancellation_IsObservedForEachEnumeratedReceiver()
    {
        var compilation = Create(RootSource + ReceiverSource);
        var receiver = Descriptor(compilation, "Custom.Widget", "Fire");
        using var cancellation = new CancellationTokenSource();
        IEnumerable<WpfNativeEventReceiver> Receivers()
        {
            yield return receiver;
            cancellation.Cancel();
            yield return receiver;
        }
        Assert.Throws<OperationCanceledException>(() => NativeCSharpEventProof.Create(compilation,
            "ProofApp.View", "ProofApp", cancellation.Token, Receivers()));
        Assert.Single(compilation.SyntaxTrees);
    }

    private static CSharpCompilation Create(string source) => CSharpCompilation.Create("UnnamedProof",
        [CSharpSyntaxTree.ParseText(source)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static XElement Proof(CSharpCompilation compilation, IEnumerable<WpfNativeEventReceiver> descriptors)
    {
        var encoded = NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken, descriptors);
        Assert.NotEmpty(encoded);
        var proof = Decode(encoded);
        Assert.Equal("NativeCSharpEventProof", proof.Name.LocalName);
        Assert.Equal("1", (string?)proof.Attribute("Version"));
        Assert.Equal("System.Windows.RoutedEventHandler", (string?)proof.Attribute("DelegateType"));
        return proof;
    }

    private static WpfNativeEventReceiver Descriptor(CSharpCompilation compilation, string type, string eventName)
    {
        var receiver = Assert.IsAssignableFrom<INamedTypeSymbol>(compilation.GetTypeByMetadataName(type));
        IEventSymbol? found = null;
        for (var current = receiver; current is not null && found is null; current = current.BaseType)
            found = current.GetMembers(eventName).OfType<IEventSymbol>().FirstOrDefault();
        var owner = found?.ContainingType ?? receiver;
        var @delegate = Assert.IsAssignableFrom<INamedTypeSymbol>(compilation.GetTypeByMetadataName("System.Windows.RoutedEventHandler"));
        return new(receiver.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), receiver.ContainingAssembly.Identity.ToString(),
            eventName, owner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), owner.ContainingAssembly.Identity.ToString(),
            @delegate.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), @delegate.ContainingAssembly.Identity.ToString(), "MissingHandler", 13, 7);
    }

    private static void AssertDescriptor(WpfNativeEventReceiver descriptor, XElement receiver)
    {
        Assert.Equal(descriptor.OriginalLine, (int?)receiver.Attribute("OriginalLine"));
        Assert.Equal(descriptor.OriginalColumn, (int?)receiver.Attribute("OriginalColumn"));
        Assert.Equal(descriptor.Handler, (string?)receiver.Attribute("Handler"));
        Assert.Equal(descriptor.EventName, (string?)receiver.Attribute("EventName"));
        Assert.Equal(descriptor.ReceiverType, (string?)receiver.Attribute("ReceiverType"));
        Assert.Equal(descriptor.ReceiverType.Substring("global::".Length), (string?)receiver.Attribute("CastType"));
        Assert.Equal(descriptor.ReceiverAssemblyIdentity, (string?)receiver.Attribute("ReceiverAssemblyIdentity"));
        Assert.Equal(descriptor.EventDeclaringType, (string?)receiver.Attribute("EventDeclaringType"));
        Assert.Equal(descriptor.EventDeclaringAssemblyIdentity, (string?)receiver.Attribute("EventDeclaringAssemblyIdentity"));
        Assert.Equal(descriptor.DelegateType, (string?)receiver.Attribute("DelegateType"));
        Assert.Equal(descriptor.DelegateAssemblyIdentity, (string?)receiver.Attribute("DelegateAssemblyIdentity"));
    }

    private static XElement Decode(string encoded) => XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
}
