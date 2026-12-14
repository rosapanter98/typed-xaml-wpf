# How to simplify WPF XAML for a Grid

Typed XAML lets you declare WPF rows, columns and cell spans directly on
the controls. This example keeps the label and input on the first row
and gives the equipment list the remaining space.

Run `dotnet add package TypedXaml.Wpf --version 1.5.0` in your C# WPF
project. Add `xmlns:tx="urn:typed-xaml"` to the window. A layout needs
no view model. Try either version as the content of `MainWindow.xaml`.

## Before · stock WPF

~~~xml
<Grid Margin="16">
    <Grid.RowDefinitions>
        <RowDefinition Height="Auto" />
        <RowDefinition Height="*" />
    </Grid.RowDefinitions>
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="Auto" />
        <ColumnDefinition Width="*" />
    </Grid.ColumnDefinitions>
    <Label Content="_Search" Target="{Binding ElementName=SearchBox}" />
    <TextBox x:Name="SearchBox" Grid.Column="1" />
    <ListBox Grid.Row="1" Grid.ColumnSpan="2" />
</Grid>
~~~

## After · compact layout

~~~xml
<Grid Margin="16" tx:Grid.Rows="Auto,*" tx:Grid.Columns="Auto,*">
    <Label Content="_Search" Target="{Binding ElementName=SearchBox}" />
    <TextBox x:Name="SearchBox" tx:Grid.Cell="0,1" />
    <ListBox tx:Grid.Cell="1,0,1,2" />
</Grid>
~~~

The first two numbers are the zero-based row and column. The last two
give the row span and column span. Here `1,0,1,2` places the list in
the second row and stretches it across both columns.

Run `dotnet run` and resize the window. The input and list should grow
while the label keeps its natural width. For a gap, add `tx:Grid.RowSpacing="8"`
to the Grid. For a single column, try [StackPanel spacing](AvaloniaStyle.md).
