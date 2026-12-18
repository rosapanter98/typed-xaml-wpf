using System;
using System.Collections.Immutable;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XamlToCSharpGenerator.Core.Models;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public class NativeEventReceiverTests
{
    [Theory]
    [InlineData("Tag='baseline'", "<TextBlock Text='{wx:Bind Name}' />", false)]
    [InlineData("", "<TextBlock x:Name='Field' Text='{Binding Name}' />", false)]
    [InlineData("Loaded='MissingHandler'", "<TextBlock />", true)]
    [InlineData("", "<Button x:Name='Save' Click='MissingHandler' />", true)]
    [InlineData("", "<Button Click='MissingHandler' />", true)]
    public void Only_pages_with_potential_hooks_need_event_mapping(string declarations, string body, bool expected)
    {
        var page = NativeTestSchema.Prepare(body, declarations: declarations);
        Assert.True(page.Result.Success, string.Join(", ", page.Result.Diagnostics));
        Assert.Equal(expected, page.Result.RequiresEventProof);
    }

    [Theory]
    [InlineData("", "<Button Click='OnClick' />", false)]
    [InlineData("xmlns:sys='clr-namespace:System;assembly=mscorlib'", "<Button Click='OnClick' />", false)]
    [InlineData("", "<Button Click='OnClick' Tag='{x:Type local:Model}' />", true)]
    public void EventProof_TracksPhysicalImportsAfterLowering(string declarations, string body, bool importsLocal)
    {
        var page = NativeTestSchema.Prepare(body, declarations: declarations, omittedHeaders: true);
        page.AssertSuccess(0);
        Assert.True(page.Result.RequiresEventProof);
        Assert.Equal(importsLocal, page.Result.EventProofImports.Contains("NativePrepareFixture"));
    }

    [Fact]
    public void FrameworkEvents_RecordInheritedReceiverAndOriginalAttributeWithoutResolvingTheHandler()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button Click="MissingButton" />
              <MenuItem Click="MissingMenuItem" />
            </StackPanel>
            """);
        fixture.AssertSuccess(0);
        Assert.Equal(2, fixture.Result.EventReceivers.Length);
        var button = fixture.Result.EventReceivers[0];
        Assert.Equal("global::System.Windows.Controls.Button", button.ReceiverType);
        Assert.Equal("global::System.Windows.Controls.Primitives.ButtonBase", button.EventDeclaringType);
        Assert.Equal(typeof(System.Windows.Controls.Button).Assembly.FullName, button.ReceiverAssemblyIdentity);
        Assert.Equal(typeof(System.Windows.Controls.Primitives.ButtonBase).Assembly.FullName, button.EventDeclaringAssemblyIdentity);
        var menu = fixture.Result.EventReceivers[1];
        Assert.Equal("global::System.Windows.Controls.MenuItem", menu.ReceiverType);
        Assert.Equal("global::System.Windows.Controls.MenuItem", menu.EventDeclaringType);
        foreach (var receiver in fixture.Result.EventReceivers)
        {
            Assert.Equal("Click", receiver.EventName);
            Assert.Equal("global::System.Windows.RoutedEventHandler", receiver.DelegateType);
            Assert.Equal(typeof(System.Windows.RoutedEventHandler).Assembly.FullName, receiver.DelegateAssemblyIdentity);
            AssertLocation(fixture.Input.Text, receiver);
            Assert.Empty(fixture.Compilation.GetTypeByMetadataName("NativePrepareFixture.View")!.GetMembers(receiver.Handler));
        }
    }

    [Fact]
    public void OmittedHeaders_KeepFrameworkAndAssemblyMappedEventReceivers()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <Button Click="MissingButton" />
              <ui:SourceControl Raised="MissingSource" />
            </StackPanel>
            """, omittedHeaders: true, extraSource: """
            namespace NativePrepareFixture.Mapped
            {
                public class SourceControl : System.Windows.FrameworkElement
                {
                    public event System.Windows.RoutedEventHandler Raised { add { } remove { } }
                }
            }
            """);
        fixture.AssertSuccess(0);
        Assert.Equal(2, fixture.Result.EventReceivers.Length);
        Assert.Equal("global::System.Windows.Controls.Button", fixture.Result.EventReceivers[0].ReceiverType);
        var mapped = fixture.Result.EventReceivers[1];
        Assert.Equal("global::NativePrepareFixture.Mapped.SourceControl", mapped.ReceiverType);
        Assert.Equal(mapped.ReceiverType, mapped.EventDeclaringType);
        Assert.Equal(fixture.Compilation.Assembly.Identity.ToString(), mapped.ReceiverAssemblyIdentity);
        Assert.Equal("Raised", mapped.EventName);
        Assert.Equal("MissingSource", mapped.Handler);
        foreach (var receiver in fixture.Result.EventReceivers) AssertLocation(fixture.Input.Text, receiver, parseXml: false);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Equal((string?)prepared.Root!.Attribute(XName.Get("Class", NativeTestSchema.Xaml)), fixture.Result.PreparedClassName);
        var sourceControl = prepared.Descendants().Single(element => element.Name.LocalName == "SourceControl");
        Assert.Equal("clr-namespace:NativePrepareFixture.Mapped", sourceControl.Name.NamespaceName);
        Assert.Equal(mapped.Handler, (string?)sourceControl.Attribute(mapped.EventName));
    }

    [Fact]
    public void SourceEvents_KeepNearestDeclarationAndOmitHiddenStaticPrivateAndNonEventMembers()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <local:InheritedEventControl Raised="Missing" />
              <local:HiddenEventControl Raised="Hidden" />
              <local:StaticEventControl Raised="Static" />
              <local:PrivateEventControl Raised="Private" />
              <local:FieldControl Raised="Field" />
              <local:MethodControl Raised="Method" />
            </StackPanel>
            """, extraSource: """
            namespace NativePrepareFixture
            {
                public class EventControl : System.Windows.FrameworkElement
                {
                    public event System.EventHandler Raised { add { } remove { } }
                }
                public class InheritedEventControl : EventControl { }
                public class HiddenEventControl : EventControl { public new string Raised { get; set; } = ""; }
                public class StaticEventControl : System.Windows.FrameworkElement
                {
                    public static event System.EventHandler Raised { add { } remove { } }
                }
                public class PrivateEventControl : System.Windows.FrameworkElement
                {
                    private event System.EventHandler Raised { add { } remove { } }
                }
                public class FieldControl : System.Windows.FrameworkElement { public System.EventHandler? Raised; }
                public class MethodControl : System.Windows.FrameworkElement { public void Raised() { } }
            }
            """);
        fixture.AssertSuccess(0);
        var receiver = Assert.Single(fixture.Result.EventReceivers);
        Assert.Equal("global::NativePrepareFixture.InheritedEventControl", receiver.ReceiverType);
        Assert.Equal("global::NativePrepareFixture.EventControl", receiver.EventDeclaringType);
        Assert.Equal("global::System.EventHandler", receiver.DelegateType);
        Assert.Equal(fixture.Compilation.Assembly.Identity.ToString(), receiver.ReceiverAssemblyIdentity);
        Assert.Equal(fixture.Compilation.Assembly.Identity.ToString(), receiver.EventDeclaringAssemblyIdentity);
        Assert.Equal("Missing", receiver.Handler);
        AssertLocation(fixture.Input.Text, receiver);
    }

    [Fact]
    public void FieldLikeSourceEvent_IsNotAmbiguousWithItsImplicitBackingField()
    {
        var fixture = NativeTestSchema.Prepare("<local:FieldLikeEventControl Raised=\"Missing\" />", extraSource: """
            #nullable enable
            namespace NativePrepareFixture
            {
                public class FieldLikeEventControl : System.Windows.FrameworkElement
                {
                    public event System.Windows.RoutedEventHandler? Raised;
                }
            }
            """);
        fixture.AssertSuccess(0);
        var receiver = Assert.Single(fixture.Result.EventReceivers);
        Assert.Equal("global::NativePrepareFixture.FieldLikeEventControl", receiver.ReceiverType);
        Assert.Equal(receiver.ReceiverType, receiver.EventDeclaringType);
        Assert.Equal("Raised", receiver.EventName);
        Assert.Equal("global::System.Windows.RoutedEventHandler", receiver.DelegateType);
        Assert.Equal("Missing", receiver.Handler);
        AssertLocation(fixture.Input.Text, receiver);
    }

    [Fact]
    public void RemovedDesignMarkup_DoesNotContributeAnEventReceiver()
    {
        const string design = "http://schemas.microsoft.com/expression/blend/2008";
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <d:DesignHolder><Button Click="Removed" /></d:DesignHolder>
              <Button d:Click="RemovedAttribute" Click="Retained" />
            </StackPanel>
            """, declarations: "xmlns:d=\"" + design + "\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"d\" ");
        fixture.AssertSuccess(0);
        var receiver = Assert.Single(fixture.Result.EventReceivers);
        Assert.Equal("Retained", receiver.Handler);
        AssertLocation(fixture.Input.Text, receiver);
        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Empty(prepared.Descendants().Where(element => element.Name.NamespaceName == design));
        Assert.Empty(prepared.Descendants().Attributes().Where(attribute => attribute.Name.NamespaceName == design));
        Assert.DoesNotContain("Removed", fixture.Result.PreparedXaml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Handler.Path")]
    [InlineData(" Handler ")]
    [InlineData("@Handler")]
    [InlineData("{Binding Handler}")]
    public void NonPlainHandlerValues_AreNotReceiverEvidence(string value)
    {
        var fixture = NativeTestSchema.Prepare("<Button Click=\"" + value + "\" />");
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.EventReceivers);
    }

    [Fact]
    public void QualifiedEventsAndOrdinaryProperties_AreNotReceiverEvidence()
    {
        var fixture = NativeTestSchema.Prepare("<Button Button.Click=\"Missing\" Tag=\"LooksLikeAHandler\" />");
        fixture.AssertSuccess(0);
        Assert.Empty(fixture.Result.EventReceivers);
    }

    [Fact]
    public void FailedPreparation_DiscardsAlreadyCollectedEventEvidence()
    {
        var fixture = NativeTestSchema.Prepare("<Button Click=\"Missing\" IsEnabled=\"{wx:Bind MissingProperty}\" />");
        fixture.AssertFailure("TX0215");
        Assert.Empty(fixture.Result.PreparedClassName);
        Assert.Empty(fixture.Result.EventReceivers);
        Assert.False(fixture.Result.EventReceivers.IsDefault);
    }

    [Fact]
    public void ClasslessAndLegacyResults_HaveAnInitializedEmptyReceiverArray()
    {
        var fixture = NativeTestSchema.Prepare("<Button />");
        Assert.Equal("NativePrepareFixture.View", fixture.Result.PreparedClassName);
        var text = "<ResourceDictionary xmlns=\"" + NativeTestSchema.Presentation + "\" xmlns:x=\"" + NativeTestSchema.Xaml
            + "\"><Button x:Key=\"Probe\" Click=\"Missing\" /></ResourceDictionary>";
        var input = new XamlFileInput("Views/Events.xaml", "Views/Events.xaml", "Page", text);
        var dictionary = new WpfNativeBindingCompiler().PrepareResourceDictionary(input, fixture.Compilation,
            fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(dictionary.Success, string.Join(Environment.NewLine, dictionary.Diagnostics));
        Assert.Empty(dictionary.PreparedClassName);
        Assert.Empty(dictionary.EventReceivers);
        Assert.False(dictionary.EventReceivers.IsDefault);
        var legacy = new WpfNativeBindingCompilation(true, "", "", "", 0, ImmutableArray<DiagnosticInfo>.Empty);
        Assert.Empty(legacy.PreparedClassName);
        Assert.Empty(legacy.EventReceivers);
        Assert.False(legacy.EventReceivers.IsDefault);
    }

    private static void AssertLocation(string source, WpfNativeEventReceiver receiver, bool parseXml = true)
    {
        var token = receiver.EventName + "=\"" + receiver.Handler + "\"";
        var offset = source.IndexOf(token, StringComparison.Ordinal);
        Assert.True(offset >= 0);
        var preceding = source.Substring(0, offset);
        Assert.Equal(preceding.Count(character => character == '\n') + 1, receiver.OriginalLine);
        Assert.Equal(offset - preceding.LastIndexOf('\n'), receiver.OriginalColumn);
        if (!parseXml) return;
        var xml = XDocument.Parse(source, LoadOptions.SetLineInfo);
        var attribute = Assert.Single(xml.Descendants().Attributes().Where(candidate =>
            candidate.Name.NamespaceName.Length == 0 && candidate.Name.LocalName == receiver.EventName && candidate.Value == receiver.Handler));
        Assert.Equal(((IXmlLineInfo)attribute).LineNumber, receiver.OriginalLine);
        Assert.Equal(((IXmlLineInfo)attribute).LinePosition, receiver.OriginalColumn);
    }
}
