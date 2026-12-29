using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using static TypedXaml.Wpf.Build.Tests.ToolProcess;

namespace TypedXaml.Wpf.Build.Tests;

public sealed partial class BindingProfileTests
{
    private const string Capture = """
        {
          "schemaVersion":1, "timestampFrequency":10000, "truncated":true,
          "bindings":[
            {"file":"Views/Loans.xaml","line":18,"column":7,"member":"Customer.Name","target":"TextBlock.Text","engine":"direct-grid",
             "notifications":120,"evaluations":20,"writes":12,"failures":0,"elapsedTicks":5},
            {"file":"Views/Loans.xaml","line":7,"column":3,"member":"expression","target":"TextBlock.Text","engine":"direct",
             "notifications":1,"evaluations":2,"writes":1,"failures":1,"elapsedTicks":30},
            {"file":"Views/Other.xaml","line":5,"column":4,"member":"Status","target":"ComboBox.SelectedItem","engine":"wpf",
             "notifications":null,"evaluations":null,"writes":null,"failures":null,"elapsedTicks":null}
          ]
        }
        """;

    [Fact]
    public async Task Profile_orders_by_elapsed_time_and_distinguishes_unobserved_from_zero()
    {
        var (exit, stdout, stderr) = await Report(Capture);
        Assert.True(exit == 0, stderr);
        Assert.Contains("2 measured, 1 unobserved WPF, 1 failure.", stdout);
        Assert.Contains("site limit", stdout);
        Assert.Contains("Views/Other.xaml(5,4)", stdout);
        Assert.Contains("3.000", stdout);
        Assert.Contains("0.500", stdout);
        Assert.True(stdout.IndexOf("Views/Loans.xaml(7,3)", StringComparison.Ordinal) <
            stdout.IndexOf("Views/Loans.xaml(18,7)", StringComparison.Ordinal));
        var result = await Report(Capture, "--json", "--sort", "source");
        using var report = JsonDocument.Parse(result.Stdout);
        var unmeasured = report.RootElement.GetProperty("bindings")[2];
        Assert.Equal(JsonValueKind.Null, unmeasured.GetProperty("evaluations").ValueKind);
        Assert.Equal(JsonValueKind.Null, unmeasured.GetProperty("elapsedMilliseconds").ValueKind);
    }

    [Fact]
    public async Task Top_limits_the_report_without_changing_capture_totals()
    {
        var (exit, stdout, stderr) = await Report(Capture, "--json", "--top", "1", "--sort", "notifications");
        Assert.True(exit == 0, stderr);
        using var document = JsonDocument.Parse(stdout);
        var root = document.RootElement;
        Assert.True(root.GetProperty("truncated").GetBoolean());
        var summary = root.GetProperty("summary");
        Assert.Equal(121, summary.GetProperty("notifications").GetInt32());
        Assert.Equal(22, summary.GetProperty("evaluations").GetInt32());
        Assert.Equal(13, summary.GetProperty("writes").GetInt32());
        Assert.Equal(1, summary.GetProperty("failures").GetInt32());
        Assert.Equal(3.5, summary.GetProperty("elapsedMilliseconds").GetDouble());
        var site = Assert.Single(root.GetProperty("bindings").EnumerateArray());
        Assert.Equal("Customer.Name", site.GetProperty("member").GetString());
        Assert.Equal(0.5, site.GetProperty("elapsedMilliseconds").GetDouble());
    }

    [Theory]
    [InlineData("timestampFrequency\":10000", "timestampFrequency\":0")]
    [InlineData("schemaVersion\":1", "schemaVersion\":2")]
    [InlineData("writes\":12", "writes\":-1")]
    [InlineData("writes\":12", "writes\":21")]
    [InlineData("failures\":0", "failures\":21")]
    [InlineData("evaluations\":20,\"writes\":12", "evaluations\":0,\"writes\":0")]
    [InlineData("writes\":null", "writes\":0")]
    [InlineData("Views/Loans.xaml", "C:/Private/View.xaml")]
    [InlineData("elapsedTicks\":5", "elapsedTicks\":9223372036854775807")]
    [InlineData("bindings\":[", "bindings\":[null,")]
    public async Task Invalid_or_ambiguous_profiles_fail_without_printing_partial_totals(string before, string after)
    {
        var (exit, stdout, stderr) = await Report(Capture.Replace(before, after), "--json");
        Assert.Equal(1, exit);
        Assert.Empty(stdout);
        Assert.NotEmpty(stderr);
    }

    [Fact]
    public async Task A_recovered_failure_can_write_a_fallback_in_the_same_evaluation()
    {
        var capture = Capture.Replace("evaluations\":2,", "evaluations\":1,", StringComparison.Ordinal);
        var (exit, stdout, stderr) = await Report(capture, "--json", "--sort", "failures", "--top", "1");
        Assert.True(exit == 0, stderr);
        using var report = JsonDocument.Parse(stdout);
        var site = Assert.Single(report.RootElement.GetProperty("bindings").EnumerateArray());
        Assert.Equal(1, site.GetProperty("evaluations").GetInt32());
        Assert.Equal(1, site.GetProperty("failures").GetInt32());
        Assert.Equal(1, site.GetProperty("writes").GetInt32());
    }

    [Fact]
    public async Task Invalid_arguments_fail_before_opening_the_file()
    {
        Assert.Equal(2, (await RunToolAsync("profile", "missing.json", "--top", "0")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("profile", "missing.json", "--sort", "name")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("profile", "missing.json", "--json", "--json")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("profile", "missing.json", "--compare", "--json")).ExitCode);
        Assert.Equal(2, (await RunToolAsync("profile", "missing.json", "--compare", "a", "--compare", "b")).ExitCode);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> Report(string input, params string[] options)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, input);
            var result = await RunToolAsync(["profile", file, .. options]);
            Assert.Equal(input, File.ReadAllText(file));
            return result;
        }
        finally { File.Delete(file); }
    }
}
