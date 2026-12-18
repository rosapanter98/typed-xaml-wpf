using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XamlToCSharpGenerator.Core.Models;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeExpressionSyntaxTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public enum LoanStatus { Ready, Overdue }
          public sealed partial class SyntaxModel {
            public string Name => "Ready";
            public string? ChildText { get; set; } = "Captured child";
            public bool Flag => true;
            public int Count => 3;
            public LoanStatus Status => LoanStatus.Overdue;
            public SyntaxModel? Child => null;
            public System.Collections.ObjectModel.ObservableCollection<string>? Items { get; set; }
          }
        }
        """;

    [Theory]
    [InlineData("(Name: Name, Flag: Flag)")]
    [InlineData("(Caption: Name, Enabled: Flag)")]
    public void Tuple_labels_leave_only_value_operands_as_dependencies(string code)
    {
        var (binding, model) = CompileBinding(code);
        Assert.Equal(("Ready", true), Assert.IsType<(string, bool)>(
            binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture)));
        var properties = binding.Bindings.OfType<Binding>()
            .SelectMany(binding => binding.Path!.PathParameters.OfType<PropertyDescriptor>())
            .Select(property => property.Name);
        Assert.Equal(new[] { "Name", "Flag" }, properties);
    }

    [Theory]
    [InlineData("Items?[0] ?? 'None'", "indexing")]
    [InlineData("Items[0]", "indexing")]
    [InlineData("Items is [_, ..]", "List patterns")]
    [InlineData("(Name, Flag) is (null, true)", "positional patterns")]
    [InlineData("Child is { Name: null } capture", "Pattern variables")]
    [InlineData("new { Name = Name }", "object creation")]
    [InlineData("ChildText is { } Name ? Name : 'None'", "Pattern variables")]
    [InlineData("ChildText is string local ? local : 'None'", "Pattern variables")]
    [InlineData("ChildText is var Name ? Name : 'None'", "Pattern variables")]
    [InlineData("ChildText switch { string Name => Name, _ => 'None' }", "Pattern variables")]
    public void Unsupported_reads_or_creation_report_the_authored_attribute(string code, string reason)
    {
        var fixture = Prepare(code);
        fixture.AssertFailure("TX0201");
        var diagnostic = AssertAuthoredError(fixture);
        Assert.Contains(reason, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static DiagnosticInfo AssertAuthoredError(NativeFixture fixture)
    {
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        var owner = (IXmlLineInfo)Assert.Single(XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo)
            .Descendants().Attributes("Tag"));
        Assert.Equal(fixture.Input.FilePath, diagnostic.FilePath);
        Assert.Equal(owner.LineNumber, diagnostic.Line);
        Assert.Equal(owner.LinePosition, diagnostic.Column);
        return diagnostic;
    }

    [Theory]
    [InlineData("Child?.Name ?? 'None'")]
    [InlineData("Child is { }")]
    [InlineData("Count is > 0")]
    public void Observable_paths_and_patterns_without_implicit_reads_remain_supported(string code)
        => Prepare(code).AssertSuccess(1);

    [Fact]
    public void Null_coalescing_reads_the_child_and_uses_the_fallback_when_null()
    {
        var (binding, model) = CompileBinding("ChildText ?? 'None'");
        Assert.Equal("Captured child",
            binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture));

        model.GetType().GetProperty("ChildText")!.SetValue(model, null);
        Assert.Equal("None",
            binding.Converter.Convert([model], typeof(object), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Interpolated_strings_observe_each_authored_property()
    {
        var (binding, model) = CompileBinding("""$"Showing {Count} items marked {Name}." """);

        Assert.Equal("Showing 3 items marked Ready.",
            binding.Converter.Convert([model], typeof(string), null!, CultureInfo.InvariantCulture));
        var properties = binding.Bindings.OfType<Binding>()
            .SelectMany(item => item.Path!.PathParameters.OfType<PropertyDescriptor>())
            .Select(property => property.Name);
        Assert.Equal(["Count", "Name"], properties);
    }

    [Fact]
    public void A_switch_over_a_model_enum_can_return_a_predefined_wpf_brush()
    {
        var (binding, model) = CompileBinding(
            "Status switch { LoanStatus.Overdue => Brushes.IndianRed, _ => Brushes.Transparent }", "Background");

        var brush = Assert.IsType<System.Windows.Media.SolidColorBrush>(
            binding.Converter.Convert([model], typeof(System.Windows.Media.Brush), null!, CultureInfo.InvariantCulture));
        Assert.Equal(System.Windows.Media.Colors.IndianRed, brush.Color);
        var property = Assert.Single(binding.Bindings.OfType<Binding>()
            .SelectMany(item => item.Path!.PathParameters.OfType<PropertyDescriptor>()));
        Assert.Equal("Status", property.Name);
    }

    [Fact]
    public void An_unknown_predefined_brush_reports_the_authored_expression()
    {
        var fixture = Prepare("Brushes.NoSuchColor", "Background");
        fixture.AssertFailure("TX0201");
        Assert.Contains(fixture.Result.Diagnostics, diagnostic => diagnostic.Message.Contains("NoSuchColor", StringComparison.Ordinal));
    }

    [Fact]
    public void An_application_enum_can_keep_the_brushes_name_alongside_qualified_wpf_values()
    {
        const string extraSource = """
            namespace NativePrepareFixture
            {
                public enum Brushes { IndianRed, Transparent }
                public sealed partial class SyntaxModel
                {
                    public Brushes Swatch => Brushes.IndianRed;
                }
            }
            """;

        var (binding, model) = CompileBinding(
            "Swatch switch { Brushes.IndianRed => System.Windows.Media.Brushes.Orange, _ => System.Windows.Media.Brushes.Transparent }",
            "Background", extraSource);

        var brush = Assert.IsType<System.Windows.Media.SolidColorBrush>(
            binding.Converter.Convert([model], typeof(System.Windows.Media.Brush), null!, CultureInfo.InvariantCulture));
        Assert.Equal(System.Windows.Media.Colors.Orange, brush.Color);
    }

    private const string PatternModels = """
        namespace NativePrepareFixture
        {
            public sealed partial class SyntaxModel : PatternObservable
            {
                private PatternItem? item;
                private System.Windows.Point? position;
                public PatternItem? Item { get => item; set => Update(ref item, value); }
                public System.Windows.Point? Position { get => position; set => Update(ref position, value); }
            }

            public class PatternItem : PatternObservable
            {
                private bool isOverdue;
                private int daysLate;
                private PatternSchedule? schedule = new();
                public int IsOverdueReads { get; private set; }
                public bool IsOverdue
                {
                    get { IsOverdueReads++; return isOverdue; }
                    set => Update(ref isOverdue, value);
                }
                public int DaysLate { get => daysLate; set => Update(ref daysLate, value); }
                public PatternSchedule? Schedule { get => schedule; set => Update(ref schedule, value); }
                public int DaysLateField;
                public System.ReadOnlySpan<char> Unobservable => "Pending";
            }

            public sealed class SpecialItem : PatternItem
            {
                public bool IsSpecial => true;
            }

            public sealed class PatternSchedule : PatternObservable
            {
                private int daysLate;
                public int DaysLate { get => daysLate; set => Update(ref daysLate, value); }
            }

            public abstract class PatternObservable : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                protected void Update<T>(ref T field, T value,
                    [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
                {
                    if (System.Collections.Generic.EqualityComparer<T>.Default.Equals(field, value)) return;
                    field = value;
                    PropertyChanged?.Invoke(this, new(propertyName));
                }
            }
        }
        """;

    [Theory]
    [InlineData("Item is { IsOverdue: true, DaysLate: > 7 }", false)]
    [InlineData("Item is { IsOverdue: true, Schedule: { DaysLate: > 7 } }", true)]
    [InlineData("Item is { IsOverdue: true, Schedule.DaysLate: > 7 }", true)]
    [InlineData("Item switch { { IsOverdue: true, Schedule.DaysLate: > 7 } => true, _ => false }", true)]
    public void Property_patterns_follow_nested_notifications_and_receiver_replacement(string expression, bool nested) =>
        WithPatternTarget(expression, (target, model) =>
        {
            var itemType = model.GetType().Assembly.GetType("NativePrepareFixture.PatternItem", throwOnError: true)!;
            var item = Activator.CreateInstance(itemType)!;
            var days = nested ? Get(item, "Schedule")! : item;

            AssertExpressionValue(target, false);
            Set(model, "Item", item);
            AssertExpressionValue(target, false);
            Set(item, "IsOverdue", true);
            AssertExpressionValue(target, false);
            Set(days, "DaysLate", 8);
            AssertExpressionValue(target, true);
            Set(item, "IsOverdue", false);
            AssertExpressionValue(target, false);
            Set(item, "IsOverdue", true);
            AssertExpressionValue(target, true);

            if (nested)
            {
                Set(item, "Schedule", null);
                AssertExpressionValue(target, false);
                var schedule = Activator.CreateInstance(days.GetType())!;
                Set(schedule, "DaysLate", 9);
                Set(item, "Schedule", schedule);
                AssertExpressionValue(target, true);
                var reads = Get(item, "IsOverdueReads");
                Set(days, "DaysLate", 10);
                AssertExpressionValue(target, true);
                Assert.Equal(reads, Get(item, "IsOverdueReads"));
                Set(schedule, "DaysLate", 7);
                AssertExpressionValue(target, false);
                Set(schedule, "DaysLate", 9);
                AssertExpressionValue(target, true);
            }

            var replacement = Activator.CreateInstance(itemType)!;
            Set(model, "Item", replacement);
            AssertExpressionValue(target, false);
            var replacementReads = Get(replacement, "IsOverdueReads");
            Set(item, "IsOverdue", false);
            AssertExpressionValue(target, false);
            Assert.Equal(replacementReads, Get(replacement, "IsOverdueReads"));
        });

    [Fact]
    public void A_property_pattern_follows_replacement_of_a_nullable_struct() =>
        WithPatternTarget("Position is { X: > 0 }", (target, model) =>
        {
            AssertExpressionValue(target, false);
            Set(model, "Position", new Point(8, 0));
            AssertExpressionValue(target, true);
            Set(model, "Position", new Point(0, 8));
            AssertExpressionValue(target, false);
            Set(model, "Position", new Point(8, 0));
            AssertExpressionValue(target, true);
            Set(model, "Position", null);
            AssertExpressionValue(target, false);
        });

    private const string CollectionModels = """
        namespace NativePrepareFixture
        {
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Collections.Specialized;
            using System.ComponentModel;

            public sealed partial class SyntaxModel
            {
                private IReadOnlyCollection<int>? pendingItems;
                public IReadOnlyCollection<int>? PendingItems
                {
                    get => pendingItems;
                    set => Update(ref pendingItems, value);
                }
            }

            public class CollectionOnly : IReadOnlyCollection<int>, INotifyCollectionChanged
            {
                protected readonly List<int> Items = new();
                private NotifyCollectionChangedEventHandler? collectionChanged;
                public event NotifyCollectionChangedEventHandler? CollectionChanged
                {
                    add => collectionChanged += value;
                    remove => collectionChanged -= value;
                }
                public int CollectionListenerCount => collectionChanged?.GetInvocationList().Length ?? 0;
                public int CountReads { get; private set; }
                public int Count
                {
                    get { CountReads++; return Items.Count; }
                }

                public void AddItem()
                {
                    Items.Add(1);
                    collectionChanged?.Invoke(this,
                        new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, 1, Items.Count - 1));
                }

                public void ClearItems()
                {
                    Items.Clear();
                    collectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
                }

                public IEnumerator<int> GetEnumerator() => Items.GetEnumerator();
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public sealed class DualNotificationCollection : CollectionOnly, INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;

                public void AddWithPropertyChanged()
                {
                    Items.Add(1);
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
                }

                public void ClearWithPropertyChanged()
                {
                    Items.Clear();
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
                }
            }
        }
        """;

    [Theory]
    [InlineData("PendingItems?.Count > 0", "CollectionOnly")]
    [InlineData("PendingItems?.Count > 0", "DualNotificationCollection")]
    [InlineData("PendingItems is { Count: > 0 }", "CollectionOnly")]
    public void Collection_count_follows_live_notifications_and_collection_replacement(string expression, string collectionName) =>
        WithExpressionTarget(expression, PatternModels + CollectionModels, (target, model) =>
        {
            var collectionType = model.GetType().Assembly.GetType("NativePrepareFixture." + collectionName, throwOnError: true)!;
            var previous = Activator.CreateInstance(collectionType)!;

            AssertExpressionValue(target, false);
            Assert.Equal(0, CountCollectionListeners(previous));
            Set(model, "PendingItems", previous);
            AssertExpressionValue(target, false);
            Assert.True(CountCollectionListeners(previous) > 0);
            ChangeCollection(previous, "AddItem");
            AssertExpressionValue(target, true);
            ChangeCollection(previous, "ClearItems");
            AssertExpressionValue(target, false);

            if (previous is INotifyPropertyChanged)
            {
                ChangeCollection(previous, "AddWithPropertyChanged");
                AssertExpressionValue(target, true);
                ChangeCollection(previous, "ClearWithPropertyChanged");
                AssertExpressionValue(target, false);
            }

            var current = Activator.CreateInstance(collectionType)!;
            ChangeCollection(current, "AddItem");
            Set(model, "PendingItems", current);
            AssertExpressionValue(target, true);
            Assert.Equal(0, CountCollectionListeners(previous));
            Assert.True(CountCollectionListeners(current) > 0);
            var currentReads = Get(current, "CountReads");
            ChangeCollection(previous, "AddItem");
            AssertExpressionValue(target, true);
            Assert.Equal(currentReads, Get(current, "CountReads"));

            ChangeCollection(current, "ClearItems");
            AssertExpressionValue(target, false);
            ChangeCollection(current, "AddItem");
            AssertExpressionValue(target, true);
            Set(model, "PendingItems", null);
            AssertExpressionValue(target, false);
            Assert.Equal(0, CountCollectionListeners(current));
        });

    private static int CountCollectionListeners(object collection) =>
        Assert.IsType<int>(Get(collection, "CollectionListenerCount"));

    private static void ChangeCollection(object collection, string method) =>
        collection.GetType().GetMethod(method)!.Invoke(collection, null);

    private static void WithPatternTarget(string expression, Action<Border, object> exercise) =>
        WithExpressionTarget(expression, PatternModels, exercise);

    private static void WithExpressionTarget(string expression, string extraSource, Action<Border, object> exercise)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (binding, model) = CompileBinding(expression, extraSource: extraSource);
                var target = new Border { DataContext = model };
                try
                {
                    BindingOperations.SetBinding(target, FrameworkElement.TagProperty, binding);
                    exercise(target, model);
                    Assert.False(target.IsLoaded);
                    Assert.Null(PresentationSource.FromVisual(target));
                }
                finally
                {
                    BindingOperations.ClearBinding(target, FrameworkElement.TagProperty);
                    target.DataContext = null;
                }
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF expression checks timed out.");
        failure?.Throw();
    }

    private static void AssertExpressionValue(Border target, bool expected)
    {
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(expected, Assert.IsType<bool>(target.Tag));
    }

    [Theory]
    [InlineData("Item is { DaysLateField: > 7 }")]
    [InlineData("Item is { Unobservable: { Length: > 0 } }")]
    [InlineData("Item is SpecialItem { IsSpecial: true }")]
    [InlineData("Item is SpecialItem and { IsSpecial: true }")]
    public void Unobservable_property_pattern_reads_report_the_authored_attribute(string expression)
    {
        var fixture = Prepare(expression, extraSource: PatternModels);
        fixture.AssertFailure("TX0201");
        AssertAuthoredError(fixture);
    }

    private static object? Get(object model, string name) => model.GetType().GetProperty(name)!.GetValue(model);

    private static void Set(object model, string name, object? value) =>
        model.GetType().GetProperty(name)!.SetValue(model, value);

    private static (MultiBinding Binding, object Model) CompileBinding(string code, string target = "Tag", string extraSource = "")
    {
        var fixture = Prepare(code, target, extraSource);
        fixture.AssertSuccess(1);

        using var image = new MemoryStream();
        var compilation = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource));
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetType("NativePrepareFixture.View", throwOnError: true)!
            .GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        var binding = Assert.IsType<MultiBinding>(method.Invoke(null, [0]));
        var model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.SyntaxModel", throwOnError: true)!)!;
        return (binding, model);
    }

    private static NativeFixture Prepare(string code, string target = "Tag", string extraSource = "")
    {
        var body = new XElement(XName.Get("Border", NativeTestSchema.Presentation), new XAttribute(target, "{= " + code + "}"));
        return NativeTestSchema.Prepare(body.ToString(SaveOptions.DisableFormatting), dataType: "local:SyntaxModel", extraSource: Models + extraSource);
    }
}
