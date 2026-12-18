using System;
using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.CodeAnalysis;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class WpfComponentMetadataTests
{
    [Fact]
    public void Wpf_validates_then_coerces_and_reports_effective_values()
    {
        var meter = Create("""
            [DependencyProperty(Default = 2, TwoWay = true, AffectsMeasure = true,
                Changed = nameof(Record), Coerce = nameof(Limit), Validate = nameof(Positive))]
            public partial int Level { get; set; }
            private static bool Positive(int input) => input > 0;
            private int Limit(int input) => Math.Min(input, 10);
            private void Record(int before, int after) => History = $"{before}->{after}";

            [DependencyProperty] public partial string? History { get; private set; }
            """);
        var level = Property(meter, "Level");
        var history = Property(meter, "History");
        var metadata = Assert.IsType<FrameworkPropertyMetadata>(level.GetMetadata(meter));
        Assert.True(metadata.BindsTwoWayByDefault);
        Assert.True(metadata.AffectsMeasure);
        Assert.Equal(2, meter.GetValue(level));
        Assert.Throws<ArgumentException>(() => meter.SetValue(level, -1));
        meter.SetValue(level, 15);
        Assert.Equal(10, meter.GetValue(level));
        Assert.Equal("2->10", meter.GetValue(history));
        Assert.True(history.ReadOnly);
        Assert.Throws<InvalidOperationException>(() => meter.SetValue(history, "forged"));
        meter.ClearValue(level);
        Assert.Equal("10->2", meter.GetValue(history));
    }

    [Fact]
    public void Partial_hook_and_named_callbacks_observe_direct_Wpf_changes()
    {
        var meter = Create("""
            [DependencyProperty] public partial string? Input { get; set; }
            private partial void OnInputChanged(string? text) => Length = text?.Length ?? 0;

            [DependencyProperty(Changed = nameof(Update))] public partial int Length { get; private set; }
            private void Update(int length) => Count = length;

            [DependencyProperty(Changed = nameof(Record), Coerce = nameof(Double))]
            public partial int Count { get; private set; }
            private static object Double(DependencyObject target, object value) => (int)value * 2;
            private static void Record(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
                ((Meter)target).Note = args.Property.Name + args.NewValue;

            [DependencyProperty(Default = "")] public partial string Note { get; private set; }
            partial void OnNoteChanged(string text) => Saved = text;
            [DependencyProperty] public partial string? Saved { get; private set; }
            """);
        var input = Property(meter, "Input");
        var note = Property(meter, "Note");
        Assert.Equal("", meter.GetValue(note));
        meter.SetValue(input, "test");
        Assert.Equal("Count8", meter.GetValue(note));
        meter.ClearValue(input);
        Assert.Equal("Count0", meter.GetValue(note));
        Assert.Equal("Count0", meter.GetValue(Property(meter, "Saved")));
    }

    [Fact]
    public void Positional_defaults_use_the_same_Wpf_metadata_as_named_defaults()
    {
        var meter = Create("""
            [DependencyProperty(3, TwoWay = true)] public partial double Size { get; set; }
            [DependencyProperty(DayOfWeek.Monday)] public partial DayOfWeek? Day { get; set; }
            [DependencyProperty(null)] public partial string? Name { get; set; }
            """);
        var size = Property(meter, "Size");
        Assert.True(Assert.IsType<FrameworkPropertyMetadata>(size.GetMetadata(meter)).BindsTwoWayByDefault);
        Assert.Equal(3d, meter.GetValue(size));
        Assert.Equal(DayOfWeek.Monday, meter.GetValue(Property(meter, "Day")));
        Assert.Null(meter.GetValue(Property(meter, "Name")));
    }

    [Fact]
    public void Registration_boxes_defaults_as_their_declared_types()
    {
        var meter = Create("""
            [DependencyProperty(Default = DayOfWeek.Friday)] public partial DayOfWeek? Day { get; set; }
            [DependencyProperty(Default = double.NaN)] public partial double Width { get; set; }
            [DependencyProperty(Default = "a\"b\n")] public partial string Title { get; set; }
            [DependencyProperty(Default = 10)] public partial double Ratio { get; set; }
            [DependencyProperty(DefaultMember = nameof(Step))] public partial decimal Price { get; set; }
            [DependencyProperty(DefaultMember = nameof(ShortDelay))] public partial TimeSpan? Delay { get; set; }
            [DependencyProperty(DefaultMember = nameof(Origin))] public partial DateTime Start { get; set; }
            private const decimal Step = 1.25m;
            private static TimeSpan ShortDelay => TimeSpan.FromMilliseconds(500);
            private static DateTime Origin() => DateTime.UnixEpoch;
            """);
        Assert.Equal(DayOfWeek.Friday, meter.GetValue(Property(meter, "Day")));
        Assert.Equal(double.NaN, meter.GetValue(Property(meter, "Width")));
        Assert.Equal("a\"b\n", meter.GetValue(Property(meter, "Title")));
        Assert.Equal(10d, meter.GetValue(Property(meter, "Ratio")));
        Assert.Equal(1.25m, meter.GetValue(Property(meter, "Price")));
        Assert.Equal(TimeSpan.FromMilliseconds(500), meter.GetValue(Property(meter, "Delay")));
        Assert.Equal(DateTime.UnixEpoch, meter.GetValue(Property(meter, "Start")));
    }

    [Theory]
    [InlineData("1, Default = 2", "", "Default")]
    [InlineData("1, DefaultMember = nameof(Start)", "static int Start => 2;", "DefaultMember")]
    [InlineData("\"1\"", "", "Default")]
    [InlineData("Default = null", "", "Default")]
    [InlineData("Default = \"1\"", "", "Default")]
    [InlineData("Default = DayOfWeek.Friday", "", "Default")]
    [InlineData("Default = 0, DefaultMember = nameof(Start)", "static int Start => 2;", "DefaultMember")]
    [InlineData("DefaultMember = nameof(Start)", "int Start => 2;", "DefaultMember")]
    [InlineData("DefaultMember = nameof(Start)", "static double Start => 1;", "DefaultMember")]
    [InlineData("TwoWay = true", "", "TwoWay")]
    [InlineData("Validate = nameof(Check)", "bool Check(int i) => true;", "Validate")]
    [InlineData("Coerce = nameof(Limit)", "double Limit(int i) => i;", "Coerce")]
    [InlineData("Changed = nameof(Update)", "void Update(ref int i) { }", "Changed")]
    [InlineData("Changed = nameof(Update)", "void Update(int i) { } void Update(int i, int j) { }", "Changed")]
    [InlineData("Changed = nameof(Update)", "void Update(int i) { } partial void OnLevelChanged(int i) { }", "Changed")]
    [InlineData("", "partial void OnLevelChanged(string text) { }", "OnLevelChanged")]
    [InlineData("", "private int LevelPropertyKey;", "already declares", "TX2504")]
    public void Invalid_metadata_reports_the_problem_at_the_property(string options, string members,
        string reason, string rule = "TX2500")
    {
        var (_, result) = WpfComponentGeneratorTests.Compile($$"""
            using System;
            using System.Windows;
            using TypedXaml.Wpf;
            public partial class Meter : DependencyObject
            {
                [DependencyProperty({{options}})] public partial int Level { get; private set; }
                {{members}}
            }
            """);
        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(rule, error.Id);
        Assert.Contains(reason, error.GetMessage());
        Assert.Equal(5, error.Location.GetLineSpan().StartLinePosition.Line);
    }

    private static DependencyProperty Property(DependencyObject owner, string name) =>
        (DependencyProperty)owner.GetType().GetField(name + "Property")!.GetValue(null)!;

    private static DependencyObject Create(string members)
    {
        var (compilation, result) = WpfComponentGeneratorTests.Compile($$"""
            using System;
            using System.Windows;
            using TypedXaml.Wpf;
            public partial class Meter : DependencyObject
            {
                {{members}}
            }
            """);
        Assert.Empty(result.Diagnostics);
        using var image = new MemoryStream();
        var emit = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        Assert.DoesNotContain(emit.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        return (DependencyObject)Activator.CreateInstance(Assembly.Load(image.ToArray()).GetType("Meter")!)!;
    }
}
