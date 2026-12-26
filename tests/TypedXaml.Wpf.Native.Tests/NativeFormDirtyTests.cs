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
using System.Windows.Data;
using System.Windows.Interop;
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
    public void Password_edits_and_reverts_compare_the_complete_value_without_reading_plaintext_strings()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name}" />
              <PasswordBox x:Name="SecretBox" />
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(2);
        Assert.DoesNotMatch(@"\.\s*Password\b", fixture.Result.GeneratedSource);

        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var nameBox = (TextBox)view.FindName("NameBox");
            var secretBox = (PasswordBox)view.FindName("SecretBox");
            secretBox.Password = "a\0b";
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);

            secretBox.Password = "a\0c";
            Assert.True((bool)vm.IsDirty);
            secretBox.Password = "a\0b";
            Assert.False((bool)vm.IsDirty);

            // Changing a second input while the first is dirty must still count.
            nameBox.Text = "Bob";
            secretBox.Password = "xyz";
            nameBox.Text = "Alice";
            Assert.True((bool)vm.IsDirty);
            vm.IsDirty = false;
            secretBox.Clear();
            Assert.True((bool)vm.IsDirty);
            secretBox.Password = "xyz";
            Assert.False((bool)vm.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            secretBox.Password = "xYz";
            Assert.False((bool)vm.IsDirty);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True((bool)vm.IsDirty);
            secretBox.Password = "xyz";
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
    public void Replacing_a_dirty_model_while_hidden_has_the_same_baseline_as_a_visible_switch()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name}"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic initial = CreateVm(asm);
            initial.IsDirty = true;
            view.DataContext = initial;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var name = (TextBox)view.FindName("NameBox");
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True((bool)initial.IsDirty);

            dynamic visible = CreateVm(asm);
            visible.Name = "Visible";
            visible.IsDirty = true;
            view.DataContext = visible;
            FlushDispatcher();
            Assert.False((bool)visible.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            dynamic hidden = CreateVm(asm);
            hidden.Name = "Hidden";
            hidden.IsDirty = true;
            view.DataContext = hidden;
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            FlushDispatcher();
            Assert.Equal("Hidden", name.Text);
            Assert.Equal((bool)visible.IsDirty, (bool)hidden.IsDirty);
            name.SetCurrentValue(TextBox.TextProperty, "Visible");
            Assert.True((bool)hidden.IsDirty);
            name.SetCurrentValue(TextBox.TextProperty, "Hidden");
            Assert.False((bool)hidden.IsDirty);

            // The pending context reset must also survive an immediate tab switch.
            dynamic interrupted = CreateVm(asm);
            interrupted.Name = "Interrupted";
            interrupted.IsDirty = true;
            view.DataContext = interrupted;
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal("Interrupted", name.Text);
            Assert.False((bool)interrupted.IsDirty);

            // Reparenting a tab may temporarily remove its inherited data context.
            name.SetCurrentValue(TextBox.TextProperty, "Unsaved");
            Assert.True((bool)interrupted.IsDirty);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.DataContext = null;
            FlushDispatcher();
            view.DataContext = interrupted;
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True((bool)interrupted.IsDirty);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hidden_form_restores_the_original_baseline_only_when_the_same_model_returns(bool replace)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(2);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic original = CreateVm(asm);
            view.DataContext = original;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var name = (TextBox)view.FindName("NameBox");
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal("Alice", name.Text);
            name.SetCurrentValue(TextBox.TextProperty, "Bob");
            Assert.Equal("Bob", (string)original.Name);
            Assert.True((bool)original.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.DataContext = null;
            FlushDispatcher();
            dynamic current = replace ? CreateVm(asm) : original;
            if (replace)
            {
                current.Name = "Dana";
                current.IsDirty = true;
            }
            view.DataContext = current;
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            FlushDispatcher();
            Assert.Equal(replace ? "Dana" : "Bob", name.Text);
            Assert.Equal(!replace, (bool)current.IsDirty);

            // Returning to the unsaved value is still an edit. Only the saved
            // baseline of the active model can clear the flag.
            name.SetCurrentValue(TextBox.TextProperty, "Carol");
            Assert.True((bool)current.IsDirty);
            name.SetCurrentValue(TextBox.TextProperty, "Bob");
            Assert.True((bool)current.IsDirty);
            name.SetCurrentValue(TextBox.TextProperty, replace ? "Dana" : "Alice");
            Assert.False((bool)current.IsDirty);
            if (replace)
            {
                Assert.Equal("Bob", (string)original.Name);
                Assert.True((bool)original.IsDirty);
            }

            // A save can finish while the editor has no inherited context.
            name.SetCurrentValue(TextBox.TextProperty, "Saved");
            Assert.True((bool)current.IsDirty);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.DataContext = null;
            FlushDispatcher();
            current.IsDirty = false;
            view.DataContext = current;
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)current.IsDirty);
            name.SetCurrentValue(TextBox.TextProperty, "Alice");
            Assert.True((bool)current.IsDirty);
            name.SetCurrentValue(TextBox.TextProperty, "Saved");
            Assert.False((bool)current.IsDirty);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hidden_form_rechecks_password_and_multiple_selection_changes_on_reconnect(bool editPassword)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <CheckBox x:Name="Flag"/>
              <PasswordBox x:Name="Secret"/>
              <ListBox x:Name="Choices" SelectionMode="Multiple"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var flag = (CheckBox)view.FindName("Flag");
            var secret = (PasswordBox)view.FindName("Secret");
            var choices = (ListBox)view.FindName("Choices");
            choices.ItemsSource = new[] { "Low", "Normal", "High" };
            choices.SelectedItems.Add("Low");
            choices.SelectedItems.Add("Normal");
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            flag.IsChecked = true;
            Assert.True((bool)vm.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            view.DataContext = null;
            FlushDispatcher();
            if (editPassword) secret.Password = "Changed";
            else choices.SelectedItems.Add("High");
            view.DataContext = vm;
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            FlushDispatcher();

            // Reverting the visible edit must leave the disconnected edit unsaved.
            flag.IsChecked = false;
            Assert.True((bool)vm.IsDirty);
            if (editPassword) secret.Clear();
            else choices.SelectedItems.Remove("High");
            Assert.False((bool)vm.IsDirty);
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

            var late = new TextBox();
            late.SetBinding(TextBox.TextProperty, new Binding("Note") { Mode = BindingMode.OneWay });
            inner.Child = late;
            FlushDispatcher();
            Assert.Equal((string)vm.Note, late.Text);
            Assert.False((bool)vm.InnerDirty);
            late.SetCurrentValue(TextBox.TextProperty, "Inner edit");
            Assert.True((bool)vm.InnerDirty);
            Assert.False((bool)vm.IsDirty);

            inner.Child = null;
            outer.Children.Add(late);
            FlushDispatcher();
            Assert.False((bool)vm.InnerDirty);
            Assert.False((bool)vm.IsDirty);
            late.SetCurrentValue(TextBox.TextProperty, "Outer edit");
            Assert.True((bool)vm.IsDirty);
            Assert.False((bool)vm.InnerDirty);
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
    public void Save_while_unloaded_accepts_the_saved_values_but_not_later_edits()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="{wx:Bind Name}" />
              <PasswordBox x:Name="SecretBox" />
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
            var secretBox = (PasswordBox)view.FindName("SecretBox");
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            nameBox.Text = "Saved";
            secretBox.Password = "abc";
            Assert.True((bool)vm.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            vm.IsDirty = false;
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);

            secretBox.Password = "def";
            Assert.True((bool)vm.IsDirty);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            vm.IsDirty = false;
            nameBox.Text = "After save";
            Assert.False((bool)vm.IsDirty);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True((bool)vm.IsDirty);
            nameBox.Text = "Saved";
            Assert.False((bool)vm.IsDirty);
            secretBox.Password = "abc";
            Assert.True((bool)vm.IsDirty);
            secretBox.Password = "def";
            Assert.False((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Added_and_removed_fields_update_dirty_state_validation_and_the_save_guard()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel>
              <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
                <TextBox x:Name="NameBox" Text="Original"/>
                <Border x:Name="Slot"/>
              </StackPanel>
              <ItemsControl x:Name="Summary" wx:Form.ValidationSummary="Editor"/>
              <Button x:Name="Save" IsEnabled="{wx:Not HasError(Editor)}"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        Assert.True(fixture.Result.Success, string.Join(Environment.NewLine, fixture.Result.Diagnostics));
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            using var host = new HwndSource(new HwndSourceParameters("DynamicForm") { WindowStyle = 0, Width = 400, Height = 240 })
                { RootVisual = view };
            FlushDispatcher();
            var slot = (Border)view.FindName("Slot");
            var name = (TextBox)view.FindName("NameBox");
            var summary = (ItemsControl)view.FindName("Summary");
            var save = (Button)view.FindName("Save");
            var note = new TextBox { Name = "Note" };
            var binding = note.SetBinding(TextBox.TextProperty, new Binding("Note") { Mode = BindingMode.OneWay });

            name.Text = "Unsaved";
            slot.Child = note;
            FlushDispatcher();
            Assert.Equal("Initial", note.Text);
            Assert.True((bool)vm.IsDirty);
            name.Text = "Original";
            Assert.False((bool)vm.IsDirty);
            note.SetCurrentValue(TextBox.TextProperty, "Edit");
            Assert.True((bool)vm.IsDirty);
            Validation.MarkInvalid(binding, new ValidationError(new ExceptionValidationRule(), binding, "Required", null));
            FlushDispatcher();
            Assert.False(save.IsEnabled);
            Assert.Equal("Note: Required", Assert.IsType<Button>(Assert.Single(summary.Items)).Content);

            slot.Child = null;
            FlushDispatcher();
            Assert.False((bool)vm.IsDirty);
            Assert.True(save.IsEnabled);
            Assert.Empty(summary.Items);
            note.Text = "Detached";
            Assert.False((bool)vm.IsDirty);
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Handled_input_still_counts_and_removed_fields_retire_even_while_unloaded(bool removeFirst, bool loadFirst)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="Initial"/>
              <CheckBox x:Name="Flag"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var name = (TextBox)view.FindName("NameBox");
            var flag = (CheckBox)view.FindName("Flag");
            name.TextChanged += (_, e) => e.Handled = true;
            flag.Checked += (_, e) => e.Handled = true;
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            flag.IsChecked = true;
            Assert.True((bool)vm.IsDirty);
            flag.IsChecked = false;
            Assert.False((bool)vm.IsDirty);
            name.Text = "Changed";
            Assert.True((bool)vm.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            editor.Children.Remove(name);
            FlushDispatcher();
            name.Text = "New use";
            editor.Children.Add(name);
            FlushDispatcher();
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.False((bool)vm.IsDirty);
            name.Text = "Initial";
            Assert.True((bool)vm.IsDirty);
            name.Text = "New use";
            Assert.False((bool)vm.IsDirty);

            // Retain the flag's baseline across a context gap, but release
            // the text field once it has left the form for a dispatcher turn.
            flag.IsChecked = true;
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            if (removeFirst) editor.Children.Remove(name);
            view.DataContext = null;
            if (loadFirst) editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            if (!removeFirst) editor.Children.Remove(name);
            FlushDispatcher();
            name.Text = "Reused after disconnect";
            editor.Children.Add(name);
            FlushDispatcher();
            view.DataContext = vm;
            FlushDispatcher();
            if (!loadFirst) editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.True((bool)vm.IsDirty);
            flag.IsChecked = false;
            Assert.False((bool)vm.IsDirty);

            editor.Children.Remove(name);
            name.Text = "Detached before refresh";
            Assert.False((bool)vm.IsDirty);
            flag.IsChecked = true;
            Assert.True((bool)vm.IsDirty);
            flag.IsChecked = false;
            Assert.False((bool)vm.IsDirty);
            FlushDispatcher();
            Assert.False((bool)vm.IsDirty);

            // The re-added field is detached again. It must no longer be able
            // to clear a dirty flag set by the model.
            vm.IsDirty = true;
            Assert.True((bool)vm.IsDirty);
            name.Text = "Detached after refresh";
            Assert.True((bool)vm.IsDirty);
        });
    }

    private sealed class ThrowingChild : FrameworkElement
    {
        internal bool Fail { get; set; }
        protected override System.Collections.IEnumerator LogicalChildren =>
            Fail ? throw new InvalidOperationException("Traversal failed") : base.LogicalChildren;
    }

    [Fact]
    public void Failed_form_refresh_detaches_removed_inputs_even_when_logical_children_throw()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <PasswordBox x:Name="Secret"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var secret = (PasswordBox)view.FindName("Secret");
            var child = new ThrowingChild();
            editor.Children.Insert(0, child);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            secret.Password = "Changed";
            Assert.True((bool)vm.IsDirty);
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            editor.Children.Remove(secret);
            child.Fail = true;
            try
            {
                var error = Assert.Throws<InvalidOperationException>(() =>
                    editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)));
                Assert.Equal("Traversal failed", error.Message);
            }
            finally { child.Fail = false; }

            // A leaked handler would recompute an empty form and clear the flag.
            secret.Clear();
            Assert.True((bool)vm.IsDirty);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_late_field_retries_a_failed_snapshot_after_the_tree_is_repaired(bool reconnect)
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <TextBox x:Name="NameBox" Text="Original"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var name = (TextBox)view.FindName("NameBox");
            var child = new ThrowingChild();
            editor.Children.Insert(0, child);
            if (reconnect)
            {
                editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                name.Text = "Unsaved";
                Assert.True((bool)vm.IsDirty);
                editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                view.DataContext = null;
                FlushDispatcher();
                view.DataContext = vm;
                FlushDispatcher();
            }
            child.Fail = true;
            try
            {
                Assert.Throws<InvalidOperationException>(() =>
                    editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)));
            }
            finally { child.Fail = false; }

            var late = new CheckBox();
            editor.Children.Add(late);
            FlushDispatcher();
            late.IsChecked = true;
            Assert.True((bool)vm.IsDirty);
            late.IsChecked = false;
            Assert.Equal(reconnect, (bool)vm.IsDirty);
            name.Text = "Original";
            Assert.False((bool)vm.IsDirty);
            name.Text = "Changed";
            Assert.True((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Failed_save_reset_keeps_the_previous_baseline_and_listening_to_fields_after_the_failure()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <PasswordBox x:Name="Secret"/>
              <TextBox x:Name="NameBox" Text="Original"/>
            </StackPanel>
            """, dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertSuccess(1);
        RunOnSta(() =>
        {
            var (asm, view) = LoadLiveView(fixture);
            dynamic vm = CreateVm(asm);
            view.DataContext = vm;
            FlushDispatcher();
            var editor = (StackPanel)view.FindName("Editor");
            var name = (TextBox)view.FindName("NameBox");
            var secret = (PasswordBox)view.FindName("Secret");
            var child = new ThrowingChild();
            editor.Children.Insert(1, child);
            secret.Password = "Original";
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            secret.Password = "Unaccepted";
            name.Text = "Unaccepted";
            Assert.True((bool)vm.IsDirty);

            var owner = asm.GetTypes().Single(t => t.Name.StartsWith("__WXSG_Controls_", StringComparison.Ordinal));
            var dirty = (DependencyProperty)owner.GetField("IsDirtyProperty")!.GetValue(null)!;
            child.Fail = true;
            try
            {
                var error = Assert.Throws<InvalidOperationException>(() => editor.SetCurrentValue(dirty, false));
                Assert.Equal("Traversal failed", error.Message);
            }
            finally { child.Fail = false; }

            secret.Password = "Original";
            name.Text = "Original";
            Assert.False((bool)editor.GetValue(dirty));
            name.Text = "Edited";
            Assert.True((bool)editor.GetValue(dirty));
            vm.IsDirty = false;
            FlushDispatcher();
            name.Text = "Original";
            Assert.True((bool)vm.IsDirty);
            name.Text = "Edited";
            Assert.False((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Moving_a_field_preserves_its_baseline_and_a_pending_refresh_cannot_restore_an_old_model()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <Border x:Name="Left"><TextBox x:Name="Moving" Text="Initial"/></Border>
              <Border x:Name="Right"/>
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
            var left = (Border)view.FindName("Left");
            var right = (Border)view.FindName("Right");
            var moving = (TextBox)view.FindName("Moving");
            var name = (TextBox)view.FindName("NameBox");
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            moving.Text = "Updated";
            left.Child = null;
            right.Child = moving;
            FlushDispatcher();
            Assert.True((bool)vm.IsDirty);
            moving.Text = "Initial";
            Assert.False((bool)vm.IsDirty);

            moving.Text = "Retired";
            right.Child = null;
            dynamic replacement = CreateVm(asm);
            replacement.Name = "Replacement";
            view.DataContext = replacement;
            FlushDispatcher();
            Assert.Equal("Replacement", name.Text);
            Assert.False((bool)replacement.IsDirty);
            moving.Text = "Detached";
            Assert.False((bool)replacement.IsDirty);
            name.Text = "Alice";
            Assert.True((bool)replacement.IsDirty);
            name.Text = "Replacement";
            Assert.False((bool)replacement.IsDirty);

            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            var added = new TextBox { Text = "Hidden" };
            left.Child = added;
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            added.Text = "Visible edit";
            Assert.True((bool)replacement.IsDirty);
            added.Text = "Hidden";
            Assert.False((bool)replacement.IsDirty);
        });
    }

    [Theory]
    [InlineData("ListBox", "Multiple")]
    [InlineData("ListView", "Extended")]
    public void Multi_selection_tracks_secondary_choices_and_reverts_regardless_of_order(string control, string mode)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <{{control}} x:Name="Choices" ItemsSource="{wx:Bind Priorities}" SelectionMode="{{mode}}"/>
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
            var list = (ListBox)view.FindName("Choices");
            list.SelectedItems.Add("Low");
            list.SelectedItems.Add("Normal");
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            list.SelectedItems.Add("High");
            Assert.True((bool)vm.IsDirty);
            list.SelectedItems.Remove("High");
            Assert.False((bool)vm.IsDirty);
            list.SelectedItems.Remove("Low");
            Assert.True((bool)vm.IsDirty);
            list.SelectedItems.Add("Low");
            Assert.False((bool)vm.IsDirty);
            list.SelectedItems.Add("High");
            vm.IsDirty = false;
            list.SelectedItems.Remove("High");
            Assert.True((bool)vm.IsDirty);
            list.SelectedItems.Add("High");
            Assert.False((bool)vm.IsDirty);
        });
    }

    [Fact]
    public void Changing_selection_mode_preserves_single_value_baselines_in_both_directions()
    {
        var fixture = NativeTestSchema.Prepare("""
            <StackPanel x:Name="Editor" wx:Form.IsDirty="{wx:Bind IsDirty}">
              <ListBox x:Name="Choices" ItemsSource="{wx:Bind Priorities}"/>
              <TextBox x:Name="Note" Text="Initial"/>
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
            var list = (ListBox)view.FindName("Choices");
            var note = (TextBox)view.FindName("Note");
            list.SelectedItem = "Low";
            editor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            list.SelectionMode = SelectionMode.Multiple;
            note.Text = "Edit";
            Assert.True((bool)vm.IsDirty);
            note.Text = "Initial";
            Assert.False((bool)vm.IsDirty);
            list.SelectedItems.Add("High");
            Assert.True((bool)vm.IsDirty);
            list.SelectedItems.Remove("High");
            Assert.False((bool)vm.IsDirty);

            note.Text = "Saved";
            vm.IsDirty = false;
            list.SelectionMode = SelectionMode.Single;
            list.SelectedItem = "Normal";
            Assert.True((bool)vm.IsDirty);
            list.SelectedItem = "Low";
            Assert.False((bool)vm.IsDirty);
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
    [InlineData("{wx:Bind Path=Na&#109;e}", "Na&#109;e", "string")]
    [InlineData("{wx:Bind NullableFlag}", "NullableFlag", "bool?")]
    [InlineData("{wx:Bind IsDirty, Mode=OneWay}", "OneWay", "Mode=TwoWay")]
    [InlineData("{wx:Bind IsDirty, UpdateSourceTrigger=LostFocus}", "UpdateSourceTrigger", "does not support")]
    [InlineData("{Binding IsDirty}", "{Binding IsDirty}", "typed binding")]
    public void Dirty_diagnostics_point_to_the_authored_problem_and_explain_the_correction(
        string binding, string token, string explanation)
    {
        var fixture = NativeTestSchema.Prepare($"<StackPanel wx:Form.IsDirty='{binding}'/>",
            dataType: "local:FormDirtyVm", extraSource: VmSource);
        fixture.AssertFailure("TX0218");
        var error = Assert.Single(fixture.Result.Diagnostics, d => d.Id == "TX0218" && d.IsError);
        Assert.Contains(explanation, error.Message, StringComparison.Ordinal);
        var span = fixture.Result.DiagnosticSpans[error];
        Assert.Equal(token, fixture.Input.Text.Substring(span.Start, span.Length));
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
