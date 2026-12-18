using System;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfAsyncBindingTests
{
    private const string Models = """
        using System.Threading.Tasks;
        namespace NativePrepareFixture;

        public sealed class AsyncModel
        {
            public Task<string?> Lookup { get; set; } = null!;
            public Task CommandTask { get; set; } = null!;
            public Task<long> Total { get; set; } = null!;
            public Task<CustomNumber> Custom { get; set; } = null!;
            public string Name { get; } = "";
            public Job Nested { get; set; } = null!;
        }

        public sealed class CustomNumber
        {
            public static implicit operator double(CustomNumber value) => throw new System.InvalidOperationException();
        }

        public sealed class Job
        {
            public Task<int> Work { get; set; } = null!;
        }
        """;

    [Fact]
    public void Native_builds_typed_task_results_and_non_generic_task_status()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Async Lookup, FallbackValue=Loading, TargetNullValue=Empty}" />
              <TextBlock Text="{wx:Async Path=CommandTask, Status=True}" />
              <ProgressBar Value="{wx:Async Nested.Work}" />
            </StackPanel>
            """, dataType: "local:AsyncModel", extraSource: Models);

        fixture.AssertSuccess(3);
        Assert.DoesNotContain("{wx:Async", fixture.Result.PreparedXaml, StringComparison.Ordinal);
        Assert.Contains("Loading", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("Empty", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TextBlock", "Text", "Name")]
    [InlineData("TextBlock", "Text", "Nested.Missing")]
    [InlineData("TextBlock", "Text", "CommandTask")]
    [InlineData("TextBlock", "Text", "Lookup, Status=Pending")]
    [InlineData("TextBlock", "Text", "Lookup, ElementName=Other")]
    [InlineData("TextBlock", "Text", "Lookup.ToString()")]
    [InlineData("Border", "Opacity", "Lookup")]
    [InlineData("Border", "Opacity", "CommandTask, Status=True")]
    [InlineData("Border", "Grid.Column", "Total")]
    [InlineData("Border", "Opacity", "Custom")]
    public void Invalid_async_binding_reports_the_authored_location(string element, string property, string options)
    {
        var fixture = NativeTestSchema.Prepare($$"""<{{element}} {{property}}="{wx:Async {{options}}}" />""",
            dataType: "local:AsyncModel", extraSource: Models);

        fixture.AssertFailure("TX0201");
        XNamespace wpf = NativeTestSchema.Presentation;
        var attribute = (IXmlLineInfo)XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants(wpf + element).Single().Attribute(property)!;
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, finding => finding.Id == "TX0201");
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Equal(attribute.LineNumber, diagnostic.Line);
        Assert.Equal(attribute.LinePosition, diagnostic.Column);
    }
}
