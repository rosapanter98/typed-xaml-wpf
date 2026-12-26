using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeFormDirtyTests
{
    private const string VmSource = """
        namespace NativePrepareFixture
        {
            public sealed class FormDirtyVm : System.ComponentModel.INotifyPropertyChanged
            {
                private bool isDirty;
                private bool innerDirty;
                private string name = "Alice";
                private string note = "Initial";
                private bool isActive = true;
                private bool choiceA = true;
                private bool choiceB;
                private string priority = "Normal";
                private double volume = 50.0;
                private System.DateTime? dueDate = new System.DateTime(2026, 5, 10);
                private int count = 1;
                private bool? nullableFlag;

                public bool IsDirty
                {
                    get => isDirty;
                    set { if (isDirty == value) return; isDirty = value; OnPropertyChanged(nameof(IsDirty)); }
                }

                public bool InnerDirty
                {
                    get => innerDirty;
                    set { if (innerDirty == value) return; innerDirty = value; OnPropertyChanged(nameof(InnerDirty)); }
                }

                public bool ReadOnlyDirty => isDirty;

                public string Name
                {
                    get => name;
                    set { if (name == value) return; name = value; OnPropertyChanged(nameof(Name)); }
                }

                public string Note
                {
                    get => note;
                    set { if (note == value) return; note = value; OnPropertyChanged(nameof(Note)); }
                }

                public bool IsActive
                {
                    get => isActive;
                    set { if (isActive == value) return; isActive = value; OnPropertyChanged(nameof(IsActive)); }
                }

                public bool ChoiceA
                {
                    get => choiceA;
                    set { if (choiceA == value) return; choiceA = value; OnPropertyChanged(nameof(ChoiceA)); }
                }

                public bool ChoiceB
                {
                    get => choiceB;
                    set { if (choiceB == value) return; choiceB = value; OnPropertyChanged(nameof(ChoiceB)); }
                }

                public string Priority
                {
                    get => priority;
                    set { if (priority == value) return; priority = value; OnPropertyChanged(nameof(Priority)); }
                }

                public string[] Priorities { get; } = new[] { "Low", "Normal", "High" };

                public double Volume
                {
                    get => volume;
                    set { if (volume == value) return; volume = value; OnPropertyChanged(nameof(Volume)); }
                }

                public System.DateTime? DueDate
                {
                    get => dueDate;
                    set { if (dueDate == value) return; dueDate = value; OnPropertyChanged(nameof(DueDate)); }
                }

                public int Count
                {
                    get => count;
                    set { if (count == value) return; count = value; OnPropertyChanged(nameof(Count)); }
                }

                public bool? NullableFlag
                {
                    get => nullableFlag;
                    set { if (nullableFlag == value) return; nullableFlag = value; OnPropertyChanged(nameof(NullableFlag)); }
                }

                public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

                private void OnPropertyChanged(string propertyName) =>
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
            }
        }
        """;

    [Fact]
    public void Editing_supported_controls_flips_is_dirty_and_reverting_clears_it()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{Bind Name}" />
              <CheckBox x:Name="ActiveBox" IsChecked="{Bind IsActive}" />
              <RadioButton x:Name="OptA" GroupName="G" IsChecked="{Bind ChoiceA}" />
              <RadioButton x:Name="OptB" GroupName="G" IsChecked="{Bind ChoiceB}" />
              <ComboBox x:Name="PriorityBox" ItemsSource="{Bind Priorities}" SelectedItem="{Bind Priority}" />
              <DatePicker x:Name="DueDatePicker" SelectedDate="{Bind DueDate}" />
              <Slider x:Name="VolumeSlider" Minimum="0" Maximum="100" Value="{Bind Volume}" />
              <PasswordBox x:Name="SecretBox" />
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource, implicitExtensions: true);
        fixture.AssertSuccess(9);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var nameBox = (TextBox)view.FindName("NameBox");
            var activeBox = (CheckBox)view.FindName("ActiveBox");
            var optA = (RadioButton)view.FindName("OptA");
            var optB = (RadioButton)view.FindName("OptB");
            var priorityBox = (ComboBox)view.FindName("PriorityBox");
            var dueDatePicker = (DatePicker)view.FindName("DueDatePicker");
            var volumeSlider = (Slider)view.FindName("VolumeSlider");
            var secretBox = (PasswordBox)view.FindName("SecretBox");

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);

            // TextBox edit and revert
            nameBox.Text = "Bob";
            Assert.True((bool)vm.IsDirty);
            nameBox.Text = "Alice";
            Assert.False((bool)vm.IsDirty);

            // CheckBox edit and revert
            activeBox.IsChecked = false;
            Assert.True((bool)vm.IsDirty);
            activeBox.IsChecked = true;
            Assert.False((bool)vm.IsDirty);

            // RadioButton edit and revert
            optB.IsChecked = true;
            Assert.True((bool)vm.IsDirty);
            optA.IsChecked = true;
            Assert.False((bool)vm.IsDirty);

            // ComboBox edit and revert
            priorityBox.SelectedItem = "High";
            Assert.True((bool)vm.IsDirty);
            priorityBox.SelectedItem = "Normal";
            Assert.False((bool)vm.IsDirty);

            // DatePicker edit and revert
            dueDatePicker.SelectedDate = new DateTime(2026, 6, 15);
            Assert.True((bool)vm.IsDirty);
            dueDatePicker.SelectedDate = new DateTime(2026, 5, 10);
            Assert.False((bool)vm.IsDirty);

            // Slider edit and revert
            volumeSlider.Value = 80.0;
            Assert.True((bool)vm.IsDirty);
            volumeSlider.Value = 50.0;
            Assert.False((bool)vm.IsDirty);

            // PasswordBox edit and revert
            secretBox.Password = "s3cr3t";
            Assert.True((bool)vm.IsDirty);
            secretBox.Password = "";
            Assert.False((bool)vm.IsDirty);

            // Multiple edits: reverting only one keeps IsDirty true until all are reverted
            nameBox.Text = "Bob";
            volumeSlider.Value = 75.0;
            Assert.True((bool)vm.IsDirty);
            nameBox.Text = "Alice";
            Assert.True((bool)vm.IsDirty);
            volumeSlider.Value = 50.0;
            Assert.False((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Setting_is_dirty_false_from_viewmodel_resets_snapshot_baseline()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name}" />
              <CheckBox x:Name="ActiveBox" IsChecked="{wx:Bind IsActive}" />
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var nameBox = (TextBox)view.FindName("NameBox");
            var activeBox = (CheckBox)view.FindName("ActiveBox");

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);

            nameBox.Text = "SavedName";
            activeBox.IsChecked = false;
            Assert.True((bool)vm.IsDirty);

            // Simulate Save: ViewModel resets IsDirty = false -> new baseline is ("SavedName", false)
            vm.IsDirty = false;
            Assert.False((bool)vm.IsDirty);

            // Changing back to the old pre-save value must now be considered dirty
            nameBox.Text = "Alice";
            Assert.True((bool)vm.IsDirty);

            // Returning to the saved value clears IsDirty again
            nameBox.Text = "SavedName";
            Assert.False((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Switching_data_context_resets_snapshot_and_keeps_new_entity_clean()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name}" />
              <Slider x:Name="VolumeSlider" Minimum="0" Maximum="100" Value="{wx:Bind Volume}" />
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm1 = CreateVm(asm);
            vm1.Name = "Alice";
            vm1.Volume = 25.0;
            view.DataContext = vm1;
            FlushDispatcher();

            var editor = (StackPanel)view.FindName("Editor");
            var nameBox = (TextBox)view.FindName("NameBox");
            var volumeSlider = (Slider)view.FindName("VolumeSlider");

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm1.IsDirty);

            nameBox.Text = "EditedAlice";
            Assert.True((bool)vm1.IsDirty);

            // Switch DataContext to a brand new entity
            dynamic vm2 = CreateVm(asm);
            vm2.Name = "Charlie";
            vm2.Volume = 70.0;
            view.DataContext = vm2;
            FlushDispatcher();

            Assert.Equal("Charlie", nameBox.Text);
            Assert.Equal(70.0, volumeSlider.Value);
            Assert.False((bool)vm2.IsDirty);

            // Editing to vm1's value must mark vm2 dirty
            nameBox.Text = "Alice";
            Assert.True((bool)vm2.IsDirty);

            // Reverting to vm2's baseline clears vm2.IsDirty
            nameBox.Text = "Charlie";
            Assert.False((bool)vm2.IsDirty);
        });
    }

    [Fact]
    public void Nested_form_is_dirty_containers_are_tracked_independently()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Outer" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="OuterName" Text="{wx:Bind Name}" />
              <Border x:Name="Inner" wx:Form.IsDirty="{wx:Bind InnerDirty}">
                <TextBox x:Name="InnerNote" Text="{wx:Bind Note}" />
              </Border>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(4);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();

            var outer = (StackPanel)view.FindName("Outer");
            var inner = (Border)view.FindName("Inner");
            var outerName = (TextBox)view.FindName("OuterName");
            var innerNote = (TextBox)view.FindName("InnerNote");

            outer.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            inner.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);
            Assert.False((bool)vm.InnerDirty);

            innerNote.Text = "ModifiedNote";
            Assert.True((bool)vm.InnerDirty);
            Assert.False((bool)vm.IsDirty);

            outerName.Text = "ModifiedName";
            Assert.True((bool)vm.IsDirty);
            Assert.True((bool)vm.InnerDirty);

            outerName.Text = "Alice";
            Assert.False((bool)vm.IsDirty);
            Assert.True((bool)vm.InnerDirty);
        });
    }

    [Fact]
    public void Unloaded_detaches_handlers_and_reloading_reattaches_cleanly()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name}" />
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(2);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();

            var editor = (StackPanel)view.FindName("Editor");
            var nameBox = (TextBox)view.FindName("NameBox");

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));

            // While unloaded, edits must not fire detached handlers
            nameBox.Text = "WhileUnloaded";
            Assert.False((bool)vm.IsDirty);

            // Re-loading preserves the original baseline across tab switches and reconciles dirty state
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True((bool)vm.IsDirty);

            // Reverting back to the preserved baseline clears dirty
            nameBox.Text = "Alice";
            Assert.False((bool)vm.IsDirty);

            nameBox.Text = "AfterReload";
            Assert.True((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Non_input_range_and_tab_controls_do_not_trigger_dirty()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <ProgressBar x:Name="Progress" Minimum="0" Maximum="100" Value="10" />
              <TabControl x:Name="Tabs">
                <TabItem Header="General">
                  <TextBox x:Name="TabText" Text="{wx:Bind Name}" />
                </TabItem>
                <TabItem Header="Extra">
                  <TextBox x:Name="ExtraText" Text="{wx:Bind Note}" />
                </TabItem>
              </TabControl>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(3);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();

            var editor = (StackPanel)view.FindName("Editor");
            var progress = (ProgressBar)view.FindName("Progress");
            var tabs = (TabControl)view.FindName("Tabs");
            var extraText = (TextBox)view.FindName("ExtraText");

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);

            progress.Value = 80;
            tabs.SelectedIndex = 1;
            Assert.False((bool)vm.IsDirty);

            // Editing a TextBox inside the second TabItem DOES mark dirty
            extraText.Text = "EditedInTab";
            Assert.True((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Live_window_with_realized_templates_ignores_chrome_and_supports_deferred_data_context()
    {
        var fixture = NativeTestSchema.Prepare("""
            <ScrollViewer x:Name="Editor" wx:Form.IsDirty="{Bind IsDirty}">
              <StackPanel>
                <Expander x:Name="Details" Header="Details" IsExpanded="True">
                  <TextBox x:Name="NameBox" Text="{Bind Name}" />
                </Expander>
                <ListBox x:Name="PriorityList" ItemsSource="{Bind Priorities}" SelectedItem="{Bind Priority}" />
                <ComboBox x:Name="PriorityCombo" ItemsSource="{Bind Priorities}" SelectedItem="{Bind Priority}" />
                <DatePicker x:Name="DueDatePicker" SelectedDate="{Bind DueDate}" />
              </StackPanel>
            </ScrollViewer>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource, implicitExtensions: true, directBindings: true);
        fixture.AssertSuccess(7);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            var window = new Window
            {
                Content = view,
                Width = 400,
                Height = 300,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                // Show window BEFORE setting DataContext (deferred attach on an already-loaded form)
                window.Show();
                FlushDispatcher();

                dynamic vm = CreateVm(asm);
                view.DataContext = vm;
                FlushDispatcher();

                var details = (Expander)view.FindName("Details");
                var nameBox = (TextBox)view.FindName("NameBox");
                var priorityList = (ListBox)view.FindName("PriorityList");
                var editor = (ScrollViewer)view.FindName("Editor");

                Assert.False((bool)vm.IsDirty);

                // Toggling Expander header ToggleButton and scrolling ScrollViewer must NOT mark form dirty
                details.IsExpanded = false;
                details.IsExpanded = true;
                editor.ScrollToVerticalOffset(10);
                FlushDispatcher();
                Assert.False((bool)vm.IsDirty);

                // Changing ListBox selection marks dirty; reverting clears it
                priorityList.SelectedItem = "High";
                Assert.True((bool)vm.IsDirty);
                priorityList.SelectedItem = "Normal";
                Assert.False((bool)vm.IsDirty);

                // Editing TextBox inside Expander marks dirty; Save reset captures new baseline
                nameBox.Text = "Updated";
                Assert.True((bool)vm.IsDirty);
                vm.IsDirty = false;
                Assert.False((bool)vm.IsDirty);
                nameBox.Text = "Alice";
                Assert.True((bool)vm.IsDirty);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("StackPanel")]
    [InlineData("Grid")]
    [InlineData("DockPanel")]
    [InlineData("WrapPanel")]
    [InlineData("Border")]
    [InlineData("GroupBox")]
    [InlineData("ScrollViewer")]
    public void Supported_form_containers_force_two_way_even_under_one_way_scope(string container)
    {
        var fixture = NativeTestSchema.Prepare(
            $"<{container} wx:Form.IsDirty=\"{{wx:Bind IsDirty}}\"><TextBox Text=\"{{wx:Bind Name}}\" /></{container}>",
            dataType: "local:FormDirtyVm",
            declarations: "wx:Scope.DefaultBindMode=\"OneWay\" ",
            extraSource: VmSource);
        fixture.AssertSuccess(2);
        var host = XDocument.Parse(fixture.Result.PreparedXaml).Descendants().Single(x => x.Name.LocalName == container);
        Assert.Contains(host.Attributes(), a => a.Name.LocalName.EndsWith(".IsDirty", StringComparison.Ordinal)
            && a.Name.NamespaceName == "clr-namespace:NativePrepareFixture");
        Assert.Contains("BindingMode.TwoWay", fixture.Result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void User_control_root_container_is_supported()
    {
        var fixture = NativeTestSchema.Prepare(
            "<StackPanel><TextBox Text=\"{wx:Bind Name}\" /></StackPanel>",
            dataType: "local:FormDirtyVm",
            declarations: "wx:Form.IsDirty=\"{wx:Bind IsDirty}\" ",
            extraSource: VmSource);
        fixture.AssertSuccess(2);
    }

    [Theory]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind Name}' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind Count}' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind NullableFlag}' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind ReadOnlyDirty}' />", "TX0215")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind MissingProp}' />", "TX0215")]
    [InlineData("<StackPanel wx:Form.IsDirty='True' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='False' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{Binding IsDirty}' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind IsDirty, Mode=OneWay}' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind IsDirty, Mode=OneTime}' />", "TX0218")]
    [InlineData("<StackPanel wx:Form.IsDirty='{wx:Bind IsDirty, Mode=OneWayToSource}' />", "TX0218")]
    [InlineData("<TextBox wx:Form.IsDirty='{wx:Bind IsDirty}' />", "TX0218")]
    [InlineData("<Button wx:Form.IsDirty='{wx:Bind IsDirty}' />", "TX0218")]
    [InlineData("<CheckBox wx:Form.IsDirty='{wx:Bind IsDirty}' />", "TX0218")]
    public void Invalid_form_is_dirty_declarations_fail_at_compile_time(string body, string expectedDiagnostic)
    {
        var fixture = NativeTestSchema.Prepare(body, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertFailure(expectedDiagnostic);
    }

    [Fact]
    public void Designer_preview_strips_form_is_dirty_cleanly()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel wx:Form.IsDirty="{wx:Bind IsDirty}">
              <Grid wx:Grid.Rows="Auto"><TextBox /></Grid>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        var compiler = new WpfNativeBindingCompiler(useBatchedValidation: true) { CompactPreviewLine = 3 };
        var preview = compiler.Prepare(fixture.Input, fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken);
        Assert.True(preview.Success, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.Equal(0, preview.BindingCount);
        var panel = XDocument.Parse(preview.PreparedXaml).Descendants().Single(x => x.Name.LocalName == "StackPanel");
        Assert.DoesNotContain(panel.Attributes(), a => a.Name.LocalName.Contains("IsDirty", StringComparison.Ordinal));
    }

    [Fact]
    public void Form_is_dirty_emits_csharp73_and_csharp9_compatible_code_without_control_instantiation()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel wx:Form.IsDirty="{Bind IsDirty}">
              <TextBox Text="{Bind Name}" />
              <CheckBox IsChecked="{Bind IsActive}" />
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource, implicitExtensions: true);
        fixture.AssertSuccess(3);

        var parse9 = new CSharpParseOptions(LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "FormDirty9_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

        var controlsTree = CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var controlsDecl = controlsTree.GetRoot().DescendantNodes()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>()
            .Single(c => c.Identifier.ValueText.StartsWith("__WXSG_Controls_", StringComparison.Ordinal));
        var controlsClass = "namespace NativePrepareFixture\n{\n" + controlsDecl.ToFullString() + "\n}\n";
        var parse73 = new CSharpParseOptions(LanguageVersion.CSharp7_3);
        NativeFixture.AssertCompiles(CSharpCompilation.Create(
            "FormDirty73_" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(controlsClass, parse73)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
    }

    private static dynamic CreateVm(Assembly asm) =>
        Activator.CreateInstance(asm.GetType("NativePrepareFixture.FormDirtyVm", true)!)!;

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
        using var xr = System.Xml.XmlReader.Create(sr);
        var schema = XamlReader.GetWpfSchemaContext();
        using var xamlReader = new System.Xaml.XamlXmlReader(xr, schema, new System.Xaml.XamlXmlReaderSettings { LocalAssembly = asm });
        return (asm, (UserControl)XamlReader.Load(xamlReader));
    }

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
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
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
