using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Native.WPF.Compiler;
using Xunit;

namespace Wxsg.Native.Tests;

public class NativeCSharpEventProofTests
{
    private static readonly ImmutableArray<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(System.Windows.RoutedEventHandler).Assembly.Location).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToImmutableArray();

    [Fact]
    public void ActualWpfDelegate_PublishesTheExactRootAndGeneratedImportContract()
    {
        var compilation = Create("namespace ProofApp { public partial class View { } }");
        var root = Decode(NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken));
        Assert.Equal("NativeCSharpEventProof", root.Name.LocalName);
        Assert.Equal("1", (string?)root.Attribute("Version"));
        Assert.Equal("ProofApp.View", (string?)root.Attribute("XClass"));
        Assert.Equal("ProofApp", (string?)root.Attribute("RootNamespace"));
        Assert.Equal("System.Windows.RoutedEventHandler", (string?)root.Attribute("DelegateType"));
        Assert.Equal(NativeCSharpEventProof.GetUsingFingerprint(NativeCSharpEventProof.GetUsingNames("ProofApp")), (string?)root.Attribute("UsingSHA256"));
        Assert.Single(compilation.SyntaxTrees);
    }

    [Fact]
    public void SourceDefinedDelegate_IsAcceptedByItsActualBinding()
    {
        var compilation = Create("""
            namespace ProofApp { public partial class View { } }
            namespace System.Windows { public delegate void RoutedEventHandler(object sender, global::System.EventArgs args); }
            """);
        Assert.NotEmpty(NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("source-type")]
    [InlineData("global-alias")]
    [InlineData("namespace-shadow")]
    [InlineData("root-nested-type")]
    public void AClassConstructorWithCallerInfo_NeverProducesDelegateProof(string shape)
    {
        const string constructor = "public RoutedEventHandler(object value, [global::System.Runtime.CompilerServices.CallerLineNumber] int line = 0, [global::System.Runtime.CompilerServices.CallerFilePath] string file = \"\") { }";
        var source = shape switch
        {
            "source-type" => "namespace ProofApp { public partial class View { } } namespace System.Windows { public class RoutedEventHandler { " + constructor + " } }",
            "global-alias" => "global using System = Shadows.SystemAlias; namespace ProofApp { public partial class View { } } namespace Shadows { public class SystemAlias { public class Windows { public class RoutedEventHandler { " + constructor + " } } } }",
            "namespace-shadow" => "namespace ProofApp { public partial class View { } } namespace ProofApp.System.Windows { public class RoutedEventHandler { " + constructor + " } }",
            _ => "namespace ProofApp { public partial class View { public class System { public class Windows { public class RoutedEventHandler { " + constructor + " } } } } }"
        };
        Assert.Empty(NativeCSharpEventProof.Create(Create(source), "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ACodeBehindFileAlias_DoesNotLeakIntoTheSeparateGeneratedFile()
    {
        var compilation = Create("""
            using System = Shadows.SystemAlias;
            namespace ProofApp { public partial class View { } }
            namespace Shadows { public class SystemAlias { public class Windows { public class RoutedEventHandler { } } } }
            """);
        Assert.NotEmpty(NativeCSharpEventProof.Create(compilation, "ProofApp.View", "ProofApp", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("namespace ProofApp { public class View { } }", "ProofApp.View")]
    [InlineData("namespace ProofApp { public partial class Outer { public partial class View { } } }", "ProofApp.Outer+View")]
    [InlineData("namespace ProofApp { public partial class View<T> { } }", "ProofApp.View`1")]
    [InlineData("namespace ProofApp { public partial class Other { } }", "ProofApp.View")]
    public void UnsupportedRootScopes_ReturnNoProof(string source, string xClass)
    {
        Assert.Empty(NativeCSharpEventProof.Create(Create(source), xClass, "ProofApp", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Cancellation_IsObservedBeforeTheSemanticProbe()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => NativeCSharpEventProof.Create(Create("namespace ProofApp { public partial class View { } }"), "ProofApp.View", "ProofApp", cancellation.Token));
    }

    private static CSharpCompilation Create(string source) => CSharpCompilation.Create("EventProof",
        [CSharpSyntaxTree.ParseText(source)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static XElement Decode(string encoded) => XElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
}