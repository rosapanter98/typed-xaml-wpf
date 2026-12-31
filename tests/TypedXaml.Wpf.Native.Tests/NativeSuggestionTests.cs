using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeSuggestionTests
{
    private static readonly MetadataReference Controls = NativeTestSchema.ControlReference("TypedXaml.Wpf.Controls", """
        using System;
        using System.Collections;
        using System.Threading;
        using System.Threading.Tasks;
        using System.Windows;
        namespace TypedXaml.Wpf.Controls;
        public sealed class SuggestionDisplay { public SuggestionDisplay(string path, Func<object,string> read) { } }
        public abstract class Picker : FrameworkElement
        {
            public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(Picker));
            public IEnumerable ItemsSource { get; set; }
            public static readonly DependencyProperty DisplayMemberPathProperty = DependencyProperty.Register(nameof(DisplayMemberPath), typeof(string), typeof(Picker));
            public string DisplayMemberPath { get; set; }
            public static readonly DependencyProperty CompiledDisplayMemberProperty = DependencyProperty.Register(nameof(CompiledDisplayMember), typeof(SuggestionDisplay), typeof(Picker));
            public SuggestionDisplay CompiledDisplayMember { get; set; }
            public static readonly DependencyProperty SuggestAsyncProperty = DependencyProperty.Register(nameof(SuggestAsync), typeof(Func<string,CancellationToken,Task<IEnumerable>>), typeof(Picker));
            public Func<string,CancellationToken,Task<IEnumerable>> SuggestAsync { get; set; }
        }
        public sealed class AutoCompleteBox : Picker
        {
            public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(AutoCompleteBox));
            public object SelectedItem { get; set; }
        }
        public sealed class MultiSelectComboBox : Picker
        {
            public static readonly DependencyProperty SelectedItemsProperty = DependencyProperty.Register(nameof(SelectedItems), typeof(IList), typeof(MultiSelectComboBox));
            public IList SelectedItems { get; set; }
        }
        """);

    private const string Model = """
        using System;
        using System.Collections.Generic;
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        using System.Threading;
        using System.Threading.Tasks;
        namespace NativePrepareFixture;
        public sealed class Company { public string Name => "company"; }
        public sealed record Borrower(Company? Company);
        public class Person { }
        public sealed class Employee : Person { }
        public sealed class People : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public Borrower[] Borrowers { get; } = [];
            public object[] DynamicItems { get; } = [];
            public Borrower? Person { get; set; }
            public Company? Wrong { get; set; }
            public ObservableCollection<Borrower> Chosen { get; } = [];
            public ObservableCollection<Company> WrongList { get; } = [];
            public int[] Numbers { get; } = [];
            public ObservableCollection<long> Longs { get; } = [];
            public ObservableCollection<int?> OptionalNumbers { get; } = [];
            public ObservableCollection<IComparable> Comparables { get; } = [];
            public Person[] Staff { get; } = [];
            public Employee Manager { get; set; } = new();
            internal Task<Borrower[]> Find(string text, CancellationToken token) => Task.FromResult(Borrowers);
            public Task<IReadOnlyList<Borrower>> FindList(string text, CancellationToken token) => throw new NotImplementedException();
            public Task<IEnumerable<Borrower>> @class(string text, CancellationToken token) => throw new NotImplementedException();
            public Task<Borrower[]> FindNoToken(string text) => throw new NotImplementedException();
            public Task<Borrower[]> FindObject(object text, CancellationToken token) => throw new NotImplementedException();
            public Task<Borrower> FindOne(string text, CancellationToken token) => throw new NotImplementedException();
            private Task<Borrower[]> FindHidden(string text, CancellationToken token) => throw new NotImplementedException();
            public static Task<Borrower[]> FindStatic(string text, CancellationToken token) => throw new NotImplementedException();
        }
        """;

    private static NativeFixture Prepare(string body) =>
        NativeTestSchema.Prepare(body, "local:People", """xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls" """,
            extraSource: Model, reference: Controls, implicitExtensions: true);

    [Theory]
    [InlineData("AutoCompleteBox", "SelectedItem", "Person")]
    [InlineData("MultiSelectComboBox", "SelectedItems", "Chosen")]
    public void Literal_paths_compile_with_typed_selections(string control, string selection, string path)
    {
        var fixture = Prepare($$"""<ui:{{control}} {{selection}}="{Bind {{path}}}" DisplayMemberPath="Company.Name" ItemsSource="{Bind Borrowers}"/>""");
        fixture.AssertSuccess(3);
        Assert.Contains("CompiledDisplayMember=", fixture.Result.PreparedXaml);
        Assert.Contains("DisplayMemberPath=\"Company.Name\"", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("AutoCompleteBox", "Find")]
    [InlineData("MultiSelectComboBox", "FindList")]
    [InlineData("AutoCompleteBox", "@class")]
    public void Typed_queries_compile_for_arrays_lists_and_sequences(string control, string name)
    {
        var fixture = Prepare($$"""<ui:{{control}} DisplayMemberPath="Company.Name" SuggestAsync="{wx:Handler {{name}}}"/>""");
        fixture.AssertSuccess(2);
        Assert.DoesNotContain(":Handler", fixture.Result.PreparedXaml);
        Assert.Contains("CompiledDisplayMember=", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("FindOne")]
    [InlineData("FindNoToken")]
    [InlineData("FindObject")]
    [InlineData("FindHidden")]
    [InlineData("FindStatic")]
    [InlineData("Missing")]
    public void Provider_must_be_an_accessible_cancellable_query(string name) =>
        Prepare($$"""<ui:MultiSelectComboBox SuggestAsync="{Handler {{name}}}"/>""").AssertFailure("TX0233");

    [Theory]
    [InlineData("""<ui:AutoCompleteBox ItemsSource="{Bind Borrowers}" DisplayMemberPath="Company.Naem"/>""", "TX0215")]
    [InlineData("""<ui:MultiSelectComboBox SuggestAsync="{Handler Find}" DisplayMemberPath="Missing"/>""", "TX0215")]
    [InlineData("""<ui:AutoCompleteBox SuggestAsync="{Handler Find}" SelectedItem="{Bind Wrong, Mode=TwoWay}"/>""", "TX0248")]
    [InlineData("""<ui:MultiSelectComboBox SelectedItems="{Bind WrongList}" ItemsSource="{Bind Borrowers}"/>""", "TX0248")]
    [InlineData("""<ui:MultiSelectComboBox SelectedItems="{Bind Longs}" ItemsSource="{Bind Numbers}"/>""", "TX0248")]
    [InlineData("""<ui:AutoCompleteBox SelectedItem="{Bind Manager, Mode=TwoWay}" ItemsSource="{Bind Staff}"/>""", "TX0248")]
    [InlineData("""<ui:AutoCompleteBox SelectedItem="{Bind Wrong, Mode=OneWayToSource}" ItemsSource="{Bind Borrowers}"/>""", "TX0248")]
    public void Errors_use_the_proven_item_type(string body, string id) => Prepare(body).AssertFailure(id);

    [Theory]
    [InlineData("OneWay")]
    [InlineData("OneTime")]
    public void Read_only_selection_can_supply_a_more_specific_item(string mode) =>
        Prepare($$"""<ui:AutoCompleteBox SelectedItem="{Bind Manager, Mode={{mode}}}" ItemsSource="{Bind Staff}"/>""")
            .AssertSuccess(2);

    [Theory]
    [InlineData("OptionalNumbers")]
    [InlineData("Comparables")]
    public void Multi_selection_accepts_compatible_boxed_values(string collection) =>
        Prepare($$"""<ui:MultiSelectComboBox SelectedItems="{Bind {{collection}}}" ItemsSource="{Bind Numbers}"/>""")
            .AssertSuccess(2);

    [Fact]
    public void Display_path_rename_writes_literal_property_names_even_for_keywords()
    {
        var fixture = Prepare("""<ui:AutoCompleteBox DisplayMemberPath="Company.Name" ItemsSource="{Bind Borrowers}"/>""");
        var property = Assert.IsAssignableFrom<IPropertySymbol>(
            Assert.Single(fixture.Compilation.GetTypeByMetadataName("NativePrepareFixture.Company")!.GetMembers("Name")));
        var edits = WpfBindingRenameService.FindPropertyEdits(fixture.Input, fixture.Compilation, property, "class",
            fixture.Options, TestContext.Current.CancellationToken, directOnly: false, implicitExtensions: true);
        Assert.Equal("class", Assert.Single(edits).NewText);
    }

    [Theory]
    [InlineData("{Binding Borrowers}", 0)]
    [InlineData("{Bind DynamicItems}", 1)]
    public void Unproven_items_keep_runtime_lookup(string source, int count)
    {
        var fixture = Prepare($$"""<ui:AutoCompleteBox ItemsSource="{{source}}" DisplayMemberPath="Runtime.Name"/>""");
        fixture.AssertSuccess(count);
        Assert.DoesNotContain("CompiledDisplayMember=", fixture.Result.PreparedXaml);
    }

    [Theory]
    [InlineData("SuggestAsync=\"{Handler Find", "FindList")]
    [InlineData("DisplayMemberPath=\"Company.N", "Name")]
    public void Completion_uses_the_provider_contract(string prefix, string expected)
    {
        var fixture = Prepare("""<ui:AutoCompleteBox SuggestAsync="{Handler Find}" DisplayMemberPath="Company.Name"/>""");
        var caret = fixture.Input.Text.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
        var completion = WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
            caret, TestContext.Current.CancellationToken, false, false, true);
        Assert.NotNull(completion);
        Assert.Contains(expected, completion.Members);
        Assert.DoesNotContain("FindObject", completion.Members);
        Assert.DoesNotContain("FindHidden", completion.Members);
        Assert.DoesNotContain("FindOne", completion.Members);
        Assert.Null(WpfBindingMemberCompletion.Find(fixture.Input, fixture.Compilation, fixture.Options, false,
            caret, TestContext.Current.CancellationToken, implicitProperties: false, attributeName: false,
            implicitExtensions: true, supportsGrid35: true, supportsEditor311: false));
    }

    [Fact]
    public void Handler_navigation_uses_the_resolved_method_and_authored_span()
    {
        var fixture = Prepare("""<ui:MultiSelectComboBox SuggestAsync="{wx:Handler F&#105;ndList}"/>""");
        var handlers = ImmutableArray.CreateBuilder<WpfFormHandlerReference>();
        _ = WpfBindingReferenceService.FindPropertyReferences(fixture.Input, fixture.Compilation, fixture.Options,
            TestContext.Current.CancellationToken, directOnly: false, implicitExtensions: true, handlers: handlers);
        var handler = Assert.Single(handlers);
        Assert.Equal("FindList", handler.Method.Name);
        Assert.Equal("F&#105;ndList", fixture.Input.Text.Substring(handler.MethodSpan.Start, handler.MethodSpan.Length));
    }
}
