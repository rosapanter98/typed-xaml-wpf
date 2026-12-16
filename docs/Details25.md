# Show the selected row and highlight a condition

In a typed view, give a list a name and refer to it from a `ContentControl`.
Here the view model exposes `Loans` as an `ObservableCollection<Loan>`.
Each `Loan` exposes `Borrower` and a Boolean `IsOverdue`, and raises
`PropertyChanged` when either value changes.

```xml
<Grid Columns="*,*">
    <ListBox x:Name="LoanList" ItemsSource="{Bind Loans}"
             DisplayMemberPath="Borrower" />
    <ContentControl Column="1" DetailOf="LoanList" EmptyText="Select a loan">
        <TextBlock Text="{Bind Borrower}">
            <When Condition="IsOverdue" FontWeight="Bold" />
        </TextBlock>
    </ContentControl>
</Grid>
```

The list owns selection. WPF binds the detail's `Content` to the list's
`SelectedItem` in one direction. The compiler checks the child against
`Loan`. A typo in `Borrower` points to that binding. The host keeps the
view model as its own data context. Clearing selection replaces the
detail with the literal `EmptyText` message, or a blank panel if omitted.

- Use one named stock `ListBox`, `ListView`, `DataGrid` or `ComboBox` with
  an inferable `ItemsSource` in the same class-backed page namescope.
  Either declaration can come first. Multiple selection still displays
  the single `SelectedItem`.
- Give the detail one visual child. Use a panel for several fields. The
  child lives in a generated `DataTemplate` with its own namescope. Names
  inside it do not create fields on the view.
- Use an explicit WPF template if you need a content selector, a separate
  `Content` binding, a custom empty view or a detail inside another template.

## Inline setters

An inline `When` reads one public Boolean property on the current notifying
model. The condition stays live even on a one-time view. Write one or more
writable dependency properties as attributes. You can use this on a stock
WPF visual outside a detail too.

```xml
<Button Style="{StaticResource ActionButton}" Content="Renew">
    <When Condition="IsOverdue" FontWeight="Bold" Opacity="0.8" />
    <When Condition="IsBlocked" IsEnabled="False" />
</Button>
```

WPF applies the setters as style triggers. Local values and bindings on
the control take precedence. If two active triggers set the same property,
the later one wins. Both `DetailOf` and inline `When` create a local style,
which replaces implicit style lookup. Supply a keyed base using
`Style="{StaticResource ...}"` to retain a shared style. Use an explicit
WPF style for a dynamic base or a more complex condition. The existing
`When` inside a compact style or template still tests a Boolean dependency
property on its target.

With shorthand disabled, declare `xmlns:tx="urn:typed-xaml"` and use
`tx:ContentControl.DetailOf`, `tx:ContentControl.EmptyText`, `<tx:When>`
and `{tx:Bind ...}`. Use standard WPF grid definitions and `Grid.Column`.
List Members offers eligible selector names, row members, conditions and
setter properties. Invalid declarations report `TX0218`.
