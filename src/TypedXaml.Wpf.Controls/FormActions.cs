using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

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
    private Form? attached;
    private readonly Button save = new();
    private readonly Button cancel = new() { Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button retry = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock notice = new()
    {
        Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center, MaxWidth = 180
    };

    public FormActions()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Right;
        save.SetResourceReference(StyleProperty, Theme.Key("PrimaryButton"));
        cancel.SetResourceReference(StyleProperty, Theme.Key("Button"));
        retry.SetResourceReference(StyleProperty, Theme.Key("Button"));
        ControlText.Bind(save, ContentControl.ContentProperty, "Save", "Save");
        ControlText.Bind(cancel, ContentControl.ContentProperty, "Cancel", "Cancel");
        ControlText.Bind(retry, ContentControl.ContentProperty, "RetryRefresh", "Retry refresh");
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
        Children.Add(save);
        Children.Add(cancel);
        Children.Add(notice);
        Children.Add(retry);
    }

    internal void Attach(Form? owner)
    {
        if (attached != null) attached.RetryRefreshCommand.CanExecuteChanged -= Refresh;
        attached = owner;
        save.Command = owner?.SubmitCommand;
        cancel.Command = owner?.DiscardCommand;
        retry.Command = owner?.RetryRefreshCommand;
        notice.SetBinding(TextBlock.TextProperty, new Binding(nameof(Form.RefreshMessage)) { Source = owner });
        if (owner != null) owner.RetryRefreshCommand.CanExecuteChanged += Refresh;
        Refresh(null, EventArgs.Empty);
    }

    private void Refresh(object? sender, EventArgs args)
    {
        // Never label newer edits as saved. Restore the ordinary buttons as
        // soon as there is a new change to persist or discard.
        var pending = attached is { IsRefreshPending: true, IsDirty: false };
        if (pending == (retry.Visibility == Visibility.Visible)) return;
        notice.Visibility = retry.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        save.Visibility = cancel.Visibility = pending ? Visibility.Collapsed : Visibility.Visible;
    }
}
