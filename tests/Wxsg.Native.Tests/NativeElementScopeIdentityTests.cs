using System;
using System.Linq;
using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Xml;
using System.Xml.Linq;
using XamlToCSharpGenerator.WPF.Native;
using Xunit;

namespace Wxsg.Native.Tests;

public sealed class NativeElementScopeIdentityTests
{
    private const string Value = "{wx:Visible 'Flag &amp;&amp; Element.IsEnabled', ElementName=Editor}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ordinary_foreign_namescope_spelling_does_not_create_a_namescope_boundary(bool propertyElement)
    {
        var body = propertyElement
            ? "<Grid>\n<local:ScopeData.NameScope>data</local:ScopeData.NameScope>\n" + Children() + "</Grid>"
            : "<Grid local:ScopeData.NameScope=\"data\">\n" + Children() + "</Grid>";
        Prepare(body).AssertSuccess(1);
    }

    [Fact]
    public void Explicit_framework_style_owner_retains_inline_scope_past_a_hidden_clr_property()
    {
        var fixture = Prepare("<Grid><TextBox x:Name=\"Editor\" />\n"
            + "<local:HiddenStyleTextBlock><FrameworkElement.Style>" + SetterStyle()
            + "</FrameworkElement.Style></local:HiddenStyleTextBlock></Grid>");
        fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Canonical_assigned_namescopes_still_reject_unproven_named_element_sources(bool propertyElement)
    {
        var body = propertyElement
            ? "<Grid>\n<NameScope.NameScope><NameScope /></NameScope.NameScope>\n" + Children() + "</Grid>"
            : "<Grid NameScope.NameScope=\"{x:Static local:ActualScopes.Scope}\">\n" + Children() + "</Grid>";
        AssertOwnedFailure(Prepare(body));
    }

    [Fact]
    public void Hidden_clr_style_value_is_not_admitted_as_framework_inline_style()
    {
        var fixture = Prepare("<Grid><TextBox x:Name=\"Editor\" />\n"
            + "<local:HiddenStyleTextBlock><local:HiddenStyleTextBlock.Style>" + SetterStyle()
            + "</local:HiddenStyleTextBlock.Style></local:HiddenStyleTextBlock></Grid>");
        AssertOwnedFailure(fixture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Proven_ordinary_string_dp_named_namescope_remains_ordinary_data(bool propertyElement)
    {
        var body = propertyElement
            ? "<Grid>\n<local:StringScopeData.NameScope>data</local:StringScopeData.NameScope>\n" + Children() + "</Grid>"
            : "<Grid local:StringScopeData.NameScope=\"data\">\n" + Children() + "</Grid>";
        Prepare(body).AssertSuccess(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Canonical_scope_dp_aliases_and_added_owners_still_create_a_boundary(bool addedOwner)
    {
        var body = addedOwner
            ? "<Grid>\n<local:ScopeAddedOwner.NameScope><NameScope /></local:ScopeAddedOwner.NameScope>\n" + Children() + "</Grid>"
            : "<Grid local:ScopeAlias.NameScope=\"{x:Static local:ActualScopes.Scope}\">\n" + Children() + "</Grid>";
        AssertOwnedFailure(Prepare(body));
    }

    [Fact]
    public void Opaque_metadata_dp_registration_is_conservatively_a_scope_boundary()
    {
        const string source = """
            namespace OpaqueElementScopes {
              public static class ScopeData {
                public static readonly System.Windows.DependencyProperty NameScopeProperty = Create();
                private static System.Windows.DependencyProperty Create()
                  => throw new System.InvalidOperationException("Do not initialize a metadata fixture.");
                public static void SetNameScope(System.Windows.DependencyObject target, string value)
                  => throw new System.InvalidOperationException("Do not call a metadata setter.");
                public static string GetNameScope(System.Windows.DependencyObject target)
                  => throw new System.InvalidOperationException("Do not call a metadata getter.");
              }
            }
            """;
        var seed = Prepare("<Border />");
        var compilation = CSharpCompilation.Create("OpaqueElementScopes", [CSharpSyntaxTree.ParseText(source)],
            seed.Compilation.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var reference = MetadataReference.CreateFromImage(image.ToArray());
        AssertOwnedFailure(Prepare("<Grid external:ScopeData.NameScope=\"data\">\n" + Children() + "</Grid>",
            reference: reference, declarations: "xmlns:external=\"clr-namespace:OpaqueElementScopes;assembly=OpaqueElementScopes\""));
    }

    [Fact]
    public void Canonical_known_scope_owner_precedence_is_preserved_for_clr_namespace_tokens()
    {
        AssertOwnedFailure(Prepare("<Grid foreign:NameScope.NameScope=\"data\">\n" + Children() + "</Grid>",
            extraSource: ShadowSource, declarations: "xmlns:foreign=\"clr-namespace:System.Windows\""));
    }

    [Fact]
    public void Source_shadow_does_not_turn_inherited_framework_metadata_into_a_foreign_scope_boundary()
    {
        Prepare("<Grid local:StringScopeData.NameScope=\"data\">\n" + Children() + "</Grid>",
            extraSource: ShadowSource).AssertSuccess(1);
    }

    private static string Children() => "<TextBox x:Name=\"Editor\" />\n<Border Visibility=\"" + Value + "\" />\n";

    private static string SetterStyle()
        => "<Style TargetType=\"TextBlock\" x:DataType=\"local:Model\">\n"
            + "<Setter Property=\"Visibility\" Value=\"" + Value + "\" />\n</Style>";

    private static NativeFixture Prepare(string body, string extraSource = "", MetadataReference? reference = null, string declarations = "")
        => NativeTestSchema.Prepare(body, extraSource: Models + extraSource, reference: reference, declarations: declarations);

    private static void AssertOwnedFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("WXSG0201");
        var raw = Value.Replace("&amp;", "&");
        var attribute = Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants()
            .Attributes().Where(candidate => candidate.Value == raw));
        var location = (IXmlLineInfo)attribute;
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.Id == "WXSG0201"
            && diagnostic.Line == location.LineNumber && diagnostic.Column == location.LinePosition));
        Assert.True(error.IsError);
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
    }

    private const string ShadowSource = """
        namespace System.Windows {
          public class NameScope : DependencyObject {
            public static readonly DependencyProperty NameScopeProperty =
              DependencyProperty.RegisterAttached("NameScope", typeof(string), typeof(NameScope));
            public static void SetNameScope(DependencyObject target, string value)
              => throw new System.InvalidOperationException("Never call the shadow setter.");
            public static string GetNameScope(DependencyObject target)
              => throw new System.InvalidOperationException("Never call the shadow getter.");
          }
        }
        """;

    private const string Models = """
        namespace NativePrepareFixture {
          // This is ordinary attached string data: no DP alias, INameScope or NameScopeProperty metadata.
          public static class ScopeData {
            public static void SetNameScope(System.Windows.DependencyObject target, string value)
              => throw new System.InvalidOperationException("Never execute a schema setter.");
            public static string GetNameScope(System.Windows.DependencyObject target)
              => throw new System.InvalidOperationException("Never execute a schema getter.");
          }
          public static class StringScopeData {
            public static readonly System.Windows.DependencyProperty NameScopeProperty =
              System.Windows.DependencyProperty.RegisterAttached("NameScope", typeof(string), typeof(StringScopeData));
            public static void SetNameScope(System.Windows.DependencyObject target, string value)
              => throw new System.InvalidOperationException("Never execute a schema setter.");
            public static string GetNameScope(System.Windows.DependencyObject target)
              => throw new System.InvalidOperationException("Never execute a schema getter.");
          }
          public static class ScopeAlias {
            public static readonly System.Windows.DependencyProperty NameScopeProperty = System.Windows.NameScope.NameScopeProperty;
            public static void SetNameScope(System.Windows.DependencyObject target, System.Windows.Markup.INameScope value)
              => throw new System.InvalidOperationException("Never execute a schema setter.");
            public static System.Windows.Markup.INameScope GetNameScope(System.Windows.DependencyObject target)
              => throw new System.InvalidOperationException("Never execute a schema getter.");
          }
          public class ScopeAddedOwner : System.Windows.FrameworkElement {
            public static readonly System.Windows.DependencyProperty NameScopeProperty =
              System.Windows.NameScope.NameScopeProperty.AddOwner(typeof(ScopeAddedOwner));
            public static void SetNameScope(System.Windows.DependencyObject target, System.Windows.Markup.INameScope value)
              => throw new System.InvalidOperationException("Never execute a schema setter.");
            public static System.Windows.Markup.INameScope GetNameScope(System.Windows.DependencyObject target)
              => throw new System.InvalidOperationException("Never execute a schema getter.");
          }
          public static class ActualScopes {
            public static System.Windows.NameScope Scope
              => throw new System.InvalidOperationException("Never execute a schema getter.");
          }
          public class HiddenStyleTextBlock : System.Windows.Controls.TextBlock {
            public new string Style {
              get => throw new System.InvalidOperationException("Never execute a schema getter.");
              set => throw new System.InvalidOperationException("Never execute a schema setter.");
            }
          }
        }
        """;
}
