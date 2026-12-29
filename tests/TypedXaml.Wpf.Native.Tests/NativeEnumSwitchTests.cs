using System;
using System.Linq;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeEnumSwitchTests
{
    private const string Model = """
        namespace NativePrepareFixture;
        public enum State : ulong { Ready, Active = Ready, Waiting, Busy = Waiting, @class = ulong.MaxValue }
        [System.Flags] public enum Bits { Read = 1, Write = 2 }
        public sealed class SwitchModel : Model
        {
            public State Current { get; set; }
            public State? Optional { get; set; }
            public Bits Rights { get; set; }
            public object Boxed => Current;
        }
        """;

    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, "local:SwitchModel", extraSource: Model);

    [Theory]
    [InlineData("Current")]
    [InlineData("Optional")]
    public void Exhaustiveness_counts_distinct_constants_and_keeps_the_default(string property)
    {
        var fixture = Prepare($$"""
            <wx:Switch Value="{wx:Bind {{property}}}" Exhaustive="True">
                <wx:Case Is="Active"><TextBlock /></wx:Case>
                <!-- Keep this fallback for null and unknown values. -->
                <wx:Default><TextBlock Text="Other"/></wx:Default>
            </wx:Switch>
            """);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain("Exhaustive", fixture.Result.PreparedXaml);
        var warning = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0245");
        Assert.False(warning.IsError);
        Assert.Contains("Waiting, class", warning.Message);
        Assert.DoesNotContain("Ready", warning.Message);
        Assert.DoesNotContain("Busy", warning.Message);
        var span = fixture.Result.DiagnosticSpans[warning];
        Assert.Equal("{wx:Bind " + property + "}", fixture.Input.Text.Substring(span.Start, span.Length));
        var plan = Find(fixture);
        Assert.NotNull(plan);
        Assert.True(plan.EnumCases!.OverridesDefault);
        Assert.Contains("Default", plan.EnumCases.Preview(plan));
        Assert.Single(plan.Edits);
        Assert.False(plan.TryApply(fixture.Input.Text + " ", out _));
        Assert.True(plan.TryApply(fixture.Input.Text, out var edited));
        var tail = "<!-- Keep this fallback for null and unknown values. -->";
        var newline = fixture.Input.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        Assert.Equal(fixture.Input.Text.Replace(tail,
            "<wx:Case Is=\"Waiting\"><Border /></wx:Case>" + newline + "    " +
            "<wx:Case Is=\"class\"><Border /></wx:Case>" + newline + "    " + tail), edited);
        AssertComplete(fixture, edited, 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Covered_aliases_are_excluded_and_rejected_only_when_opted_in(bool exhaustive)
    {
        var fixture = Prepare($$"""
            <wx:Switch Value="{wx:Bind Current}" Exhaustive="{{exhaustive}}">
              <wx:Case Is="Ready"><Border /></wx:Case>
              <wx:Case Is="Active"><Border /></wx:Case>
            </wx:Switch>
            """);
        if (exhaustive)
        {
            fixture.AssertFailure("TX0218");
            Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("same enum value", StringComparison.Ordinal));
            Assert.Null(Find(fixture));
        }
        else fixture.AssertSuccess(1);
        var input = fixture.Input with { Text = fixture.Input.Text.Replace("Is=\"Active\"", "Is=\"\"") };
        var position = input.Text.IndexOf("Is=\"\"", StringComparison.Ordinal) + 4;
        var list = WpfBindingMemberCompletion.Find(input, fixture.Compilation, fixture.Options, false,
            position, TestContext.Current.CancellationToken);
        Assert.NotNull(list);
        Assert.DoesNotContain("Ready", list.Members);
        Assert.Equal(!exhaustive, list.Members.Contains("Active"));
        Assert.Contains("Waiting", list.Members);
        Assert.Contains("Busy", list.Members);
    }

    [Theory]
    [InlineData("Current", "Active", "")]
    [InlineData("Current", "Active", " Exhaustive='False'")]
    [InlineData("Boxed", "Active", " Exhaustive='True'")]
    [InlineData("Name", "Active", " Exhaustive='True'")]
    [InlineData("Rights", "Read", " Exhaustive='True'")]
    [InlineData("Current, Converter={StaticResource Map}", "other", " Exhaustive='True'")]
    public void Existing_and_unbounded_switches_do_not_request_generation(string expression, string value, string option)
    {
        var fixture = Prepare($$"""
            <StackPanel>
              <StackPanel.Resources><BooleanToVisibilityConverter x:Key="Map"/></StackPanel.Resources>
              <wx:Switch Value="{wx:Bind {{expression}}}"{{option}}>
                <wx:Case Is="{{value}}"><Border /></wx:Case>
              </wx:Switch>
            </StackPanel>
            """);
        fixture.AssertSuccess(1);
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0245");
        Assert.Null(Find(fixture));
    }

    [Theory]
    [InlineData("""<wx:Switch Value="{wx:Bind Current}" Exhaustive="sometimes"><wx:Case Is="Waiting"><Border/></wx:Case></wx:Switch>""")]
    [InlineData("""<wx:Switch Value="{wx:Bind Current}" Exhaustive="True"><wx:Case Is="Waitign"><Border/></wx:Case></wx:Switch>""")]
    [InlineData("""<wx:Switch Value="{wx:Bind Current}" Exhaustive="True"><wx:Case Is="Ready"><Border/></wx:Case><wx:Case Is="Ready"><Border/></wx:Case></wx:Switch>""")]
    [InlineData("""<wx:Switch Value="{wx:Bind Rights}" Exhaustive="True" />""")]
    public void Invalid_declarations_keep_the_existing_error(string body)
    {
        var fixture = Prepare(body);
        fixture.AssertFailure("TX0218");
        Assert.DoesNotContain(fixture.Result.Diagnostics, d => d.Id == "TX0245");
        Assert.Null(Find(fixture));
    }

    [Theory]
    [InlineData("""<wx:Switch Value="{wx:Bind Current}" Exhaustive="True" />""")]
    [InlineData("""<wx:Switch Exhaustive="true" Value="{wx:Bind Optional}"></wx:Switch>""")]
    public void New_switches_can_be_filled_from_scratch(string body)
    {
        var fixture = Prepare(body);
        fixture.AssertSuccess(1);
        Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0245");
        var fix = Find(fixture);
        Assert.NotNull(fix);
        Assert.False(fix.EnumCases!.OverridesDefault);
        Assert.True(fix.TryApply(fixture.Input.Text, out var text));
        AssertComplete(fixture, text, 3);
    }

    [Fact]
    public void The_edit_is_local_to_the_selected_switch_and_preserves_comments_qualified_names_and_crlf()
    {
        var fixture = Prepare("""
            <StackPanel xmlns:z="urn:typed-xaml">
              <wx:Switch Exhaustive="True" Value="{wx:Bind Current}"><wx:Case Is="Ready"><Border /></wx:Case></wx:Switch>
              <z:Switch Value='{z:Bind Optional}' Exhaustive='True'>
                <z:Case Is='Waiting'><TextBlock Text="🚲 &amp; &gt;" /><!-- </z:Case> --></z:Case>
              </z:Switch>
            </StackPanel>
            """);
        var source = fixture.Input.Text.ReplaceLineEndings("\r\n");
        fixture = fixture with { Input = fixture.Input with { Text = source } };
        Assert.Null(Find(fixture, "TextBlock"));
        var plan = Find(fixture, "Optional");
        Assert.NotNull(plan);
        Assert.True(plan.TryApply(source, out var updated));
        Assert.Equal(source.Replace("\r\n  </z:Switch>",
            "\r\n    <z:Case Is=\"Ready\"><Border /></z:Case>\r\n    <z:Case Is=\"class\"><Border /></z:Case>\r\n  </z:Switch>"), updated);
    }

    private static WpfBindingMigrationQuickFix? Find(NativeFixture fixture, string marker = ":Switch ") =>
        WpfEnumSwitchCases.Find(fixture.Input, fixture.Compilation, fixture.Options,
            new TextSpan(fixture.Input.Text.IndexOf(marker, StringComparison.Ordinal), 0), false, false, TestContext.Current.CancellationToken);

    private static void AssertComplete(NativeFixture fixture, string text, int count)
    {
        var input = fixture.Input with { Text = text };
        var compiled = new WpfNativeBindingCompiler().Prepare(input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(compiled.Success, string.Join(Environment.NewLine, compiled.Diagnostics));
        Assert.DoesNotContain(compiled.Diagnostics, d => d.Id == "TX0245");
        Assert.Equal(count, XDocument.Parse(compiled.PreparedXaml).Descendants(XName.Get("DataTrigger", NativeTestSchema.Presentation)).Count());
        Assert.Null(Find(fixture with { Input = input }));
    }
}
