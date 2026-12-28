using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Binding;
using TypedXaml.Wpf.Core.Framework;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeLocalizationTests
{
    private static readonly XNamespace TypedXaml = "urn:typed-xaml";
    private static readonly XNamespace Presentation = NativeTestSchema.Presentation;
    private static readonly XNamespace Xaml = NativeTestSchema.Xaml;

    private const string StringsSource = """
        using System.Collections.Generic;
        using System.Globalization;
        using System.Resources;

        namespace NativePrepareFixture
        {
            public sealed class InMemoryResourceManager : ResourceManager
            {
                private readonly Dictionary<string, Dictionary<string, string>> table;

                public InMemoryResourceManager(Dictionary<string, Dictionary<string, string>> table)
                {
                    this.table = table;
                }

                public override string? GetString(string name, CultureInfo? culture)
                {
                    var tag = culture?.Name ?? string.Empty;
                    if (table.TryGetValue(tag, out var exact) && exact.TryGetValue(name, out var exactValue))
                        return exactValue;
                    var neutral = culture?.TwoLetterISOLanguageName ?? string.Empty;
                    if (table.TryGetValue(neutral, out var lang) && lang.TryGetValue(name, out var langValue))
                        return langValue;
                    if (table.TryGetValue("en-US", out var fallback) && fallback.TryGetValue(name, out var fallbackValue))
                        return fallbackValue;
                    return null;
                }
            }

            public class Strings
            {
                public static ResourceManager ResourceManager { get; } = new InMemoryResourceManager(
                    new Dictionary<string, Dictionary<string, string>>
                    {
                        ["en-US"] = new Dictionary<string, string>
                        {
                            ["SaveButton"] = "Save",
                            ["CancelButton"] = "Cancel",
                            ["CancelToolTip"] = "Discard changes",
                        },
                        ["nb-NO"] = new Dictionary<string, string>
                        {
                            ["SaveButton"] = "Lagre",
                            ["CancelButton"] = "Avbryt",
                            ["CancelToolTip"] = "Forkast endringer",
                        },
                        ["de-DE"] = new Dictionary<string, string>
                        {
                            ["SaveButton"] = "Speichern",
                            ["CancelButton"] = "Abbrechen",
                            ["CancelToolTip"] = "Änderungen verwerfen",
                        },
                    });

                public static string SaveButton => ResourceManager.GetString(nameof(SaveButton)) ?? nameof(SaveButton);
                public static string CancelButton => ResourceManager.GetString(nameof(CancelButton)) ?? nameof(CancelButton);
                public static string CancelToolTip => ResourceManager.GetString(nameof(CancelToolTip)) ?? nameof(CancelToolTip);
                public static string MissingAtRuntime => ResourceManager.GetString(nameof(MissingAtRuntime)) ?? nameof(MissingAtRuntime);
                public static int NumericValue => 42;
                public string InstanceOnly => "nope";
                internal static string InternalOnly => "secret";
                private static string PrivateOnly => "hidden";
            }

            public class NoManagerStrings
            {
                public static string SaveButton => "Save";
            }

            public class InstanceManagerStrings
            {
                public ResourceManager ResourceManager => Strings.ResourceManager;
                public static string SaveButton => "Save";
            }

            public class InternalManagerStrings
            {
                internal static ResourceManager ResourceManager => Strings.ResourceManager;
                public static string SaveButton => "Save";
            }

            public class WrongTypeManagerStrings
            {
                public static string ResourceManager => "not-a-manager";
                public static string SaveButton => "Save";
            }
        }
        """;

    [Fact]
    public void Live_sta_view_resolves_initial_culture_and_switches_immediately_on_language_change()
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBlock x:Name="SaveLabel" Text="{wx:Loc SaveButton}" />
              <Button x:Name="CancelBtn" Content="{Loc CancelButton}" ToolTip="{wx:Loc Key=CancelToolTip}" />
              <TextBlock x:Name="FallbackLabel" Text="{wx:Loc MissingAtRuntime}" />
            </StackPanel>
            """, dataType: null, implicitExtensions: true);
        fixture.AssertSuccess(4);

        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Null(prepared.Root!.Attribute(TypedXaml + "LocSource"));

        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            var saveLabel = Assert.IsType<TextBlock>(view.FindName("SaveLabel"));
            var cancelBtn = Assert.IsType<Button>(view.FindName("CancelBtn"));
            var fallbackLabel = Assert.IsType<TextBlock>(view.FindName("FallbackLabel"));

            Assert.Equal("Save", saveLabel.Text);
            Assert.Equal("Cancel", cancelBtn.Content);
            Assert.Equal("Discard changes", cancelBtn.ToolTip);
            Assert.Equal("MissingAtRuntime", fallbackLabel.Text);

            view.Language = XmlLanguage.GetLanguage("nb-NO");
            Assert.Equal("Lagre", saveLabel.Text);
            Assert.Equal("Avbryt", cancelBtn.Content);
            Assert.Equal("Forkast endringer", cancelBtn.ToolTip);
            Assert.Equal("MissingAtRuntime", fallbackLabel.Text);

            view.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("Speichern", saveLabel.Text);
            Assert.Equal("Abbrechen", cancelBtn.Content);
            Assert.Equal("Änderungen verwerfen", cancelBtn.ToolTip);

            view.Language = XmlLanguage.GetLanguage("en-US");
            Assert.Equal("Save", saveLabel.Text);
            Assert.Equal("Cancel", cancelBtn.Content);
            Assert.Equal("Discard changes", cancelBtn.ToolTip);
        });
    }

    private const string FormattedSource = StringsSource + """

        namespace NativePrepareFixture
        {
            public class Order : System.ComponentModel.INotifyPropertyChanged
            {
                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
                private decimal total;
                private Order? other;
                public decimal Total
                {
                    get => total;
                    set { total = value; PropertyChanged?.Invoke(this, new(nameof(Total))); }
                }
                public Order? Other
                {
                    get => other;
                    set { other = value; PropertyChanged?.Invoke(this, new(nameof(Other))); }
                }
            }
            public class Invoice
            {
                public static ResourceManager ResourceManager { get; } = new InMemoryResourceManager(new()
                {
                    ["en-US"] = new() { ["Due.Today"] = "Total {0:F2}, other {1:F1}", ["Bad"] = "{9}", ["Literal"] = "Use {Count}" },
                    ["de-DE"] = new() { ["Due.Today"] = "{{{1:F1}}} / {0:F2} / {1:F1}", ["Bad"] = "{0" }
                });
                public static string Due_Today => ResourceManager.GetString("Due.Today", null)!;
                public static string Bad => throw new System.Exception("Do not evaluate the property");
                public static string Literal => throw new System.Exception("Do not evaluate the property");
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Formatted_localization_follows_language_and_nested_arguments_without_losing_plain_labels(bool direct)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock x:Name="Live" Text="{Loc Due_Today, Total, Other.Total}"/>
                <Button x:Name="Bad" Content="{wx:Loc Bad, Total}" ToolTip="{wx:Loc Literal}"/>
            </StackPanel>
            """, dataType: "local:Order", declarations: """wx:LocSource="local:Invoice" wx:Scope.DefaultBindMode="OneTime" """,
            extraSource: FormattedSource, implicitExtensions: true, directBindings: direct);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var live = Assert.IsType<TextBlock>(view.FindName("Live"));
            var button = Assert.IsType<Button>(view.FindName("Bad"));
            dynamic Make(decimal total)
            {
                dynamic order = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.Order", true)!)!;
                order.Total = total;
                return order;
            }

            dynamic first = Make(18.5m);
            dynamic other = Make(5.1m);
            first.Other = other;
            view.DataContext = first;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("Total 18.50, other 5.1", live.Text);
            Assert.Equal("Bad", button.Content);
            Assert.Equal("Use {Count}", button.ToolTip);
            first.Total = 12.2m;
            Assert.Equal("Total 12.20, other 5.1", live.Text);
            view.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("{5,1} / 12,20 / 5,1", live.Text);
            Assert.Equal("Bad", button.Content);
            other.Total = 6.2m;
            Assert.Equal("{6,2} / 12,20 / 6,2", live.Text);
            first.Other = null;
            Assert.Equal("Due_Today", live.Text);
            first.Other = Make(7.3m);
            other.Total = 111.1m;
            Assert.Equal("{7,3} / 12,20 / 7,3", live.Text);
            dynamic next = Make(0m);
            next.Other = Make(9.4m);
            view.DataContext = next;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            first.Total = 33m;
            Assert.Equal("{9,4} / 0,00 / 9,4", live.Text);
        });
    }

    [Theory]
    [InlineData("SaveButton, Count, Count", null)]
    [InlineData("SaveButton, Misspelled", "TX0215")]
    [InlineData("SaveButton, Count,, Name", "TX0243")]
    [InlineData("SaveButton, Count,", "TX0243")]
    [InlineData("SaveButton, {wx:Bind Count}", "TX0243")]
    [InlineData("SaveButton, Count + 1", "TX0243")]
    [InlineData("SaveButton, 'Count'", "TX0243")]
    [InlineData(", SaveButton, Count", "TX0243")]
    [InlineData("SaveButton, Count, ", "TX0243")]
    [InlineData("Key=SaveButton, Count", "TX0243")]
    [InlineData("SaveButton, Arg0=Count", "TX0243")]
    public void Format_arguments_are_typed_positional_paths(string markup, string? expected)
    {
        var fixture = Prepare($$"""<TextBlock Text="{wx:Loc {{markup}}}" />""");
        if (expected is null) fixture.AssertSuccess(1);
        else fixture.AssertFailure(expected);
    }

    [Fact]
    public void Formatted_argument_error_selects_only_the_misspelled_segment_in_authored_XML()
    {
        var f = Prepare("""<Button Content="{wx:Loc SaveButton, Count, Child.M&#105;ssing}" />""");
        f.AssertFailure("TX0215");
        var diagnostic = Assert.Single(f.Result.Diagnostics, d => d.Id == "TX0215");
        var span = f.Result.DiagnosticSpans[diagnostic];
        Assert.Equal("M&#105;ssing", f.Input.Text.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Formatted_lookup_in_an_item_template_checks_arguments_against_the_item()
    {
        const string template = """
            <DataTemplate DataType="{x:Type local:Model}">
              <TextBlock Text="{wx:Loc SaveButton, Count}"/>
            </DataTemplate>
            """;
        var f = Prepare("<ItemsControl><ItemsControl.ItemTemplate>" + template +
            "</ItemsControl.ItemTemplate></ItemsControl>", dataType: "local:ChildModel");
        f.AssertSuccess(1);

        var dictionary = f.Input with { Text = $$"""
            <ResourceDictionary xmlns="{{Presentation}}" xmlns:x="{{Xaml}}"
                    xmlns:local="clr-namespace:NativePrepareFixture" xmlns:wx="urn:typed-xaml"
                    wx:LocSource="local:Strings">
                {{template}}
            </ResourceDictionary>
            """ };
        var result = new WpfNativeBindingCompiler().PrepareResourceDictionary(dictionary, f.Compilation, f.Options,
            TestContext.Current.CancellationToken);
        new NativeFixture(f.Compilation, dictionary, f.Options, result).AssertSuccess(1);
    }

    [Theory]
    [InlineData("public static ResourceManager ResourceManager { get; } = new(typeof(Catalog));", "NativePrepareFixture.Catalog")]
    [InlineData("public static ResourceManager ResourceManager { get; set; } = new(typeof(Catalog));", null)]
    [InlineData("public static ResourceManager ResourceManager => new ResourceManager(\"Test.Book\", typeof(Catalog).Assembly);", "Test.Book")]
    [InlineData("public static ResourceManager ResourceManager => new ResourceManager(\"Test.Book\", typeof(string).Assembly);", null)]
    [InlineData("public static ResourceManager ResourceManager => Strings.ResourceManager;", null)]
    [InlineData("public static ResourceManager ResourceManager => new InMemoryResourceManager(new());", null)]
    [InlineData("""
        private static ResourceManager? _manager;
        public static ResourceManager ResourceManager
        {
            get
            {
                if (_manager == null)
                {
                    var value = new ResourceManager("Test.Generated", typeof(Catalog).Assembly);
                    _manager = value;
                }
                return _manager;
            }
        }
        """, "Test.Generated", true)]
    public void Only_proven_local_resource_sets_publish_used_format_keys(string manager, string? expected, bool generated = false)
    {
        var attribute = generated ? """[System.CodeDom.Compiler.GeneratedCode("System.Resources.Tools.StronglyTypedResourceBuilder", "1.0")]""" : "";
        var source = StringsSource + "\n" + $$"""
            namespace NativePrepareFixture
            {
                {{attribute}}
                public class Catalog
                {
                    {{manager}}
                    public static string Due_Today => ResourceManager.GetString("Due.Today")!;
                    public static string Label => ResourceManager.GetString("Label")!;
                }
            }
            """;
        var f = NativeTestSchema.Prepare("""
            <StackPanel>
                <TextBlock Text="{wx:Loc Due_Today, Count, Name}"/>
                <TextBlock Text="{wx:Loc Due_Today, Name, Name}"/>
                <TextBlock Text="{wx:Loc Label}"/>
            </StackPanel>
            """, declarations: """wx:LocSource="local:Catalog" """, extraSource: source);
        f.AssertSuccess(3);
        if (expected is null) Assert.Empty(f.Result.LocalizedFormats);
        else Assert.Equal((expected, "Due.Today", 2), Assert.Single(f.Result.LocalizedFormats));
    }

    [Fact]
    public void A_key_repair_keeps_XML_quoting_and_never_changes_an_argument_with_the_same_spelling()
    {
        var f = NativeTestSchema.Prepare("""
            <TextBlock Text="{wx:Loc &quot;Count&quot;, Count}"/>
            """, declarations: """wx:LocSource="local:Catalog" """,
            extraSource: StringsSource + "\n" + """
                namespace NativePrepareFixture
                {
                    public class Catalog : Strings { public static string Counts => "Counts"; }
                }
                """);
        f.AssertFailure("TX0243");
        var position = f.Input.Text.IndexOf("Count&quot;", StringComparison.Ordinal);
        WpfBindingMigrationQuickFix? Fix(bool current) => WpfBindingMigrationService.FindLocalizationKeyFix(
            f.Input, f.Compilation, new TextSpan(position, 0), f.Options, false, false, false,
            TestContext.Current.CancellationToken, supportsEditor37: current);
        Assert.Null(Fix(false));
        var fix = Fix(true);
        Assert.NotNull(fix);
        Assert.True(fix.TryApply(f.Input.Text, out var updated));
        Assert.Contains("{wx:Loc &quot;Counts&quot;, Count}", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void Formatted_keys_and_argument_segments_have_disjoint_references_and_versioned_completions()
    {
        var f = NativeTestSchema.Prepare("""
            <TextBlock Text="{wx:Loc &quot;Due_Today&quot;, Total, Other.T&#111;tal}"/>
            """, dataType: "local:Order", declarations: """wx:LocSource="local:Invoice" """, extraSource: FormattedSource);
        f.AssertSuccess(1);
        var token = TestContext.Current.CancellationToken;
        var key = Assert.Single(WpfBindingReferenceService.FindLocalizationReferences(
            f.Input, f.Compilation, f.Options, cancellationToken: token));
        Assert.Equal("Due_Today", f.Input.Text.Substring(key.KeySpan.Start, key.KeySpan.Length));
        var members = WpfBindingReferenceService.FindPropertyReferences(f.Input, f.Compilation, f.Options, token);
        Assert.Equal(new[] { "Total", "Other", "T&#111;tal" },
            members.Select(m => f.Input.Text.Substring(m.Span.Start, m.Span.Length)));

        var input = f.Input with { Text = f.Input.Text.Replace("Other.T&#111;tal", "Other.To", StringComparison.Ordinal) };
        var caret = input.Text.IndexOf("Other.To", StringComparison.Ordinal) + "Other.To".Length;
        WpfBindingMemberCompletion? Complete(bool current) => WpfBindingMemberCompletion.Find(input, f.Compilation,
            f.Options, false, caret, token, implicitProperties: false, attributeName: false, implicitExtensions: false,
            supportsGrid35: true, supportsEditor36: true, supportsEditor37: current);
        Assert.Equal("Total", Assert.Single(Complete(true)!.Members));
        Assert.Null(Complete(false));
    }

    [Fact]
    public void Localized_designer_key_follows_the_resource_name_used_by_the_property()
    {
        const string designer = """
            namespace NativePrepareFixture
            {
                public class Designer
                {
                    private const string Greeting = "Grüße & \"{label}\"\tA\\B\n👋";
                    public static ResourceManager ResourceManager { get; } = new InMemoryResourceManager(new()
                    {
                        ["de-DE"] = new() { ["Save.Button"] = "Speichern", [Greeting] = "Hallo" },
                        ["nb-NO"] = new() { ["Save.Button"] = "Lagre", [Greeting] = "Hei" },
                    });
                    public static string Save_Button
                    {
                        get { return ResourceManager.GetString("Save.Button", null)!; }
                    }
                    public static string Greeting_Label => ResourceManager.GetString(culture: null, name: Greeting) ?? "Hi";
                    public static string Missing_Label => ResourceManager.GetString("Missing.Label", null)!;
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <Button x:Name="Label" Content="{wx:Loc Save_Button}" ToolTip="{wx:Loc Key=Greeting_Label}" />
                <TextBlock x:Name="Missing" Text="{wx:Loc Missing_Label}" />
            </StackPanel>
            """, declarations: """wx:LocSource="local:Designer" """, extraSource: StringsSource + "\n" + designer);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            var label = Assert.IsType<Button>(view.FindName("Label"));
            Assert.Equal("Missing_Label", Assert.IsType<TextBlock>(view.FindName("Missing")).Text);
            view.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("Speichern", label.Content);
            Assert.Equal("Hallo", label.ToolTip);
            view.Language = XmlLanguage.GetLanguage("nb-NO");
            Assert.Equal("Lagre", label.Content);
            Assert.Equal("Hei", label.ToolTip);
        });
    }

    [Fact]
    public void Localized_properties_never_run_opaque_getters_or_infer_keys_from_other_managers()
    {
        const string source = """
            namespace NativePrepareFixture
            {
                public class Custom
                {
                    public static ResourceManager ResourceManager => Strings.ResourceManager;
                    private static string OtherKey => "CancelButton";
                    public static string SaveButton => Strings.ResourceManager.GetString("CancelButton", null)!;
                    public static string CancelToolTip => ResourceManager.GetString(OtherKey, null)!;
                    public static string CancelButton => throw new System.Exception("must not run");
                }
            }
            """;
        AssertPropertyNameFallback(source);
    }

    [Fact]
    public void Localized_composite_getters_keep_the_property_key()
    {
        const string source = """
            namespace NativePrepareFixture
            {
                public class Custom
                {
                    public static ResourceManager ResourceManager => Strings.ResourceManager;
                    public static string SaveButton => ResourceManager.GetString("Optional.Save", null)
                        ?? ResourceManager.GetString(nameof(SaveButton), null)!;
                    public static string CancelButton => ResourceManager.GetString("Optional.Cancel", null)
                        ?? Strings.CancelButton;
                    public static string CancelToolTip => new InMemoryResourceManager(new()).GetString("Other", null)!;
                }
            }
            """;
        AssertPropertyNameFallback(source);
    }

    private static void AssertPropertyNameFallback(string source)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
                <Button x:Name="Save" Content="{wx:Loc SaveButton}" />
                <Button x:Name="Cancel" Content="{wx:Loc CancelButton}" ToolTip="{wx:Loc CancelToolTip}" />
            </StackPanel>
            """, declarations: """wx:LocSource="local:Custom" """, extraSource: StringsSource + "\n" + source);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (_, view) = LoadLiveView(fixture);
            view.Language = XmlLanguage.GetLanguage("de-DE");
            Assert.Equal("Speichern", Assert.IsType<Button>(view.FindName("Save")).Content);
            var cancel = Assert.IsType<Button>(view.FindName("Cancel"));
            Assert.Equal("Abbrechen", cancel.Content);
            Assert.Equal("Änderungen verwerfen", cancel.ToolTip);
        });
    }

    [Fact]
    public void Coexists_with_compiled_bindings_and_direct_bindings_on_same_view()
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Loc SaveButton}" />
              <TextBlock Text="{wx:Bind Name, Mode=OneWay}" />
              <Button Content="{Loc CancelButton}" />
            </StackPanel>
            """, directBindings: true, implicitExtensions: true);
        fixture.AssertSuccess(3);
    }

    [Fact]
    public void Unused_loc_source_strips_attribute_and_emits_nothing()
    {
        var fixture = Prepare("""<TextBlock Text="Static" />""");
        fixture.AssertSuccess(0);

        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        Assert.Null(prepared.Root!.Attribute(TypedXaml + "LocSource"));
    }

    [Fact]
    public void Missing_loc_source_reports_tx0243()
    {
        var fixture = NativeTestSchema.Prepare("""<TextBlock Text="{wx:Loc SaveButton}" />""", extraSource: StringsSource);
        fixture.AssertFailure("TX0243");
        Assert.Contains(fixture.Result.Diagnostics, d =>
            d.Id == "TX0243" && d.IsError && d.Message.Contains("tx:LocSource", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SaveButon", "SaveButton")]
    [InlineData("savebutton", "SaveButton")]
    [InlineData("CancelButon", "CancelButton")]
    public void Missing_key_reports_tx0243_with_typo_suggestion(string typo, string expectedSuggestion)
    {
        var fixture = Prepare($$"""<TextBlock Text="{wx:Loc {{typo}}}" />""");
        fixture.AssertFailure("TX0243");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(d => d.Id == "TX0243"));
        Assert.Contains(typo, diagnostic.Message, StringComparison.Ordinal);
        Assert.EndsWith("Did you mean '" + expectedSuggestion + "'?", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CompletelyUnknownKey")]
    [InlineData("NumericValue")]
    [InlineData("InstanceOnly")]
    [InlineData("InternalOnly")]
    [InlineData("PrivateOnly")]
    [InlineData("ResourceManager")]
    public void Invalid_or_non_public_static_string_keys_report_tx0243(string key)
    {
        var fixture = Prepare($$"""<TextBlock Text="{wx:Loc {{key}}}" />""");
        fixture.AssertFailure("TX0243");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics.Where(d => d.Id == "TX0243"));
        Assert.DoesNotContain("Did you mean", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("local:NoManagerStrings")]
    [InlineData("local:InstanceManagerStrings")]
    [InlineData("local:InternalManagerStrings")]
    [InlineData("local:WrongTypeManagerStrings")]
    [InlineData("local:MissingStringsClass")]
    [InlineData("")]
    public void Invalid_loc_source_reports_tx0243(string locSource)
    {
        var fixture = NativeTestSchema.Prepare(
            """<TextBlock Text="{wx:Loc SaveButton}" />""",
            declarations: $"""wx:LocSource="{locSource}" """,
            extraSource: StringsSource);
        fixture.AssertFailure("TX0243");
    }

    [Theory]
    [InlineData("public class Derived : Strings { public new static int ResourceManager => 1; }")]
    [InlineData("public class Derived : Strings { internal new static int ResourceManager = 1; }")]
    [InlineData("public class Derived : Strings { public new static ResourceManager ResourceManager { private get; set; } = null!; }")]
    [InlineData("public class Derived : Strings { [System.Obsolete(\"Removed\", true)] public new static ResourceManager ResourceManager => null!; }")]
    [InlineData("[System.Obsolete(\"Removed\", true)] public class Derived : Strings { }")]
    [InlineData("public interface Derived { static abstract ResourceManager ResourceManager { get; } static string SaveButton => \"Save\"; }")]
    public void Unusable_manager_reports_tx0243_instead_of_emitting_invalid_CSharp(string declaration)
    {
        var fixture = NativeTestSchema.Prepare(
            """<TextBlock Text="{wx:Loc SaveButton}" />""",
            declarations: """wx:LocSource="local:Derived" """,
            extraSource: StringsSource + "\nnamespace NativePrepareFixture { " + declaration + " }");
        fixture.AssertFailure("TX0243");
    }

    [Fact]
    public void Accessible_inherited_keys_and_managers_keep_the_ResourceManager_contract()
    {
        const string derived = """
            namespace NativePrepareFixture
            {
                public class CustomManager : ResourceManager
                {
                    public new int GetString(string key, CultureInfo culture) => 1;
                }

                public class CustomStrings : Strings
                {
                    public new static CustomManager ResourceManager => new();
                }

                public class Derived : CustomStrings
                {
                    private new static int ResourceManager => 1;
                    private new static int SaveButton => 1;
                }
            }
            """;
        NativeTestSchema.Prepare("""<TextBlock Text="{wx:Loc SaveButton}" />""",
            declarations: """wx:LocSource="local:Derived" """,
            extraSource: StringsSource + "\n" + derived).AssertSuccess(1);
    }

    [Theory]
    [InlineData("""<StackPanel wx:LocSource="local:Strings"><TextBlock Text="Hi" /></StackPanel>""")]
    [InlineData("""<wx:LocSource>local:Strings</wx:LocSource>""")]
    [InlineData("""<TextBlock Text="{wx:Loc}" />""")]
    [InlineData("""<TextBlock Text="{wx:Loc SaveButton, Extra=1}" />""")]
    [InlineData("""<TextBlock Text="{wx:Loc Name=SaveButton}" />""")]
    [InlineData("""<TextBlock Text="{wx:Loc {x:Static local:Strings.SaveButton}}" />""")]
    [InlineData("""<TextBlock Text="{Binding Name, FallbackValue={wx:Loc SaveButton}}" />""")]
    [InlineData("""<TextBlock><TextBlock.Text><wx:Loc Key="SaveButton" /></TextBlock.Text></TextBlock>""")]
    public void Invalid_loc_syntax_and_placement_report_tx0243(string body)
    {
        var fixture = Prepare(body);
        fixture.AssertFailure("TX0243");
    }

    [Fact]
    public void Nested_implicit_loc_reports_tx0243_only_when_implicit_extensions_are_enabled()
    {
        const string body = """<TextBlock Text="{Binding Name, FallbackValue={Loc SaveButton}}" />""";
        var fixture = Prepare(body, implicitExtensions: true);
        fixture.AssertFailure("TX0243");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0243");
        Assert.Contains("nested", diagnostic.Message, StringComparison.Ordinal);

        var explicitOnly = Prepare(body, implicitExtensions: false);
        Assert.DoesNotContain(explicitOnly.Result.Diagnostics, d => d.Id == "TX0243");
    }

    [Fact]
    public void Implicit_loc_matches_explicit_tx_loc_and_respects_opt_in()
    {
        const string explicitBody = """
            <StackPanel>
              <TextBlock Text="{wx:Loc SaveButton}" />
              <Button Content="{wx:Loc CancelButton}" />
            </StackPanel>
            """;
        const string implicitBody = """
            <StackPanel>
              <TextBlock Text="{Loc SaveButton}" />
              <Button Content="{Loc CancelButton}" />
            </StackPanel>
            """;

        var explicitFixture = Prepare(explicitBody);
        var implicitFixture = Prepare(implicitBody, implicitExtensions: true);
        explicitFixture.AssertSuccess(2);
        implicitFixture.AssertSuccess(2);
        Assert.Equal(explicitFixture.Result.PreparedXaml, implicitFixture.Result.PreparedXaml);
        Assert.Equal(explicitFixture.Result.GeneratedSource, implicitFixture.Result.GeneratedSource);

        // Without implicitExtensions, {Loc SaveButton} is not reinterpreted as tx:Loc.
        var baseline = NativeTestSchema.Prepare("""<Button Tag="{Loc SaveButton}" />""", extraSource: StringsSource, implicitExtensions: false);
        var optOut = Prepare("""<Button Tag="{Loc SaveButton}" />""", implicitExtensions: false);
        Assert.Equal(baseline.Result.Diagnostics.ToArray(), optOut.Result.Diagnostics.ToArray());
        Assert.DoesNotContain(optOut.Result.Diagnostics, d => d.Id == "TX0243");
        Assert.Equal(0, optOut.Result.BindingCount);
        Assert.DoesNotContain("__WXSG_Loc_", optOut.Result.GeneratedSource, StringComparison.Ordinal);

        // Discovery recognizes {Loc ...} only when implicitExtensions is enabled.
        const string minimalXaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         x:Class="MyApp.MyView">
              <TextBlock Text="{Loc SaveButton}" />
            </UserControl>
            """;
        Assert.True(new WpfNativeXamlDiscovery(null, implicitExtensions: true)
            .IsAutomaticCandidate(minimalXaml, isApplication: false, out _, out _));
        Assert.False(new WpfNativeXamlDiscovery(null, implicitExtensions: false)
            .IsAutomaticCandidate(minimalXaml, isApplication: false, out _, out _));
    }

    [Fact]
    public void Custom_loc_extension_in_presentation_namespace_wins_with_tx0235_warning()
    {
        const string customLocBody = """
            namespace CustomLoc
            {
                public sealed class LocExtension : System.Windows.Markup.MarkupExtension
                {
                    public LocExtension(string key) { }
                    public override object ProvideValue(System.IServiceProvider provider) => "custom";
                }
            }
            """;
        var stringsIdx = StringsSource.IndexOf("namespace ", StringComparison.Ordinal);
        var extraSource = StringsSource.Substring(0, stringsIdx) +
            """[assembly: System.Windows.Markup.XmlnsDefinition("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "CustomLoc")]""" + "\n" +
            StringsSource.Substring(stringsIdx) + "\n" + customLocBody;
        var fixture = NativeTestSchema.Prepare(
            """<Button Tag="{Loc SaveButton}" Content="{wx:Loc CancelButton}" />""",
            declarations: """wx:LocSource="local:Strings" """,
            extraSource: extraSource,
            implicitExtensions: true);
        fixture.AssertSuccess(1);
        Assert.Contains(fixture.Result.Diagnostics, d => d.Id == "TX0235" && !d.IsError && d.Message.Contains("tx:Loc", StringComparison.Ordinal));
        var button = XDocument.Parse(fixture.Result.PreparedXaml).Descendants(Presentation + "Button").Single();
        var tagValue = (string?)button.Attribute("Tag");
        Assert.NotNull(tagValue);
        Assert.Contains("Loc SaveButton", tagValue, StringComparison.Ordinal);
        Assert.DoesNotContain("__WXSG_Loc_", tagValue, StringComparison.Ordinal);
        Assert.Contains("__WXSG_Loc_", (string?)button.Attribute("Content"), StringComparison.Ordinal);
    }

    [Fact]
    public void Designer_preview_strips_loc_source_and_lowers_loc_to_literal_key_text()
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBlock x:Name="SaveLabel" Text="{wx:Loc SaveButton}" />
              <Button x:Name="CancelBtn" Content="{Loc CancelButton}" ToolTip="{Loc CancelToolTip, Count}" />
            </StackPanel>
            """, implicitExtensions: true);

        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true, implicitProperties: false, implicitExtensions: true)
        {
            CompactPreviewLine = 3
        };
        var preview = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(preview.Success, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.Equal(0, preview.BindingCount);
        Assert.Empty(preview.GeneratedSource);

        var doc = XDocument.Parse(preview.PreparedXaml);
        Assert.Null(doc.Root!.Attribute(TypedXaml + "LocSource"));
        var saveLabel = Assert.Single(doc.Descendants(Presentation + "TextBlock"), e => (string?)e.Attribute(Xaml + "Name") == "SaveLabel");
        var cancelBtn = Assert.Single(doc.Descendants(Presentation + "Button"), e => (string?)e.Attribute(Xaml + "Name") == "CancelBtn");
        Assert.Equal("SaveButton", (string?)saveLabel.Attribute("Text"));
        Assert.Equal("CancelButton", (string?)cancelBtn.Attribute("Content"));
        Assert.Equal("CancelToolTip", (string?)cancelBtn.Attribute("ToolTip"));
    }

    [Fact]
    public void Emits_csharp73_and_csharp9_compatible_code_without_control_instantiation()
    {
        var fixture = Prepare("""
            <StackPanel>
              <TextBlock Text="{wx:Loc SaveButton}" />
              <Button Content="{Loc CancelButton}" />
            </StackPanel>
            """, implicitExtensions: true);
        fixture.AssertSuccess(2);

        Assert.Contains("__WXSG_Loc_", fixture.Result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new global::System.Windows.Controls", fixture.Result.GeneratedSource, StringComparison.Ordinal);

        var references = fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference());

        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        var comp73 = CSharpCompilation.Create(
            "Loc73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse73)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(comp73);
        Assert.DoesNotContain(comp73.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var comp9 = CSharpCompilation.Create(
            "Loc9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithNullableContextOptions(NullableContextOptions.Enable));
        NativeFixture.AssertCompiles(comp9);
        Assert.DoesNotContain(comp9.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Formatted_bindings_use_csharp9_and_the_localization_helper_stays_csharp73_compatible()
    {
        var fixture = Prepare("""<Button Content="{wx:Loc SaveButton, Count}" />""");
        fixture.AssertSuccess(1);
        var token = TestContext.Current.CancellationToken;
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        var generated = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var comp9 = CSharpCompilation.Create("Loc9_" + Guid.NewGuid().ToString("N"),
            fixture.Compilation.SyntaxTrees.Select(tree => CSharpSyntaxTree.ParseText(tree.GetText(token), parse9)).Append(generated),
            fixture.Compilation.References, options.WithNullableContextOptions(NullableContextOptions.Enable));
        NativeFixture.AssertCompiles(comp9);
        Assert.DoesNotContain(comp9.GetDiagnostics(token), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

        // The normal compiled binding host uses C# 9. Exercise the generated
        // lookup and format converter separately, as for parameterized calls.
        var helper = Assert.Single(generated.GetRoot(token).DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>(),
            cls => cls.Identifier.ValueText.StartsWith("__WXSG_Loc_", StringComparison.Ordinal));
        var comp73 = CSharpCompilation.Create("Loc73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(helper.ToString(), new CSharpParseOptions(LanguageVersion.CSharp7_3))],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()), options);
        NativeFixture.AssertCompiles(comp73);
        Assert.DoesNotContain(comp73.GetDiagnostics(token), d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
    }

    private static NativeFixture Prepare(string body, string? dataType = "local:Model",
        bool implicitExtensions = false, bool directBindings = false) =>
        NativeTestSchema.Prepare(body, dataType: dataType, declarations: """wx:LocSource="local:Strings" """,
            extraSource: StringsSource, implicitExtensions: implicitExtensions, directBindings: directBindings);

    private static (Assembly Assembly, UserControl View) LoadLiveView(NativeFixture fixture)
    {
        var compilation = fixture.Compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, cancellationToken: TestContext.Current.CancellationToken));
        using var pe = new MemoryStream();
        var emit = compilation.Emit(pe, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        pe.Position = 0;
        var asm = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(pe);
        var asmName = asm.GetName().Name!;
        var xaml = Regex.Replace(fixture.Result.PreparedXaml, "\\s+x:Class=\"[^\"]+\"", string.Empty);
        xaml = xaml.Replace("clr-namespace:NativePrepareFixture\"", $"clr-namespace:NativePrepareFixture;assembly={asmName}\"");
        using var sr = new StringReader(xaml);
        using var xr = XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (asm, (UserControl)XamlReader.Load(xamlReader));
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
            finally
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
