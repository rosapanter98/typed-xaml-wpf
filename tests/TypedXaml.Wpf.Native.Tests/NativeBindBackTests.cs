using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Data;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeBindBackTests
{
    private const string Model = """
        using System;
        using System.Globalization;

        namespace NativePrepareFixture;

        public sealed class DistanceModel : Model
        {
            private decimal readOnlyDistance = 3;
            public decimal Distance { get; set; } = 2.5m;
            public decimal ReadOnlyDistance => readOnlyDistance;

            public string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture) + " km";
            public decimal Parse(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
            public void WriteReadOnly(string text) => readOnlyDistance = Parse(text);
            public string FormatWrongArgument(DateTime value) => "";
            public int FormatWrongResult(decimal value) => 42;
            public decimal ParseWrongArgument(int value) => value;
            public DateTime ParseWrongResult(string text) => default;
        }
        """;

    [Theory]
    [InlineData("Distance", "Parse", ", Mode=TwoWay", null, "2.5 km")]
    [InlineData("Distance", "Parse", "", "TwoWay", "2.5 km")]
    [InlineData("Distance", "Parse", "", null, "2.5 km")]
    [InlineData("ReadOnlyDistance", "WriteReadOnly", ", Mode=TwoWay", null, "3 km")]
    public void Formats_and_writes_through_the_generated_binding(
        string property, string reverse, string mode, string? pageMode, string firstDisplay)
    {
        var fixture = Prepare("Format(" + property + "), BindBack=" + reverse + mode +
            ", UpdateSourceTrigger=PropertyChanged, ValidatesOnExceptions=True", pageMode);
        fixture.AssertSuccess(1);

        var (binding, model) = CreateBinding(fixture);
        Assert.Contains(binding.Mode, new[] { BindingMode.Default, BindingMode.TwoWay });
        Assert.Equal(UpdateSourceTrigger.PropertyChanged, binding.UpdateSourceTrigger);
        Assert.True(binding.ValidatesOnExceptions);
        var accessor = Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(binding.Path.PathParameters));
        Assert.Equal(property, accessor.Name);
        Assert.Equal(firstDisplay, accessor.GetValue(model));
        accessor.SetValue(model, "6.75");
        Assert.Equal(6.75m, model.GetType().GetProperty(property)!.GetValue(model));
        Assert.Equal("6.75 km", accessor.GetValue(model));
    }

    [Fact]
    public void BindBack_infers_TwoWay_for_a_non_editor_target_and_respects_explicit_modes()
    {
        const string body = """<TextBlock Text="{wx:Bind Format(Distance), BindBack=Parse}" />""";
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:DistanceModel", extraSource: Model);
        fixture.AssertSuccess(1);
        var (binding, model) = CreateBinding(fixture);
        Assert.Equal(BindingMode.TwoWay, binding.Mode);
        var descriptor = Assert.IsAssignableFrom<PropertyDescriptor>(Assert.Single(binding.Path.PathParameters));
        descriptor.SetValue(model, "7.25");
        Assert.Equal("7.25 km", descriptor.GetValue(model));
        Prepare("Format(Distance), BindBack=Parse", pageMode: "OneWay").AssertFailure("TX0215");
        NativeTestSchema.Prepare(body.Replace("Parse}", "Parse, Mode=Default}"),
            dataType: "local:DistanceModel", extraSource: Model).AssertFailure("TX0215");
    }

    [Theory]
    [InlineData("FormatWrongArgument(Distance), BindBack=Parse, Mode=TwoWay")]
    [InlineData("FormatWrongResult(Distance), BindBack=Parse, Mode=TwoWay")]
    [InlineData("Format(Distance), BindBack=ParseWrongArgument, Mode=TwoWay")]
    [InlineData("Format(Distance), BindBack=ParseWrongResult, Mode=TwoWay")]
    [InlineData("Format(ReadOnlyDistance), BindBack=Parse, Mode=TwoWay")]
    [InlineData("Format(Distance), BindBack=Parse, Mode=OneWay")]
    [InlineData("Format(Distance), BindBack=Parse, Mode=TwoWay, Converter={x:Null}")]
    [InlineData("Distance, BindBack=Parse, Mode=TwoWay")]
    public void Reports_invalid_round_trips_in_the_authored_xaml(string binding)
    {
        var fixture = Prepare(binding);

        fixture.AssertFailure("TX0215");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.Id == "TX0215" && item.IsError);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(2, diagnostic.Line);
    }

    private static NativeFixture Prepare(string binding, string? pageMode = null) =>
        NativeTestSchema.Prepare($$"""<TextBox Text="{wx:Bind {{binding}}}" />""",
            dataType: "local:DistanceModel", extraSource: Model,
            declarations: pageMode is null ? "" : $"wx:Scope.DefaultBindMode=\"{pageMode}\"");

    private static (Binding Binding, object Model) CreateBinding(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var view = assembly.GetType("NativePrepareFixture.View")!;
        var factory = view.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var binding = Assert.IsType<Binding>(factory.Invoke(null, new object[] { 0 }));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DistanceModel")!)!;
        return (binding, model);
    }
}
