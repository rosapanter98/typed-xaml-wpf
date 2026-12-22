using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeExpressionPatternTests
{
    private const string Source = """
        namespace NativePrepareFixture;
        public enum Kind { A, B, C }
        public enum Phase { Idle, Busy }
        public class PatternModel : System.ComponentModel.INotifyPropertyChanged {
          public bool? Maybe { get; set; } = false;
          public bool Ready { get; set; } = true;
          public bool Or { get; set; } = true;
          public int Age { get; set; } = 5;
          public decimal Price { get; set; } = 100;
          public string? Name { get; set; } = "";
          public Kind Kind { get; set; } = Kind.B;
          public Kind? Other { get; set; } = Kind.A;
          public Phase State { get; set; }
          public object? Value { get; set; } = 3;
          public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add {} remove {} }
        }
        """;

    [Theory]
    [InlineData("Maybe is null or false", true)]
    [InlineData("Maybe is not null and Ready", true)]
    [InlineData("Maybe is null or Ready", true)]
    [InlineData("Maybe is null or (Age == 5)", true)]
    [InlineData("Maybe is null OR Ready", true)]
    [InlineData("Maybe is null or true and Ready", false)]
    [InlineData("Age is 1 or 5", true)]
    [InlineData("Age is > 0 and < 5", false)]
    [InlineData("Age is gt 0 and lte 5", true)]
    [InlineData("Age is (> 0 and < 3) or 5", true)]
    [InlineData("Age is > 0 and < 9 and Ready", true)]
    [InlineData("Age is > 0 and Age lt 9", true)]
    [InlineData("Name is null or ''", true)]
    [InlineData("Name is 'xx' or 'long' or ''", true)]
    [InlineData("Name is { Length: > 0 and < 5 }", false)]
    [InlineData("Ready and Maybe == false", true)]
    [InlineData("Ready or Age == 1", true)]
    [InlineData("@Or and Ready", true)]
    [InlineData("Value is not Kind", true)]
    [InlineData("Value is Phase or Kind", false)]
    [InlineData("Value is Kind or int", true)]
    [InlineData("(Value switch { Kind => 1, _ => 2 }) == 2", true)]
    [InlineData("((Ready ? 'a' : 'b') + Age) == 'a5'", true)]
    [InlineData("Kind is Kind.A", false)]
    [InlineData("Kind is Kind.A or Kind.B", true)]
    [InlineData("Kind is not Kind.A", true)]
    [InlineData("Kind is not Kind.A and Kind == Kind.B", true)]
    [InlineData("Kind == Kind.B", true)]
    [InlineData("(Kind)Age == Kind", false)]
    [InlineData("State is Phase.Idle", true)]
    [InlineData("State is Phase.Busy or Phase.Idle", true)]
    [InlineData("Other is Kind.A", true)]
    [InlineData("Value is int", true)]
    [InlineData("Value is string", false)]
    public void Patterns_and_operator_words_keep_their_meaning(string expression, bool expected)
    {
        foreach (var target in new[] { "Border Tag", "Button Content" })
        {
            var markup = "<" + target + "=\"{= " + expression.Replace("<", "&lt;").Replace(">", "&gt;") + "}\" />";
            Assert.Equal(expected, Evaluate(markup));
        }
    }

    [Theory]
    [InlineData("Price + '%'", "100%")]
    [InlineData("Age + 'm'", "5m")]
    [InlineData("'#' + Age", "#5")]
    [InlineData("Age + ' ' + 'x'", "5 x")]
    public void Adding_a_single_character_literal_concatenates_text(string expression, string expected) =>
        Assert.Equal(expected, Evaluate("<Border Tag=\"{= " + expression + "}\" />"));

    [Fact]
    public void Unsupported_type_syntax_reports_a_located_error()
    {
        var fixture = Prepare("<Border Tag=\"{= Kind is Missing.Type}\" />");
        fixture.AssertFailure("TX0201");
        Assert.All(fixture.Result.Diagnostics.Where(item => item.IsError), item => Assert.Equal(fixture.Input.FilePath, item.FilePath));
    }

    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, dataType: "local:PatternModel", extraSource: Source);

    private static object? Evaluate(string body)
    {
        var fixture = Prepare(body);
        fixture.AssertSuccess(1);
        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource,
            cancellationToken: TestContext.Current.CancellationToken)).Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, body + string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly)).Single(item => item.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var binding = Assert.IsType<MultiBinding>(method.Invoke(null, [0]));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.PatternModel", true)!)!;
        return binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("{wx:Bind Name, FallbackValue='None}", "FallbackValue")]
    [InlineData("{wx:Bind Name, StringFormat='Hi {0}}", "StringFormat")]
    public void An_unterminated_quoted_option_is_reported(string markup, string option)
    {
        var fixture = NativeTestSchema.Prepare($"<TextBlock Text=\"{markup}\"/>");
        Assert.False(fixture.Result.Success);
        Assert.Contains(fixture.Result.Diagnostics, item => item.Id == "TX0215" &&
            item.Message.Contains(option + " has an unterminated quoted value.", StringComparison.Ordinal));
    }
}
