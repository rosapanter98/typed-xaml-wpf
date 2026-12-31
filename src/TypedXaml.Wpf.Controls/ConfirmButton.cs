using System.Windows;
using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

/// <summary>Ask before raising Click or invoking the ordinary WPF button command.</summary>
public partial class ConfirmButton : Button
{
    [DependencyProperty(true)] public partial bool ConfirmWhen { get; set; }
    [DependencyProperty("Confirm action")] public partial string Title { get; set; }
    [DependencyProperty("Continue?")] public partial string Message { get; set; }
    [DependencyProperty("Continue")] public partial string ConfirmText { get; set; }

    private bool asking;

    protected override void OnClick()
    {
        if (asking || !IsEnabled) return;
        if (ConfirmWhen)
        {
            // Modal dialogs run a nested dispatcher. Never execute a different action
            // or retarget the command if selection changes while the dialog is open.
            var context = DataContext;
            var command = Command;
            var parameter = CommandParameter;
            var target = CommandTarget;
            asking = true;
            try
            {
                if (!Ask(this, DefaultText(TitleProperty, "ConfirmAction", Title),
                    DefaultText(MessageProperty, "ConfirmMessage", Message),
                    DefaultText(ConfirmTextProperty, "Continue", ConfirmText),
                    ControlText.Get(this, "Cancel", "Cancel"))) return;
            }
            finally { asking = false; }
            if (!IsEnabled || !IsLoaded || !ReferenceEquals(context, DataContext) ||
                command != Command || !ReferenceEquals(parameter, CommandParameter) || target != CommandTarget) return;
        }
        base.OnClick();
    }

    private string DefaultText(DependencyProperty property, string key, string value) =>
        DependencyPropertyHelper.GetValueSource(this, property).BaseValueSource == BaseValueSource.Default
            ? ControlText.Get(this, key, value) : value;

    internal static bool Ask(FrameworkElement source, string title, string message, string accept, string cancel)
    {
        if (Window.GetWindow(source) is not { IsVisible: true } owner) return false;
        return new ContentDialog { Title = title, Body = message, PrimaryText = accept, CloseText = cancel }
            .ShowDialog(owner);
    }
}
