using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using static TypedXaml.Wpf.Build.Tests.ToolProcess;

namespace TypedXaml.Wpf.Build.Tests;

public sealed class ExplainReportTests
{
    private const string Cause = """{"code":"ancestor-disabled","detail":"A parent element is disabled."}""";
    private const string Site = """
        {"file":"Views/Lån.xaml","line":7,"column":12,"member":"expression","target":"Button.IsEnabled","engine":"direct",
         "documentHash":"39ae55034d0098283ff363a73f6a76f796c7fcc517fbf58d6f33cd701dfab169",
         "siteId":"4198384b3cb8966bf86a749d4b2b52bc3b25bbbabd3a40301619112c82cfe3e6","state":"success","branch":"false"}
        """;
    private static string Capture(string bindings = Site, string causes = Cause) => $$"""
        {"schemaVersion":1,"kind":"control","control":"Button","name":"SaveButton","property":"IsEnabled",
         "valueSource":"Local","expression":true,"coerced":false,"animated":false,"enabled":false,
         "visible":true,"hasError":false,"causes":[{{causes}}],"bindings":[{{bindings}}]}
        """;

    [Fact]
    public async Task Describe_one_property_with_an_action_and_a_source_anchor()
    {
        var report = await Explain(Capture());
        Assert.True(report.ExitCode == 0, report.Stderr);
        Assert.Contains("Button.IsEnabled", report.Stdout);
        Assert.Contains("SaveButton", report.Stdout);
        Assert.Contains("disabled parent", report.Stdout);
        Assert.True(report.Stdout.Contains("Views/Lån.xaml(7,12)", StringComparison.Ordinal), report.Stdout);
        Assert.Contains("branch false", report.Stdout);
        var result = await Explain(Capture(), "--json");
        Assert.True(result.ExitCode == 0, result.Stderr);
        using var data = JsonDocument.Parse(result.Stdout);
        var site = Assert.Single(data.RootElement.GetProperty("bindings").EnumerateArray());
        Assert.Equal("false", site.GetProperty("branch").GetString());
        Assert.Equal("ancestor-disabled", data.RootElement.GetProperty("causes")[0].GetProperty("code").GetString());
        Assert.Equal(64, site.GetProperty("siteId").GetString()!.Length);
    }

    [Fact]
    public async Task Explain_a_form_rejection_as_an_observation()
    {
        const string cause = """
            {"code":"command-present","detail":"A command is attached to this control."},
            {"code":"form-submit","detail":"The command submits the form."},
            {"code":"form-save-command-rejected","detail":"The last SubmitCommand check observed SaveCommand.CanExecute(null) returning false."}
            """;
        var result = await Explain(Capture("", cause));
        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Contains("last SubmitCommand check", result.Stdout);
        Assert.Contains("CanExecuteChanged", result.Stdout);
    }

    [Fact]
    public async Task Unicode_control_names_and_decomposed_member_names_roundtrip()
    {
        var capture = Capture(Site.Replace("\"expression\"", "\"Låntaker.Na\u030Avn\""))
            .Replace("SaveButton", "Åpne2").Replace("Button", "Velger").Replace("IsEnabled", "Åpen");
        var result = await Explain(capture);
        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Contains("Velger.Åpen (Åpne2)", result.Stdout);
        Assert.Contains("Låntaker.Na\u030Avn", result.Stdout);
    }

    [Fact]
    public async Task An_attached_WPF_expression_is_not_proof_of_success()
    {
        var wpf = Site.Replace("\"direct\"", "\"wpf\"").Replace("\"success\"", "\"attached\"")
            .Replace("\"false\"", "null");
        var report = await Explain(Capture(wpf, ""));
        Assert.True(report.ExitCode == 0, report.Stderr);
        Assert.Contains("attached", report.Stdout);
        Assert.DoesNotContain("success", report.Stdout);
        var missing = await Explain(Capture("", ""));
        Assert.True(missing.ExitCode == 0, missing.Stderr);
        Assert.Contains("No binding site", missing.Stdout);
    }

