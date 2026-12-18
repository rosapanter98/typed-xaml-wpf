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
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeSnapshotReadContractTests
{
    private const string Models = """
        namespace NativePrepareFixture {
          public sealed record NoticeSnapshot(string? Title);
          public sealed class MutableNotice { public string? Title { get; set; } }
          public sealed class SnapshotRoot : System.ComponentModel.INotifyPropertyChanged {
            private NoticeSnapshot? notice;
            private MutableNotice? mutable;
            public NoticeSnapshot? Notice {
              get => notice;
              set { notice = value; PropertyChanged?.Invoke(this, new(nameof(Notice))); }
            }
            public MutableNotice? Mutable {
              get => mutable;
              set { mutable = value; PropertyChanged?.Invoke(this, new(nameof(Mutable))); }
            }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
          }
        }
        """;

    [Theory]
    [InlineData("")]
    [InlineData(", Mode=OneWay")]
    public void Reactive_compiled_reads_reject_a_nonnotifying_snapshot_receiver(string mode)
    {
        var fixture = Prepare("{wx:Bind Notice.Title" + mode + "}");
        AssertReceiverFailure(fixture);
    }

    [Fact]
    public void OneTime_keeps_the_first_snapshot_until_the_DataContext_root_changes()
    {
        var (assembly, factory) = Factory(Prepare("{wx:Bind Notice.Title, Mode=OneTime}"));
        var binding = Assert.IsType<Binding>(factory);
        Assert.Equal(BindingMode.OneTime, binding.Mode);
        Assert.Equal("(0).(1)", binding.Path.Path);
        var properties = binding.Path.PathParameters.Cast<PropertyDescriptor>().ToArray();
        Assert.Equal(new[] { "Notice", "Title" }, properties.Select(property => property.Name));
        Assert.Equal(assembly.GetType("NativePrepareFixture.NoticeSnapshot"), properties[1].ComponentType);
        Assert.All(properties, property => Assert.True(property.IsReadOnly));
        var first = Root(assembly, "first");
        var replacement = Root(assembly, "replacement");
        InSta(() => WithTarget(binding, first, target =>
        {
            Assert.Equal("first", target.Tag);
            Set(first, "Notice", Notice(assembly, "new snapshot")); Pump();
            Assert.Equal("first", target.Tag);
            target.DataContext = replacement; Pump();
            Assert.Equal("replacement", target.Tag);
            Set(first, "Notice", Notice(assembly, "retired")); Pump();
            Assert.Equal("replacement", target.Tag);
            Set(replacement, "Notice", Notice(assembly, null)); Pump();
            Assert.Equal("replacement", target.Tag);
            target.DataContext = first; Pump();
            Assert.Equal("retired", target.Tag);
        }));
    }

    [Theory]
    [InlineData("{wx:Expression Notice.Title}")]
    [InlineData("{Notice.Title}")]
    public void Explicit_and_bare_expressions_observe_snapshot_replacement_and_keep_null_values(string expression)
    {
        var (assembly, factory) = Factory(Prepare(expression));
        var binding = Assert.IsType<MultiBinding>(factory);
        var observed = binding.Bindings.OfType<Binding>().SelectMany(item => item.Path?.PathParameters.Cast<object>().OfType<PropertyDescriptor>() ?? []).ToArray();
        Assert.Contains(observed, property => property.Name == "Notice");
        Assert.Contains(observed, property => property.Name == "Title" && property.ComponentType == assembly.GetType("NativePrepareFixture.NoticeSnapshot"));
        var first = Root(assembly, "first");
        var replacement = Root(assembly, "replacement");
        Assert.Same(DependencyProperty.UnsetValue, binding.Converter.Convert([null!], typeof(object), null!, CultureInfo.InvariantCulture));
        Assert.Same(DependencyProperty.UnsetValue, binding.Converter.Convert([new object()], typeof(object), null!, CultureInfo.InvariantCulture));
        InSta(() => WithTarget(binding, first, target =>
        {
            Assert.Equal("first", target.Tag);
            Set(first, "Notice", Notice(assembly, "updated")); Pump();
            Assert.Equal("updated", target.Tag);
            Set(first, "Notice", Notice(assembly, null)); Pump();
            Assert.Null(target.Tag);
            Set(first, "Notice", null); Pump();
            Assert.Null(target.Tag);
            Set(first, "Notice", Notice(assembly, "recovered")); Pump();
            Assert.Equal("recovered", target.Tag);
            target.DataContext = replacement; Pump();
            Set(first, "Notice", Notice(assembly, "retired")); Pump();
            Assert.Equal("replacement", target.Tag);
            target.DataContext = null; Pump(); Assert.Null(target.Tag);
            target.DataContext = new object(); Pump(); Assert.Null(target.Tag);
            target.DataContext = first; Pump(); Assert.Equal("retired", target.Tag);
        }));
    }

    [Fact]
    public void A_mutable_poco_leaf_needs_parent_replacement_to_refresh_an_expression()
    {
        AssertReceiverFailure(Prepare("{wx:Bind Mutable.Title, Mode=OneWay}"));
        var (assembly, factory) = Factory(Prepare("{wx:Expression Mutable.Title}"));
        var root = Root(assembly, "snapshot");
        var leaf = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.MutableNotice", true)!)!;
        Set(leaf, "Title", "first"); Set(root, "Mutable", leaf);
        InSta(() => WithTarget(factory, root, target =>
        {
            Assert.Equal("first", target.Tag);
            Set(leaf, "Title", "silent mutation"); Pump();
            Assert.Equal("first", target.Tag);
            var next = Activator.CreateInstance(leaf.GetType())!;
            Set(next, "Title", "replacement"); Set(root, "Mutable", next); Pump();
            Assert.Equal("replacement", target.Tag);
            Set(leaf, "Title", "retired mutation"); Pump();
            Assert.Equal("replacement", target.Tag);
        }));
    }

    [Fact]
    public void String_targets_distinguish_OneTime_null_options_from_direct_and_nullsafe_expressions()
    {
        var syntaxes = new[]
        {
            "{wx:Bind Notice.Title, Mode=OneTime, TargetNullValue='null leaf', FallbackValue=unavailable}",
            "{wx:Expression Notice.Title, FallbackValue=unavailable}",
            "{wx:Expression Notice?.Title, FallbackValue=unavailable}",
            "{wx:Expression Notice?.Title, FallbackValue=unavailable, TargetNullValue='null leaf'}"
        };
        var factories = syntaxes.Select(syntax => Factory(NativeTestSchema.Prepare("<TextBlock Text=\"" + syntax + "\" />",
            dataType: "local:SnapshotRoot", extraSource: Models))).ToArray();
        var oneTime = Assert.IsType<Binding>(factories[0].Binding);
        Assert.Equal("null leaf", oneTime.TargetNullValue); Assert.Equal("unavailable", oneTime.FallbackValue);
        Assert.All(factories.Skip(1), factory => Assert.Equal("unavailable", Assert.IsType<MultiBinding>(factory.Binding).FallbackValue));
        InSta(() =>
        {
            var targets = factories.Select(factory => new TextBlock { DataContext = Root(factory.Assembly, null) }).ToArray();
            try
            {
                for (var index = 0; index < targets.Length; index++)
                    BindingOperations.SetBinding(targets[index], TextBlock.TextProperty, factories[index].Binding);
                Pump();
                Assert.Equal(new[] { "null leaf", "", "", "null leaf" }, targets.Select(target => target.Text));
                for (var index = 0; index < targets.Length; index++)
                {
                    var missing = Root(factories[index].Assembly, "unused"); Set(missing, "Notice", null);
                    targets[index].DataContext = missing;
                }
                Pump();
                Assert.Equal(new[] { "unavailable", "unavailable", "", "null leaf" }, targets.Select(target => target.Text));
                for (var index = 0; index < targets.Length; index++) targets[index].DataContext = null;
                Pump();
                Assert.All(targets, target => Assert.Equal("unavailable", target.Text));
                for (var index = 0; index < targets.Length; index++) targets[index].DataContext = Root(factories[index].Assembly, "restored");
                Pump();
                Assert.All(targets, target => Assert.Equal("restored", target.Text));
            }
            finally
            {
                foreach (var target in targets)
                {
                    BindingOperations.ClearBinding(target, TextBlock.TextProperty); target.DataContext = null;
                    Assert.False(target.IsLoaded); Assert.Null(PresentationSource.FromVisual(target));
                }
                Pump(); Assert.Null(Application.Current);
            }
        });
    }

    private static NativeFixture Prepare(string expression)
        => NativeTestSchema.Prepare("<Border Tag=\"" + expression + "\" />", dataType: "local:SnapshotRoot", extraSource: Models);

    private static void AssertReceiverFailure(NativeFixture fixture)
    {
        fixture.AssertFailure("TX0215");
        var error = Assert.Single(fixture.Result.Diagnostics.Where(diagnostic => diagnostic.IsError));
        Assert.Contains("INotifyPropertyChanged", error.Message, StringComparison.Ordinal);
        var owner = (IXmlLineInfo)XDocument.Parse(fixture.Input.Text, LoadOptions.SetLineInfo).Descendants().Single(node => node.Name.LocalName == "Border").Attribute("Tag")!;
        Assert.Equal(fixture.Input.FilePath, error.FilePath);
        Assert.Equal(owner.LineNumber, error.Line); Assert.Equal(owner.LinePosition, error.Column);
    }

    private static (Assembly Assembly, BindingBase Binding) Factory(NativeFixture fixture)
    {
        fixture.AssertSuccess(1);
        using var image = new MemoryStream();
        var emitted = fixture.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)).Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var assembly = Assembly.Load(image.ToArray());
        var method = assembly.GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Single(method => method.Name.StartsWith("__WXSG_CreateNativeBinding_", StringComparison.Ordinal));
        return (assembly, Assert.IsAssignableFrom<BindingBase>(method.Invoke(null, [0])));
    }

    private static object Root(Assembly assembly, string? title)
    {
        var root = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.SnapshotRoot", true)!)!;
        Set(root, "Notice", Notice(assembly, title)); return root;
    }
    private static object Notice(Assembly assembly, string? title)
        => Activator.CreateInstance(assembly.GetType("NativePrepareFixture.NoticeSnapshot", true)!, [title])!;
    private static void Set(object model, string property, object? value) => model.GetType().GetProperty(property)!.SetValue(model, value);
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void WithTarget(BindingBase binding, object root, Action<Border> exercise)
    {
        var target = new Border { DataContext = root };
        try
        {
            BindingOperations.SetBinding(target, FrameworkElement.TagProperty, binding); Pump();
            exercise(target);
        }
        finally
        {
            BindingOperations.ClearBinding(target, FrameworkElement.TagProperty); target.DataContext = null; Pump();
            Assert.Null(target.Tag); Assert.Null(Application.Current); Assert.False(target.IsLoaded);
            Assert.Null(PresentationSource.FromVisual(target));
        }
    }

    private static void InSta(Action exercise)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { exercise(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.IsBackground = true; thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Detached WPF snapshot read did not complete within 20 seconds.");
        failure?.Throw();
    }
}
