# Equipment checkout in one view

Type part of a name, press Escape to clear the filter, or return an item.
The example uses in-memory data. Restarting the app restores the three loans.

## MainWindow.xaml

```xml
<Window x:Class="CheckoutDemo.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="clr-namespace:CheckoutDemo"
        xmlns:tx="urn:typed-xaml"
        tx:Scope.DataType="vm:CheckoutViewModel"
        Title="Equipment checkout" Width="520" Height="340">

    <!-- The button and Escape call the same method, with the same guard. -->
    <Window.InputBindings>
        <KeyBinding Key="Escape" Command="{tx:Call Clear(), When='HasFilter'}" />
    </Window.InputBindings>

    <Window.Resources>
        <SolidColorBrush x:Key="WarningBrush" Color="DarkRed" />
        <DataTemplate x:Key="Empty">
            <TextBlock Text="No matching loans" />
        </DataTemplate>
    </Window.Resources>

    <!-- Three rows, two columns. Gaps belong to the Grid. -->
    <Grid Margin="16" tx:Grid.Rows="Auto,Auto,*" tx:Grid.Columns="*,Auto"
          tx:Grid.RowSpacing="10" tx:Grid.ColumnSpacing="8">

        <!-- Alt+F focuses the named field. Wait for a pause before filtering. -->
        <StackPanel tx:StackPanel.Spacing="4">
            <Label Content="_Find equipment" tx:Label.For="SearchBox" />
            <TextBox x:Name="SearchBox" tx:TextBox.Placeholder="Item or borrower"
                     tx:TextBox.SelectAllOnFocus="True"
                     Text="{tx:Bind Query, Debounce=250}" />
        </StackPanel>
        <Button tx:Grid.Cell="0,1" VerticalAlignment="Bottom" Padding="10,2"
                Content="Clear" Command="{tx:Call Clear(), When='HasFilter'}" />

        <!-- Cell takes row, column, row span and column span. -->
        <TextBlock tx:Grid.Cell="1,0,1,2"
                   Text="{tx:Format 'Showing {Count} of {Total} loans'}" />

        <!-- The list supplies the row type and shows its own empty state. -->
        <ListBox tx:Grid.Cell="2,0,1,2" HorizontalContentAlignment="Stretch"
                 ItemsSource="{tx:Bind Loans}" tx:Items.EmptyTemplate="{StaticResource Empty}">
            <ListBox.ItemTemplate>
                <DataTemplate>
                    <Grid tx:Grid.Columns="*,Auto" tx:Grid.ColumnSpacing="8" Margin="4">
                        <StackPanel tx:StackPanel.Spacing="4">
                            <TextBlock Text="{tx:Format '{Equipment} — {Borrower}'}" />

                            <!-- A C# pattern replaces a visibility converter. -->
                            <TextBlock Text="{tx:Format '{DaysLate} days overdue'}"
                                       Foreground="{tx:Resource WarningBrush}"
                                       Visibility="{tx:Visible 'DaysLate is > 0'}" />
                        </StackPanel>

                        <!-- Pass this row to the list's view model. -->
                        <Button tx:Grid.Cell="0,1" Content="Return" Padding="10,2"
                                Command="{tx:Call Parent.Return(Item)}" />
                    </Grid>
                </DataTemplate>
            </ListBox.ItemTemplate>
        </ListBox>
    </Grid>
</Window>
```

## Run the example

Run the [MVVM Toolkit setup commands](Quickstart.md#use-the-mvvm-toolkit) to create `CheckoutDemo`.
Use the XAML above and the C# below as the two window files, then run `dotnet run`.
The compiler uses `tx:Scope.DataType` to check the bindings. WPF gets the
actual instance from `DataContext`.

<details>
<summary>MainWindow.xaml.cs and sample data</summary>

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CheckoutDemo;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new CheckoutViewModel();
    }
}

public sealed record Loan(string Equipment, string Borrower, int DaysLate);

public sealed partial class CheckoutViewModel : ObservableObject
{
    private readonly List<Loan> all = [
        new("Camera", "Ada", 3),
        new("Tripod", "Mika", 0),
        new("Projector", "Lin", 0)
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilter))]
    private string query = "";

    public bool HasFilter => Query.Length > 0;
    public int Total => all.Count;
    public int Count => Loans.Length;
    public Loan[] Loans { get; private set; } = [];

    public CheckoutViewModel() => Refresh();

    partial void OnQueryChanged(string value) => Refresh();

    public void Clear() => Query = "";

    public void Return(Loan loan)
    {
        all.Remove(loan);
        OnPropertyChanged(nameof(Total));
        Refresh();
    }

    private void Refresh()
    {
        Loans = all.Where(loan =>
            loan.Equipment.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
            loan.Borrower.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToArray();
        OnPropertyChanged(nameof(Loans));
        OnPropertyChanged(nameof(Count));
    }
}
```

</details>

Try searching for `Ada`. The counter should show one of three loans.
Return the camera to see the empty state, then clear the filter to see
the two remaining items.

See [all syntax by task](README.md), [stock WPF comparisons](SimpleXaml.md)
or [the full checkout app](../samples/EquipmentCheckout).