    [Fact]
    public async Task No_partial_output_for_duplicate_anchors_conflicting_pages_or_extra_fields()
    {
        foreach (var text in new[]
        {
            Capture(Site + "," + Site),
            Capture(Site + "," + Site.Replace("\"line\":7", "\"line\":9").Replace("39ae55", "39ae56")),
            Capture(Site, Cause + "," + Cause),
            Capture("", """{"code":"coerced","detail":"WPF coerced the requested property."}"""),
            Capture("", """{"code":"validation-error","detail":"WPF reports a validation error on this element."}"""),
            Capture("", """{"code":"form-no-edit","detail":"The form has no draft to save."}"""),
            Capture().Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1"),
            Capture().Replace("\"control\":\"Button\"", "\"control\":\"Button\",\"value\":\"PRIVATE\""),
            Capture(Site.Replace("\"line\":7", "\"line\":7,\"raw\":\"PRIVATE\"")),
            Capture(Site.Replace("\"state\":\"success\"", "\"state\":\"success\",\"state\":\"failed\"")),
            Capture().Replace("A parent element is disabled.", "PRIVATE"),
            Capture().Replace("ancestor-disabled", "PRIVATE"),
            """{"schemaVersion":1,"timestampFrequency":100,"truncated":false,"bindings":[]}""",
            """{"schemaVersion":1,"PRIVATE":{}""",
            new string(' ', 4 * 1024 * 1024) + Capture()
        })
        {
            var report = await Explain(text, "--json");
            Assert.Equal(1, report.ExitCode);
            Assert.Empty(report.Stdout);
            Assert.DoesNotContain("PRIVATE", report.Stderr);
        }
    }

    [Theory]
    [InlineData("schemaVersion\":1", "schemaVersion\":2")]
    [InlineData("Button", "PRIVATE<T>")]
    [InlineData("SaveButton", "PRIVATE\\n")]
    [InlineData("SaveButton", "\\u030Ainitial")]
    [InlineData("SaveButton", "L\\u202eån")]
    [InlineData("\"enabled\":false", "\"enabled\":true")]
    [InlineData("\"animated\":false", "\"animated\":true")]
    [InlineData("\"expression\"", "\" LeadingSpace\"")]
    [InlineData("\"expression\"", "\"Lån.\\u030Ainitial\"")]
    [InlineData("Local", "PRIVATE")]
    [InlineData("Views/Lån.xaml", "C:/PRIVATE.xaml")]
    [InlineData("Views/Lån.xaml", "Views/../PRIVATE.xaml")]
    [InlineData("Views/Lån.xaml", "Views/\\u202ePRIVATE.xaml")]
    [InlineData("Views/Lån.xaml", "Views/PRIVATE.json")]
    [InlineData("\"expression\"", "\"PRIVATE()\"")]
    [InlineData("\"line\":7", "\"line\":0")]
    [InlineData("\"column\":12", "\"column\":2147483648")]
    [InlineData("39ae55", "39ae5Z")]
    [InlineData("419838", "41983")]
    [InlineData("direct", "wpf")]
    [InlineData("success", "attached")]
    [InlineData("\"false\"", "\"PRIVATE\"")]
    public async Task Invalid_labels_ranges_and_states_fail_without_leaking_input(string before, string after)
    {
        var (exit, stdout, stderr) = await Explain(Capture().Replace(before, after), "--json");
        Assert.Equal(1, exit);
        Assert.Empty(stdout);
        Assert.DoesNotContain("PRIVATE", stderr);
    }

    [Fact]
    public async Task Usage_errors_precede_file_access()
    {
        Assert.Equal(2, (await RunToolAsync("explain")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("explain", "--json")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("explain", "missing.json", "--json", "--json")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("explain", "missing.json", "--top")).ExitCode);
        Assert.Equal(0, (await RunToolAsync("explain", "--help")).ExitCode);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> Explain(string text, params string[] options)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return await RunToolAsync(["explain", file, .. options]);
        }
        finally { File.Delete(file); }
    }
}
