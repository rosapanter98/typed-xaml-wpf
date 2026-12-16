using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>A heading and stacked fields in the current draft scope.</summary>
public sealed partial class Section : StackPanel
{
    [DependencyProperty] public partial string? Header { get; set; }

    private readonly TextBlock title = new()
    {
        FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10)
    };

    partial void OnHeaderChanged(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Children.Remove(title);
            return;
        }
        title.Text = value;
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        if (!Children.Contains(title)) Children.Insert(0, title);
    }
}

/// <summary>Default buttons. Use SubmitCommand and DiscardCommand directly for a custom layout.</summary>
public sealed class FormActions : StackPanel
{
    private readonly Button save = new() { Content = "Save" };
    private readonly Button cancel = new() { Content = "Cancel", Margin = new Thickness(8, 0, 0, 0) };

    public FormActions()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Right;
        save.SetResourceReference(StyleProperty, Theme.Key("PrimaryButton"));
        cancel.SetResourceReference(StyleProperty, Theme.Key("Button"));
        Children.Add(save);
        Children.Add(cancel);
    }

    internal void Attach(Form? owner)
    {
        save.Command = owner?.SubmitCommand;
        cancel.Command = owner?.DiscardCommand;
    }
}
