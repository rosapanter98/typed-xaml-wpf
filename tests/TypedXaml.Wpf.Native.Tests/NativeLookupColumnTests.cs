using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Xml.Linq;
using TypedXaml.Wpf.Core.Binding;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed partial class DirectBindingTests
{
    private const string LookupSource = """
        using System.Collections.ObjectModel;
        using System.ComponentModel;
        namespace NativePrepareFixture;
        public sealed class Department(int id, string name) : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public int Id { get; private set; } = id;
            public void Rekey(int key) { Id = key; PropertyChanged?.Invoke(this, new(nameof(Id))); }
            private string label = name;
            public int LabelReads { get; private set; }
            public bool RejectRead { get; set; }
            public string Name
            {
                get { LabelReads++; return RejectRead ? throw new System.InvalidOperationException("Rejected") : label; }
            }
            public Department Nested => this;
            public string PrivateRead { private get; set; } = "";
            public static int Shared => 0;
            public void Rename(string name) { label = name; PropertyChanged?.Invoke(this, new(nameof(Name))); }
            public void Replace(int key, string name, string? notification)
            {
                Id = key;
                label = name;
                PropertyChanged?.Invoke(this, new(notification));
            }
            public override string ToString() => Name;
        }
        public sealed class DepartmentList : ObservableCollection<Department> { }
        public enum Level { Standard, Priority }
        public sealed class Assignment : INotifyPropertyChanged
        {
            public Level Level { get; set; }
            public System.DateOnly? Due { get; set; }
            public event PropertyChangedEventHandler? PropertyChanged;
            private int? id = 1;
            public int? DepartmentId
            {
                get => id;
                set
                {
                    if (value == 9) throw new System.ArgumentException("Invalid department.");
                    id = value;
                    PropertyChanged?.Invoke(this, new(nameof(DepartmentId)));
                }
            }
            public Department? Department { get; set; }
            public string Label { get; set; } = "";
            public string RowOnly => "";
            public string Departments => "not the collection";
        }
        public sealed class DirectoryModel : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler? PropertyChanged;
            public ObservableCollection<Assignment> Rows { get; } = [new Assignment()];
            public string Title => "not a list";
            public System.Collections.IEnumerable Untyped => Departments;
            public DirectoryModel Catalog => this;
            public DepartmentList Departments { get; private set; } = [new(1, "Finance"), new(2, "Operations")];
            public void Replace(string label)
            {
                Departments = [new(1, label), new(2, "Changed")];
                PropertyChanged?.Invoke(this, new(nameof(Departments)));
            }
            public void Add(int key, string label) => Departments.Add(new(key, label));
        }
        """;

    private static NativeFixture PrepareLookup(string columns, bool implicitExtensions = true, bool direct = false) =>
        NativeTestSchema.Prepare($$"""
            <DataGrid ItemsSource="{wx:Bind Rows}" CanUserAddRows="False">
                {{columns}}
            </DataGrid>
            """, dataType: "local:DirectoryModel", implicitProperties: true, implicitExtensions: implicitExtensions,
            extraSource: LookupSource, directBindings: direct);

    [Fact]
    public void NativeLookupColumn_works_with_editors_filters_and_layout_in_one_view()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" Virtualize="True" RememberLayout="Assignments"
                      ShowValidation="True" Search="{Bind Title}">
              <Column Bind="Label" Editable="True" Sort="Ascending" Searchable="True" Filter="{Bind Title}"/>
              <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
              <Column Bind="Level" Editable="True"/>
              <Column Bind="Due" Editable="True" Format="yyyy-MM-dd"/>
            </DataGrid>
            """, dataType: "local:DirectoryModel", implicitProperties: true, implicitExtensions: true,
            extraSource: LookupSource, directBindings: true);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        NativeFixture.AssertCompiles(fixture.Compilation.AddSyntaxTrees(
            Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource)));
    }

    [Fact]
    public void NativeLookupColumn_sorts_objects_by_display_path_and_numeric_keys_by_the_stored_value()
    {
        var fixture = PrepareLookup("""
            <Column Bind="Department" Lookup="{Bind Departments}" DisplayMemberPath="Name" Sort="Ascending"/>
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name" Sort="Descending"/>
            <Column Bind="Department" Lookup="{Bind Departments}" />
            """);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var columns = XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("DataGrid.Columns", NativeTestSchema.Presentation)).Single().Elements().ToArray();
        Assert.Equal("Department.Name", (string?)columns[0].Attribute("SortMemberPath"));
        Assert.Equal("DepartmentId", (string?)columns[1].Attribute("SortMemberPath"));
        Assert.Equal("False", (string?)columns[2].Attribute("CanUserSort"));
        PrepareLookup("""<Column Bind="Department" Lookup="{Bind Departments}" Sort="Ascending"/>""").AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("", "Sort='Ascending'")]
    [InlineData("SortBy='Department'", "DisplayMemberPath='Name'")]
    [InlineData("SortBy='Label asc, Department desc'", "")]
    public void NativeLookupColumn_rejects_unsortable_values_even_on_an_extensible_type(string grid, string column)
    {
        var fixture = NativeTestSchema.Prepare($$"""
            <DataGrid ItemsSource="{Bind Rows}" {{grid}}>
              <DataGrid.Columns>
                <Column Bind="Department" Lookup="{Bind Departments}" {{column}}/>
              </DataGrid.Columns>
            </DataGrid>
            """, dataType: "local:DirectoryModel", implicitProperties: true, implicitExtensions: true,
            extraSource: LookupSource.Replace("sealed class Department(", "class Department("));
        fixture.AssertFailure("TX0218");
        Assert.Contains(fixture.Result.Diagnostics, d => d.Message.Contains("Department"));
    }

    [Fact]
    public void NativeLookupColumn_disables_header_sort_for_an_extensible_noncomparable_object()
    {
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" SortBy="Level, DepartmentId desc">
              <Column Bind="Department" Lookup="{Bind Departments}"/>
            </DataGrid>
            """, dataType: "local:DirectoryModel", implicitProperties: true, implicitExtensions: true,
            extraSource: LookupSource.Replace("sealed class Department(", "class Department("));
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        var column = XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("DataGrid.Columns", NativeTestSchema.Presentation)).Single().Elements().Single();
        Assert.Equal("False", (string?)column.Attribute("CanUserSort"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeLookupColumn_compiles_both_paths_with_independent_scopes(bool direct)
    {
        var fixture = PrepareLookup("""
            <DataGrid.Columns>
                <Column Bind="Department" Lookup="{Bind Departments}" />
                <wx:Column Bind="DepartmentId" Lookup="{wx:Bind Path=Catalog.Departments, Mode=OneWay}"
                           DisplayMemberPath="Nested.Name" SelectedValuePath="Nested.Id" />
                <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" IsReadOnly="True"/>
            </DataGrid.Columns>
            """, direct: direct);
        fixture.AssertSuccess(7);
        var columns = XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("DataGrid.Columns", NativeTestSchema.Presentation)).Single().Elements().ToArray();
        Assert.Equal(3, columns.Length);
        Assert.All(columns, column =>
        {
            Assert.Null(column.Attribute("Lookup"));
            Assert.Null(column.Attribute("ItemsSource"));
            Assert.Contains("__WXSG_Binding_", (string?)column.Attribute("ChoicesBinding"));
        });
        Assert.NotNull(columns[0].Attribute("SelectedItemBinding"));
        Assert.NotNull(columns[1].Attribute("SelectedValueBinding"));
        Assert.Equal("True", (string?)columns[2].Attribute("IsReadOnly"));
        Assert.Contains("__source.@Departments", fixture.Result.GeneratedSource);
        Assert.DoesNotContain("__source.@Departments =", fixture.Result.GeneratedSource);
    }

    [Fact]
    public void NativeLookupColumn_explicit_syntax_works_without_implicit_extensions()
    {
        var fixture = PrepareLookup("""<wx:Column Bind="Department" Lookup="{wx:Bind Departments}" />""", implicitExtensions: false);
        fixture.AssertSuccess(3);
        PrepareLookup("""<wx:Column Bind="Department" Lookup="{Bind Departments}" />""", implicitExtensions: false)
            .AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("Department", "Lookup='{Bind Title}'", "TX0218", "Title")]
    [InlineData("Department", "Lookup='{Bind Untyped}'", "TX0218", "Untyped")]
    [InlineData("Department", "Lookup='{Bind Catalog.RowOnly}'", "TX0215", "RowOnly")]
    [InlineData("Department", "Lookup='{Bind Departme&#110;tz}'", "TX0215", "Departme&#110;tz")]
    [InlineData("DepartmentId", "Lookup='{Bind Departments}'", "TX0218", "Departments")]
    [InlineData("DepartmentId", "Lookup='{Bind Departments}' SelectedValuePath='Nested.Name'", "TX0218", "Name")]
    [InlineData("Department", "Lookup='{Bind Departments}' DisplayMemberPath='Nested.Nam&#101;s'", "TX0218", "Nam&#101;s")]
    [InlineData("Department", "Lookup='{Bind Departments}' DisplayMemberPath='PrivateRead'", "TX0218", "PrivateRead")]
    [InlineData("DepartmentId", "Lookup='{Bind Departments}' SelectedValuePath='Shared'", "TX0218", "Shared")]
    [InlineData("DepartmentId", "Lookup='{Bind Departments}' SelectedValuePath='Unknown.Id'", "TX0218", "Unknown")]
    [InlineData("Department", "Lookup='{Bind Departments, Mode=TwoWay}'", "TX0218", "{Bind Departments, Mode=TwoWay}")]
    [InlineData("Department", "Lookup='{Bind Departments, ElementName=Owner}'", "TX0218", "{Bind Departments, ElementName=Owner}")]
    public void NativeLookupColumn_rejects_invalid_options_at_the_authored_token(string target, string options, string code, string token)
    {
        var fixture = PrepareLookup($"<Column Bind='{target}' {options} />");
        fixture.AssertFailure(code);
        var error = Assert.Single(fixture.Result.Diagnostics, d => d.Id == code && d.IsError);
        var span = fixture.Result.DiagnosticSpans[error];
        Assert.Equal(token, fixture.Input.Text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("<local:DepartmentList x:Key='Options' />")]
    [InlineData("<x:Array Type='{x:Type local:Department}' x:Key='Options' />")]
    public void NativeLookupColumn_checks_inferable_static_resources_and_retains_stock_column(string resource)
    {
        var body = $"<DataGrid.Resources>{resource}</DataGrid.Resources>" +
            """<Column Bind="DepartmentId" Lookup="{StaticResource Options}" SelectedValuePath="Id" DisplayMemberPath="Name"/>""";
        var fixture = PrepareLookup(body);
        fixture.AssertSuccess(2);
        var column = XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("DataGridComboBoxColumn", NativeTestSchema.Presentation)).Single();
        Assert.Equal("{StaticResource Options}", (string?)column.Attribute("ItemsSource"));
        PrepareLookup(body.Replace("Name", "Missing")).AssertFailure("TX0218");
        PrepareLookup(body.Replace("SelectedValuePath=\"Id\"", "SelectedValuePath=\"Missing\"")).AssertFailure("TX0218");
    }

    [Theory]
    [InlineData("Lookup='{Bind Dep|artments}'", "Departments")]
    [InlineData("Lookup='{Bind Departments}' DisplayMemberPath='Nested.Na|me'", "Name")]
    [InlineData("Lookup='{wx:Bind Departments}' SelectedValuePath='I|d'", "Id")]
    public void NativeLookupColumn_offers_members_of_the_correct_receiver(string options, string member)
    {
        var fixture = PrepareLookup($"<Column Bind='DepartmentId' {options} />");
        var caret = fixture.Input.Text.IndexOf('|');
        var input = fixture.Input with { Text = fixture.Input.Text.Remove(caret, 1) };
        var completion = WpfBindingMemberCompletion.Find(input, fixture.Compilation, fixture.Options,
            false, caret, TestContext.Current.CancellationToken, implicitProperties: true, attributeName: false,
            implicitExtensions: true);
        Assert.NotNull(completion);
        Assert.Contains(member, completion.Members);
        Assert.DoesNotContain("RowOnly", completion.Members);
        Assert.DoesNotContain("PrivateRead", completion.Members);
    }

    [Fact]
    public void NativeLookupColumn_tracks_implicit_display_text_and_rekeys_during_an_edit_in_checked_builds()
    {
        var fixture = PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id"/>
            """);
        fixture.AssertSuccess(3);
        fixture = fixture with
        {
            Compilation = fixture.Compilation.WithOptions(fixture.Compilation.Options.WithOverflowChecks(true))
        };
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var column = grid.Columns[0];
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectoryModel", true)!)!;
            dynamic row = model.Rows[0];
            view.DataContext = (object)model;
            using var host = new HwndSource(new HwndSourceParameters("ImplicitLabel") { WindowStyle = 0, Width = 460, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(460, 180));
            view.Arrange(new Rect(0, 0, 460, 180));
            Pump();
            var label = Assert.IsAssignableFrom<TextBlock>(column.GetCellContent((object)row));
            Assert.Equal("Finance", label.Text);
            model.Departments[0].Rename("Accounts");
            Pump();
            Assert.Equal("Accounts", label.Text);
            Assert.Equal("Accounts", column.OnCopyingCellClipboardContent((object)row));

            row.DepartmentId = 3;
            grid.CurrentCell = new DataGridCellInfo((object)row, column);
            Pump();
            Assert.True(grid.BeginEdit());
            Pump();
            var editor = Assert.IsAssignableFrom<ComboBox>(column.GetCellContent((object)row));
            Assert.Equal(-1, editor.SelectedIndex);
            model.Departments[0].Rekey(3);
            Pump();
            Assert.Equal(0, editor.SelectedIndex);
            Assert.Equal(3, (int?)row.DepartmentId);
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            model.Departments[0].Rekey(4);
            Pump();
            Assert.Equal(1, editor.SelectedIndex);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(2, (int?)row.DepartmentId);

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Fact]
    public void NativeLookupColumn_renames_only_read_changed_choices_and_copy_drains_the_batch_once()
    {
        var fixture = PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var column = grid.Columns[0];
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectoryModel", true)!)!;
            model.Add(3, "Unrelated");
            dynamic first = model.Departments[0], second = model.Departments[1], other = model.Departments[2];
            dynamic row = model.Rows[0];
            view.DataContext = (object)model;
            Assert.Equal("Finance", Copy(1));
            int before = other.LabelReads, firstReads = first.LabelReads;
            System.Threading.Tasks.Task.Run(() =>
            {
                first.Rename("Old");
                second.Rename("Support");
                first.Rename("New");
            }).GetAwaiter().GetResult();

            Assert.Equal(firstReads, (int)first.LabelReads);
            Assert.Equal("New", Copy(1));
            Assert.Equal("Support", Copy(2));
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal(firstReads + 1, (int)first.LabelReads);
            Assert.Equal(before, (int)other.LabelReads);

            // A failed getter must not strand the other changes from that batch.
            first.Rename("Recovered");
            second.RejectRead = true;
            second.Rename("Later");
            Assert.Throws<InvalidOperationException>(() => Copy(1));
            second.RejectRead = false;
            other.Rename("Trigger");
            Assert.Equal("Recovered", Copy(1));
            Assert.Equal("Later", Copy(2));

            // Both wildcard forms and key changes invalidate first-match ownership.
            model.Add(1, "Duplicate");
            Assert.Equal("Recovered", Copy(1));
            first.Rename("Previous");
            first.Replace(4, "Moved", null);
            second.Rename("After wildcard");
            Assert.Equal("Duplicate", Copy(1));
            Assert.Equal("Moved", Copy(4));
            first.Replace(1, "Restored", "");
            Assert.Equal("Restored", Copy(1));
            Assert.Equal("", Copy(4));
            first.Rename("Pending removal");
            model.Departments.RemoveAt(0);
            second.Rename("Still present");
            Assert.Equal("Duplicate", Copy(1));
            Assert.Equal("Still present", Copy(2));

            // One item in two slots keeps its listener until the final occurrence is removed.
            model.Departments.Add(second);
            second.Rekey(1);
            Assert.Equal("Still present", Copy(1));
            Assert.Equal("", Copy(2));
            model.Departments.RemoveAt(0);
            Assert.Equal("Duplicate", Copy(1));
            second.Rekey(2);
            Assert.Equal("Still present", Copy(2));
            second.Rename("One left");
            Assert.Equal("One left", Copy(2));
            model.Departments.Remove(second);
            Assert.Equal("", Copy(2));
            before = other.LabelReads;
            second.Rename("Retired");
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal(before, (int)other.LabelReads);

            object Copy(int id)
            {
                row.DepartmentId = id;
                return column.OnCopyingCellClipboardContent((object)row);
            }
        });
    }

    [Fact]
    public void NativeLookupColumn_cancelled_refresh_recovers_and_a_stale_abort_cannot_drop_a_newer_edit()
    {
        var fixture = PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var column = Assert.IsType<DataGrid>(view.Content).Columns[0];
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectoryModel", true)!)!;
            dynamic first = model.Departments[0], second = model.Departments[1];
            object row = model.Rows[0];
            view.DataContext = (object)model;
            Assert.Equal("Finance", column.OnCopyingCellClipboardContent(row));

            Assert.True(QueueRename("Cancelled").Abort());
            second.Rename("Another");
            Assert.Equal("Cancelled", column.OnCopyingCellClipboardContent(row));

            var stale = QueueRename("Copied");
            Assert.Equal("Copied", column.OnCopyingCellClipboardContent(row));
            first.Rename("Newest");
            Assert.True(stale.Abort());
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal("Newest", column.OnCopyingCellClipboardContent(row));

            DispatcherOperation QueueRename(string label)
            {
                var hooks = Dispatcher.CurrentDispatcher.Hooks;
                DispatcherOperation? posted = null;
                hooks.OperationPosted += Capture;
                try { first.Rename(label); }
                finally { hooks.OperationPosted -= Capture; }
                return Assert.IsType<DispatcherOperation>(posted);

                void Capture(object? sender, DispatcherHookEventArgs args)
                {
                    if (args.Operation.Priority == DispatcherPriority.DataBind) posted = args.Operation;
                }
            }
        });
    }

    [Fact]
    public void NativeLookupColumn_restores_pending_key_after_rekey_unless_a_newer_selection_replaces_it()
    {
        var fixture = PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var column = grid.Columns[0];
            dynamic model = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectoryModel", true)!)!;
            dynamic row = model.Rows[0];
            model.Add(3, "Replacement");
            model.Add(4, "Newer selection");
            view.DataContext = (object)model;
            using var host = new HwndSource(new HwndSourceParameters("PendingKey") { WindowStyle = 0, Width = 460, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(460, 180));
            view.Arrange(new Rect(0, 0, 460, 180));
            grid.CurrentCell = new DataGridCellInfo((object)row, column);
            Pump();

            var editor = SelectAndRemove(1);
            model.Departments[1].Rekey(2);
            Pump();
            Assert.Same((object)model.Departments[1], editor.SelectedItem);
            Assert.Equal(1, (int?)row.DepartmentId);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(2, (int?)row.DepartmentId);
            Pump();

            model.Add(5, "Later replacement");
            editor = SelectAndRemove(0);
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            model.Departments[2].Rekey(1);
            Pump();
            Assert.Equal(4, editor.SelectedValue);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(4, (int?)row.DepartmentId);
            Pump();

            // Even a swap that leaves every displayed label unchanged must move the selection.
            model.Departments[0].Rename("Shared name");
            model.Departments[2].Rename("Shared name");
            Pump();
            editor = Select(0);
            model.Departments[0].Rekey(1);
            model.Departments[2].Rekey(2);
            Pump();
            Assert.Same((object)model.Departments[2], editor.SelectedItem);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(2, (int?)row.DepartmentId);
            Pump();

            // The edited key can be absent for a complete refresh before another item takes it.
            editor = Select(0);
            model.Departments[0].Rekey(5);
            Pump();
            Assert.Equal(2, editor.SelectedValue);
            Assert.Equal(2, (int?)row.DepartmentId);
            // The fallback item itself can take the pending key, keeping SelectedItem unchanged.
            model.Departments[2].Rekey(1);
            Pump();
            Assert.Same((object)model.Departments[2], editor.SelectedItem);
            Assert.Equal(1, editor.SelectedValue);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(1, (int?)row.DepartmentId);
            Pump();

            // A duplicate key does not invalidate a user's choice of the second item.
            model.Add(4, "Second match");
            editor = Select(3);
            model.Departments[0].Rename("Changed elsewhere");
            Pump();
            Assert.Same((object)model.Departments[3], editor.SelectedItem);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(4, (int?)row.DepartmentId);

            ComboBox Select(int index)
            {
                Assert.True(grid.BeginEdit());
                Pump();
                var box = Assert.IsAssignableFrom<ComboBox>(column.GetCellContent((object)row));
                box.SetCurrentValue(Selector.SelectedIndexProperty, index);
                return box;
            }

            ComboBox SelectAndRemove(int index)
            {
                var box = Select(index);
                model.Departments.RemoveAt(index);
                Pump();
                return box;
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Fact]
    public void NativeLookupColumn_refreshes_and_edits_without_display_selectors()
    {
        var fixture = PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Catalog.Departments}" SelectedValuePath="Nested.Id" DisplayMemberPath="Name"/>
            <Column Bind="Department" Lookup="{Bind Departments}" DisplayMemberPath="Nested.Name"/>
            """);
        fixture.AssertSuccess(5);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var type = assembly.GetType("NativePrepareFixture.DirectoryModel", true)!;
            dynamic model = Activator.CreateInstance(type)!;
            dynamic row = model.Rows[0];
            row.Department = model.Departments[1];
            view.DataContext = (object)model;
            using var host = new HwndSource(new HwndSourceParameters("Lookup") { WindowStyle = 0, Width = 460, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(460, 180));
            view.Arrange(new Rect(0, 0, 460, 180));
            Assert.Equal("Finance", Display(0));
            Assert.Equal("Operations", Display(1));
            model.Departments[0].Rename("Capital");
            Assert.Equal("Capital", Display(0));
            model.Departments[0].Rekey(7);
            Assert.Empty(Display(0));
            row.DepartmentId = 7;
            Assert.Equal("Capital", Display(0));
            row.DepartmentId = 3;
            Assert.Empty(Display(0));
            model.Add(3, "Logistics");
            Assert.Equal("Logistics", Display(0));
            model.Departments.RemoveAt(2);
            Assert.Empty(Display(0));
            Assert.Equal(3, (int?)row.DepartmentId);
            row.DepartmentId = 1;
            model.Replace("New finance");
            Assert.Equal("New finance", Display(0));
            var editor = Begin(0);
            Assert.Equal(0, editor.SelectedIndex);
            model.Replace("Replacement while editing");
            Pump();
            Assert.Same((object)model.Departments, editor.ItemsSource);
            Assert.Equal(1, (int?)row.DepartmentId);
            Assert.Equal(0, editor.SelectedIndex);
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            model.Replace("Pending edit");
            Pump();
            Assert.Equal(1, editor.SelectedIndex);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(2, (int?)row.DepartmentId);
            Assert.Equal("Changed", Display(0));
            Begin(0);
            model.Departments.RemoveAt(1);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(2, (int?)row.DepartmentId);
            Assert.Empty(Display(0));
            model.Add(2, "Changed");
            editor = Begin(0);
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            model.Departments.RemoveAt(0);
            model.Add(1, "Pending edit");
            Assert.Equal(1, editor.SelectedIndex);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(1, (int?)row.DepartmentId);
            model.Replace("Pending edit");
            row.DepartmentId = 2;
            Assert.Equal("Changed", Display(0));
            model.Add(9, "Rejected");
            editor = Begin(0);
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 2);
            Assert.False(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Equal(2, (int?)row.DepartmentId);
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));
            Assert.Equal("Changed", Display(0));
            editor = Begin(1);
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Assert.Same((object)model.Departments[0], (object)row.Department);
            Assert.Equal("Pending edit", Display(1));
            var old = model;
            model = Activator.CreateInstance(type)!;
            row = model.Rows[0];
            view.DataContext = (object)model;
            Assert.Equal("Finance", Display(0));
            old.Replace("Stale");
            Assert.Equal("Finance", Display(0));

            string Display(int index)
            {
                Pump();
                var label = Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent((object)row));
                Assert.Same((object)row, label.DataContext);
                return label.Text;
            }

            ComboBox Begin(int index)
            {
                grid.CurrentCell = new DataGridCellInfo((object)row, grid.Columns[index]);
                Pump();
                Assert.True(grid.BeginEdit());
                Pump();
                return Assert.IsAssignableFrom<ComboBox>(grid.Columns[index].GetCellContent((object)row));
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeLookupColumn_releases_removed_objects_while_the_column_survives(bool detach)
    {
        var fixture = PrepareLookup("""
            <Column Bind="Department" Lookup="{Bind Departments}" DisplayMemberPath="Name"/>
            """);
        fixture.AssertSuccess(3);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var column = grid.Columns[0];
            view.DataContext = Activator.CreateInstance(assembly.GetType("NativePrepareFixture.DirectoryModel", true)!)!;
            var retired = RemoveChoice(view.DataContext, grid, column, detach);
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(retired.IsAlive, "A lookup retained a removed department until the next refresh.");
            GC.KeepAlive(column);
            GC.KeepAlive(view);
        });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference RemoveChoice(dynamic model, DataGrid grid, DataGridColumn column, bool detach)
        {
            dynamic row = model.Rows[0];
            row.Department = model.Departments[0];
            Assert.Equal("Finance", column.OnCopyingCellClipboardContent((object)row));
            var retired = new WeakReference((object)model.Departments[1]);
            if (detach) grid.Columns.Remove(column);
            model.Departments.RemoveAt(1);
            return retired;
        }
    }

    [Fact]
    public void NativeLookupColumn_emits_csharp9_compatible_code_for_all_34_grid_features()
    {
        const string net48Source = """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class Supplier(int id, string name) : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Id { get; set; } = id;
                public string Name { get; set; } = name;
            }
            public enum Priority { Low, High }
            public sealed class NestedRef { public string City { get; set; } = ""; }
            public sealed class OrderRow
            {
                public string Code { get; set; } = "";
                public NestedRef Address { get; } = new();
                public int? SupplierId { get; set; } = 1;
                public Priority Priority { get; set; }
                public Priority? Previous { get; set; }
                public DateTime Created { get; set; }
                public DateTimeOffset? Updated { get; set; }
                public TimeSpan? Elapsed { get; set; }
            }
            public sealed class OrdersModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<OrderRow> Rows { get; } = [new OrderRow()];
                public ObservableCollection<Supplier> Suppliers { get; } = [new(1, "Harbor")];
                public string Query => "";
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" Virtualize="True" RememberLayout="Orders"
                      ShowValidation="True" Search="{Bind Query}" LiveSorting="True" LiveFiltering="True">
              <Column Bind="Code" Editable="True" Sort="Ascending" Searchable="True" Filter="{Bind Query}"/>
              <Column Bind="Address.City" Editable="True"/>
              <Column Bind="SupplierId" Lookup="{Bind Path = Suppliers, Mode=OneWay}" SelectedValuePath="Id" DisplayMemberPath="Name"/>
              <Column Bind="Priority" Editable="True"/>
              <Column Bind="Previous" Editable="True"/>
              <Column Bind="Created" Editable="True" Format="yyyy-MM-dd"/>
              <Column Bind="Updated" Editable="True"/>
              <Column Bind="Elapsed" Editable="True"/>
            </DataGrid>
            """, dataType: "local:OrdersModel", implicitProperties: true, implicitExtensions: true,
            extraSource: net48Source, directBindings: false);
        Assert.True(fixture.Result.Success, string.Join("\n", fixture.Result.Diagnostics));
        Assert.DoesNotContain("new global::System.Windows.Controls",
            fixture.Result.GeneratedSource.Replace("new global::System.Windows.Controls.BooleanToVisibilityConverter()", "", StringComparison.Ordinal),
            StringComparison.Ordinal);
        var parse9 = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp9);
        var tree9 = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9);
        var compilation9 = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "CSharp9Check_" + Guid.NewGuid().ToString("N"),
            [tree9],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        NativeFixture.AssertCompiles(compilation9);
    }

    [Fact]
    public void NativeLookupColumn_uses_single_display_binding_direct_editor_items_and_handles_nested_null_validation_and_detach()
    {
        const string extra = """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class LabelNode(string name) : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public string Name { get; private set; } = name;
                public void Rename(string value) { Name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); }
            }
            public sealed class ChoiceItem(int id, LabelNode? node) : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public int Id { get; private set; } = id;
                public LabelNode? Node { get; private set; } = node;
                public void SetNode(LabelNode? value) { Node = value; PropertyChanged?.Invoke(this, new(nameof(Node))); }
                public DateTimeOffset LocalTime { get; private set; } = new(2028, 1, 1, 12, 0, 0, TimeSpan.Zero);
                public void SetOffset(TimeSpan offset)
                {
                    LocalTime = LocalTime.ToOffset(offset);
                    PropertyChanged?.Invoke(this, new(nameof(LocalTime)));
                }
            }
            public sealed class ChoiceRow : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                private int? key = 1;
                public int? ChoiceId
                {
                    get => key;
                    set
                    {
                        if (value == 9) throw new ArgumentException("Blocked supplier.");
                        key = value;
                        PropertyChanged?.Invoke(this, new(nameof(ChoiceId)));
                    }
                }
            }
            public sealed class ChoiceModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<ChoiceRow> Rows { get; } = [new ChoiceRow()];
                public ObservableCollection<ChoiceItem>? Items { get; private set; }
                public void SetItems(ObservableCollection<ChoiceItem>? value)
                {
                    Items = value;
                    PropertyChanged?.Invoke(this, new(nameof(Items)));
                }
            }
            """;
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False" ShowValidation="True">
              <Column Bind="ChoiceId" Lookup="{Bind Path = Items, Mode=OneWay}" SelectedValuePath="Id" DisplayMemberPath="Node.Name"/>
              <Column Bind="ChoiceId" Lookup="{Bind Items}" SelectedValuePath="Id" DisplayMemberPath="Id" IsReadOnly="True"/>
              <Column Bind="ChoiceId" Lookup="{Bind Items}" SelectedValuePath="Id" DisplayMemberPath="LocalTime" IsReadOnly="True"/>
            </DataGrid>
            """, dataType: "local:ChoiceModel", implicitProperties: true, implicitExtensions: true,
            extraSource: extra);
        fixture.AssertSuccess(7);
        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var modelType = assembly.GetType("NativePrepareFixture.ChoiceModel", true)!;
            var itemType = assembly.GetType("NativePrepareFixture.ChoiceItem", true)!;
            var nodeType = assembly.GetType("NativePrepareFixture.LabelNode", true)!;
            var listType = typeof(System.Collections.ObjectModel.ObservableCollection<>).MakeGenericType(itemType);

            dynamic model = Activator.CreateInstance(modelType)!;
            dynamic row = model.Rows[0];
            view.DataContext = (object)model;
            using var host = new HwndSource(new HwndSourceParameters("LookupEdge") { WindowStyle = 0, Width = 460, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(460, 180));
            view.Arrange(new Rect(0, 0, 460, 180));

            // Null ItemsSource initially: display shows empty string with a single TextProperty binding.
            Assert.Empty(Display(0));
            var label = Assert.IsAssignableFrom<TextBlock>(grid.Columns[0].GetCellContent((object)row));
            var bindingCount = 0;
            var localValues = label.GetLocalValueEnumerator();
            while (localValues.MoveNext())
                if (localValues.Current.Value is System.Windows.Data.BindingExpressionBase) bindingCount++;
            Assert.Equal(1, bindingCount);

            // Enter edit mode while ItemsSource is null, then supply ItemsSource mid-edit.
            var editor = Begin(0);
            Assert.Null(System.Windows.Data.BindingOperations.GetBindingExpression(editor, ItemsControl.ItemsSourceProperty));
            dynamic items = Activator.CreateInstance(listType)!;
            dynamic item1 = Activator.CreateInstance(itemType, 1, null)!;
            dynamic item9 = Activator.CreateInstance(itemType, 9, Activator.CreateInstance(nodeType, "Blocked")!)!;
            items.Add(item1);
            items.Add(item9);
            model.SetItems(items);
            Pump();
            Assert.Same((object)items, editor.ItemsSource);
            Assert.Equal(0, editor.SelectedIndex);

            // ShowValidation surfaces rejected lookup edit on the row after WPF closes the editor.
            editor.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            Assert.False(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Pump();
            var rowContainer = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem((object)row));
            Assert.True(Validation.GetHasError(rowContainer));
            Assert.Contains("Blocked supplier.", rowContainer.ToolTip?.ToString() ?? "");
            Assert.Contains("Blocked supplier.", System.Windows.Automation.AutomationProperties.GetHelpText(rowContainer));
            Assert.True(grid.CancelEdit(DataGridEditingUnit.Row));

            // Nested null DisplayMemberPath resolves empty, then updates when nested node is attached, renamed, and replaced.
            Assert.Empty(Display(0));
            Assert.Equal("1", Display(1));
            dynamic nodeA = Activator.CreateInstance(nodeType, "Alpha")!;
            item1.SetNode(nodeA);
            Assert.Equal("Alpha", Display(0));
            nodeA.Rename("Alpha-2");
            Assert.Equal("Alpha-2", Display(0));
            dynamic nodeB = Activator.CreateInstance(nodeType, "Beta")!;
            item1.SetNode(nodeB);
            Assert.Equal("Beta", Display(0));
            nodeA.Rename("Stale");
            Assert.Equal("Beta", Display(0));

            // The same instant in a different offset must refresh its displayed clock.
            var utcLabel = Display(2);
            item1.SetOffset(TimeSpan.FromHours(2));
            Assert.NotEqual(utcLabel, Display(2));
            Assert.Equal(Display(2), grid.Columns[2].OnCopyingCellClipboardContent((object)row));

            // Detaching column from DataGrid clears bindings and stops listening; re-adding reconnects.
            var col0 = grid.Columns[0];
            grid.Columns.RemoveAt(0);
            Pump();
            Assert.Null(System.Windows.Data.BindingOperations.GetBindingExpression(col0, DataGridComboBoxColumn.ItemsSourceProperty));
            grid.Columns.Insert(0, col0);
            Pump();
            Assert.Equal("Beta", Display(0));

            string Display(int index)
            {
                Pump();
                var text = Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent((object)row));
                Assert.Same((object)row, text.DataContext);
                return text.Text;
            }

            ComboBox Begin(int index)
            {
                grid.CurrentCell = new DataGridCellInfo((object)row, grid.Columns[index]);
                Pump();
                Assert.True(grid.BeginEdit());
                Pump();
                return Assert.IsAssignableFrom<ComboBox>(grid.Columns[index].GetCellContent((object)row));
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Fact]
    public void NativeLookupColumn_remember_layout_roundtrips_all_width_units_and_detaches_on_read_error()
    {
        const string key = "TypedXaml.GridLayoutDirectory";
        var original = AppContext.GetData(key);
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wxsg-layout-" + Guid.NewGuid().ToString("N"));
        AppContext.SetData(key, folder);
        try
        {
            const string xaml = """
                <DataGrid RememberLayout="AllUnits" wx:DataGrid.RowType="local:Model">
                  <Column Bind="Name" Width="120"/>
                  <Column Bind="Count" Width="2*"/>
                  <Column Bind="Flag" Width="Auto"/>
                  <Column Bind="Child.Name" Width="SizeToHeader"/>
                </DataGrid>
                """;
            var firstFixture = NativeTestSchema.Prepare(xaml, implicitProperties: true);
            firstFixture.AssertSuccess(4);
            var secondFixture = NativeTestSchema.Prepare(xaml, implicitProperties: true);
            secondFixture.AssertSuccess(4);
            RunOnSta(() =>
            {
                var (_, firstView) = LoadLiveView(firstFixture);
                var firstGrid = Assert.IsType<DataGrid>(firstView.Content);
                using (var host = new HwndSource(new HwndSourceParameters("Layout1") { WindowStyle = 0, Width = 500, Height = 160 })
                    { RootVisual = firstView })
                {
                    firstView.Measure(new Size(500, 160));
                    firstView.Arrange(new Rect(0, 0, 500, 160));
                    Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                    firstGrid.Columns[0].Width = new DataGridLength(175);
                    firstGrid.Columns[1].Width = new DataGridLength(3, DataGridLengthUnitType.Star);
                    firstGrid.Columns[2].Width = DataGridLength.SizeToCells;
                    firstGrid.Columns[3].Width = DataGridLength.SizeToHeader;
                    firstGrid.Columns[3].DisplayIndex = 0;
                    firstGrid.Columns[2].Visibility = Visibility.Collapsed;
                }
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

                var (_, secondView) = LoadLiveView(secondFixture);
                var secondGrid = Assert.IsType<DataGrid>(secondView.Content);
                using (var host = new HwndSource(new HwndSourceParameters("Layout2") { WindowStyle = 0, Width = 500, Height = 160 })
                    { RootVisual = secondView })
                {
                    secondView.Measure(new Size(500, 160));
                    secondView.Arrange(new Rect(0, 0, 500, 160));
                    Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                    Assert.Equal(DataGridLengthUnitType.Pixel, secondGrid.Columns[0].Width.UnitType);
                    Assert.Equal(175, secondGrid.Columns[0].Width.Value);
                    Assert.Equal(DataGridLengthUnitType.Star, secondGrid.Columns[1].Width.UnitType);
                    Assert.Equal(3, secondGrid.Columns[1].Width.Value);
                    Assert.Equal(DataGridLengthUnitType.SizeToCells, secondGrid.Columns[2].Width.UnitType);
                    Assert.Equal(DataGridLengthUnitType.SizeToHeader, secondGrid.Columns[3].Width.UnitType);
                    Assert.Equal(0, secondGrid.Columns[3].DisplayIndex);
                    Assert.Equal(Visibility.Collapsed, secondGrid.Columns[2].Visibility);
                }
            });
        }
        finally
        {
            AppContext.SetData(key, original);
            if (System.IO.Directory.Exists(folder))
                try { System.IO.Directory.Delete(folder, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeLookupColumn_clipboard_copies_display_labels_handles_missing_keys_and_respects_overrides(bool direct)
    {
        var fixture = PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Catalog.Departments}" SelectedValuePath="Nested.Id" DisplayMemberPath="Name"/>
            <Column Bind="Department" Lookup="{Bind Departments}" DisplayMemberPath="Nested.Name"/>
            <Column Bind="Department" Lookup="{Bind Departments}"/>
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"
                    ClipboardContentBinding="{Binding DepartmentId}"/>
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"
                    ClipboardContentBinding="{Bind Label}"/>
            """, direct: direct);
        fixture.AssertSuccess(12);
        PrepareLookup("""
            <Column Bind="DepartmentId" Lookup="{Bind Departments}" SelectedValuePath="Id" DisplayMemberPath="Name"
                    ClipboardContentBinding="{Bind MissingMember}"/>
            """, direct: direct).AssertFailure("TX0215");

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var modelType = assembly.GetType("NativePrepareFixture.DirectoryModel", true)!;
            var deptType = assembly.GetType("NativePrepareFixture.Department", true)!;
            dynamic model = Activator.CreateInstance(modelType)!;
            dynamic row = model.Rows[0];
            row.Department = model.Departments[1];
            row.Label = "CustomClip";
            view.DataContext = (object)model;

            // Copying before layout / cell realization connects lazily and resolves display labels.
            Assert.Equal("Finance", grid.Columns[0].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("Operations", grid.Columns[1].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("Operations", grid.Columns[2].OnCopyingCellClipboardContent((object)row));
            Assert.Equal(1, grid.Columns[3].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("CustomClip", grid.Columns[4].OnCopyingCellClipboardContent((object)row));

            using var host = new HwndSource(new HwndSourceParameters("LookupClip") { WindowStyle = 0, Width = 520, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(520, 180));
            view.Arrange(new Rect(0, 0, 520, 180));
            Pump();

            // CopyingCellClipboardContent event receives the resolved display label.
            object? eventContent = null;
            grid.Columns[0].CopyingCellClipboardContent += (_, args) => eventContent = args.Content;
            Assert.Equal("Finance", grid.Columns[0].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("Finance", eventContent);

            // Renaming a choice updates clipboard output immediately, even before pumping the dispatcher.
            model.Departments[0].Rename("Capital");
            Assert.Equal("Capital", grid.Columns[0].OnCopyingCellClipboardContent((object)row));
            Pump();
            Assert.Equal("Capital", Display(0));

            // Missing-key and null rows copy empty string.
            row.DepartmentId = 999;
            Assert.Equal("", grid.Columns[0].OnCopyingCellClipboardContent((object)row));
            Assert.Equal(999, grid.Columns[3].OnCopyingCellClipboardContent((object)row));
            row.DepartmentId = null;
            Assert.Equal("", grid.Columns[0].OnCopyingCellClipboardContent((object)row));

            // Detached object or null object copies empty string.
            dynamic detached = Activator.CreateInstance(deptType, 99, "Detached")!;
            row.Department = detached;
            Assert.Equal("", grid.Columns[1].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("", grid.Columns[2].OnCopyingCellClipboardContent((object)row));
            row.Department = null;
            Assert.Equal("", grid.Columns[1].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("", grid.Columns[2].OnCopyingCellClipboardContent((object)row));

            // Runtime explicit ClipboardContentBinding overrides default lookup label and clears cleanly.
            row.DepartmentId = 1;
            var custom = new System.Windows.Data.Binding("DepartmentId");
            grid.Columns[0].ClipboardContentBinding = custom;
            Assert.Same(custom, grid.Columns[0].ClipboardContentBinding);
            Assert.Equal(1, grid.Columns[0].OnCopyingCellClipboardContent((object)row));
            grid.Columns[0].ClipboardContentBinding = null;
            Assert.Equal("Capital", grid.Columns[0].OnCopyingCellClipboardContent((object)row));

            // Detaching and re-attaching the column restores clipboard lookup resolution.
            var col0 = grid.Columns[0];
            grid.Columns.RemoveAt(0);
            Pump();
            grid.Columns.Insert(0, col0);
            Assert.Equal("Capital", grid.Columns[0].OnCopyingCellClipboardContent((object)row));

            string Display(int index)
            {
                Pump();
                return Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent((object)row)).Text;
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }

    [Fact]
    public void NativeLookupColumn_clipboard_copies_formatted_numeric_and_temporal_values()
    {
        const string formatSource = """
            using System;
            using System.Collections.ObjectModel;
            using System.ComponentModel;
            namespace NativePrepareFixture;
            public sealed class InvoiceRow : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                private DateOnly? due = new DateOnly(2026, 3, 15);
                public decimal Amount { get; set; } = 1234.5m;
                public int Weight { get; set; } = 42;
                public DateTime Stamp { get; set; } = new DateTime(2026, 3, 15, 14, 30, 0);
                public DateOnly? Due
                {
                    get => due;
                    set { due = value; PropertyChanged?.Invoke(this, new(nameof(Due))); }
                }
                public string Note { get; set; } = "RawNote";
            }
            public sealed class InvoiceModel : INotifyPropertyChanged
            {
                public event PropertyChangedEventHandler? PropertyChanged;
                public ObservableCollection<InvoiceRow> Rows { get; } = [new InvoiceRow()];
            }
            """;

        // Standalone formatted grid (no Lookup columns) still emits the format converter and compiles on C# 9.
        var fixture = NativeTestSchema.Prepare("""
            <DataGrid ItemsSource="{Bind Rows}" CanUserAddRows="False">
              <Column Bind="Amount" Format="N2"/>
              <Column Bind="Weight" Format="#,##0 'kg'"/>
              <Column Bind="Stamp" Format="yyyy-MM-dd HH:mm"/>
              <Column Bind="Due" Editable="True" Format="yyyy-MM-dd"/>
              <Column Bind="Amount" Format="N2" ClipboardContentBinding="{Binding Amount}"/>
              <Column Bind="Amount" Format="N2" ClipboardContentBinding="{Bind Note}"/>
            </DataGrid>
            """, dataType: "local:InvoiceModel", implicitProperties: true, implicitExtensions: true,
            extraSource: formatSource);
        fixture.AssertSuccess(8);
        var parse9 = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp9);
        NativeFixture.AssertCompiles(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "FormattedClip9_" + Guid.NewGuid().ToString("N"),
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(fixture.Result.GeneratedSource, parse9)],
            fixture.Compilation.References.Append(fixture.Compilation.ToMetadataReference()),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary)));

        RunOnSta(() =>
        {
            var (assembly, view) = LoadLiveView(fixture);
            var grid = Assert.IsType<DataGrid>(view.Content);
            var modelType = assembly.GetType("NativePrepareFixture.InvoiceModel", true)!;
            dynamic model = Activator.CreateInstance(modelType)!;
            dynamic row = model.Rows[0];
            view.DataContext = (object)model;
            using var host = new HwndSource(new HwndSourceParameters("FormatClip") { WindowStyle = 0, Width = 640, Height = 180 })
                { RootVisual = view };
            view.Measure(new Size(640, 180));
            view.Arrange(new Rect(0, 0, 640, 180));
            Pump();

            // Display cells show formatted text AND clipboard copies the formatted text (not raw numeric/temporal values).
            Assert.Equal("1,234.50", Display(0));
            Assert.Equal("1,234.50", Assert.IsType<string>(grid.Columns[0].OnCopyingCellClipboardContent((object)row)));
            grid.Language = System.Windows.Markup.XmlLanguage.GetLanguage("de-DE");
            Pump();
            Assert.Equal("1.234,50", Display(0));
            Assert.Equal("1.234,50", grid.Columns[0].OnCopyingCellClipboardContent((object)row));
            grid.Language = System.Windows.Markup.XmlLanguage.GetLanguage("en-US");
            Pump();
            Assert.Equal("42 kg", Display(1));
            Assert.Equal("42 kg", Assert.IsType<string>(grid.Columns[1].OnCopyingCellClipboardContent((object)row)));
            Assert.Equal("2026-03-15 14:30", Display(2));
            Assert.Equal("2026-03-15 14:30", Assert.IsType<string>(grid.Columns[2].OnCopyingCellClipboardContent((object)row)));
            Assert.Equal("2026-03-15", Display(3));
            Assert.Equal("2026-03-15", Assert.IsType<string>(grid.Columns[3].OnCopyingCellClipboardContent((object)row)));

            // Explicit ClipboardContentBinding overrides stay intact while display keeps Format.
            Assert.Equal("1,234.50", Display(4));
            Assert.Equal(1234.5m, grid.Columns[4].OnCopyingCellClipboardContent((object)row));
            Assert.Equal("1,234.50", Display(5));
            Assert.Equal("RawNote", grid.Columns[5].OnCopyingCellClipboardContent((object)row));

            // Null formatted temporal value copies null without throwing.
            row.Due = null;
            Assert.Null(grid.Columns[3].OnCopyingCellClipboardContent((object)row));

            // Editable formatted temporal column still enters edit mode and commits cleanly, then copies new formatted date.
            grid.CurrentCell = new DataGridCellInfo((object)row, grid.Columns[3]);
            Pump();
            Assert.True(grid.BeginEdit());
            Pump();
            var editor = Assert.IsAssignableFrom<TextBox>(grid.Columns[3].GetCellContent((object)row));
            editor.Text = "2026-04-20";
            Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
            Pump();
            Assert.Equal(new DateOnly(2026, 4, 20), (DateOnly?)row.Due);
            Assert.Equal("2026-04-20", Display(3));
            Assert.Equal("2026-04-20", grid.Columns[3].OnCopyingCellClipboardContent((object)row));

            string Display(int index)
            {
                Pump();
                return Assert.IsAssignableFrom<TextBlock>(grid.Columns[index].GetCellContent((object)row)).Text;
            }

            void Pump()
            {
                view.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            }
        });
    }
}
