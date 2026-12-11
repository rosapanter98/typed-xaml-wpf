using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;

namespace Wxsg.NativePackageSmoke;

internal static partial class Program
{
    private static void RunTypedFocus(RoadmapView view)
    {
        var focused = Keyboard.FocusedElement;
        var typedWhen = ReadFocusBinding(view.TypedFocusEditor);
        var aliasWhen = ReadFocusBinding(view.AliasFocusEditor);
        var model = new RoadmapFocusModel();
        view.FocusSection.DataContext = model;
        model.IsEditing = true;
        model.IsAliasEditing = true;
        Pump();

        CheckFocus(view.TypedFocusEditor.GetValue(typedWhen) is true &&
                   view.AliasFocusEditor.GetValue(aliasWhen) is true && Equals(view.StockFocusEditor.Tag, true),
            "Both packaged focus bindings must update on a page with OneTime as its default.");
        CheckFocus(view.TypedFocusEditor.Focusable && !view.AliasFocusEditor.IsEnabled &&
                   view.AliasFocusEditor.Visibility == Visibility.Collapsed &&
                   PresentationSource.FromVisual(view.FocusSection) is null &&
                   ReferenceEquals(focused, Keyboard.FocusedElement),
            "A detached request must preserve authored eligibility and keyboard focus.");

        model.IsEditing = false;
        model.IsAliasEditing = false;
        Pump();
        CheckFocus(view.TypedFocusEditor.GetValue(typedWhen) is false &&
                   view.AliasFocusEditor.GetValue(aliasWhen) is false && Equals(view.StockFocusEditor.Tag, false),
            "Both spellings must clear their request when the model becomes false.");

        static DependencyProperty ReadFocusBinding(TextBox editor)
        {
            var values = editor.GetLocalValueEnumerator();
            while (values.MoveNext())
            {
                var property = values.Current.Property;
                if (property.Name == "When" && property.OwnerType.Assembly == typeof(RoadmapView).Assembly &&
                    BindingOperations.GetBinding(editor, property) is { Mode: BindingMode.OneWay })
                    return property;
            }
            throw new InvalidOperationException("The packaged view must contain a generated one-way focus binding.");
        }
    }

    private static int RunPrivateFocus(string desktop, string receipt)
    {
        try
        {
            CheckFocus(desktop.StartsWith("TypedXamlFocusProbe-", StringComparison.Ordinal) &&
                       DesktopName(GetThreadDesktop(GetCurrentThreadId())) == desktop && InputDesktopName() != desktop,
                "The private focus probe requires an isolated non-input desktop before creating a window.");

            var view = new RoadmapView();
            view.RoadmapPanel.Children.Remove(view.FocusSection);
            var stock = view.StockFocusEditor;
            var typed = view.TypedFocusEditor;
            var alias = view.AliasFocusEditor;
            var model = new RoadmapFocusModel { IsEditing = true };
            view.FocusSection.DataContext = model;
            var window = new Window
            {
                Content = view.FocusSection, Width = 280, Height = 180, ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                window.Show();
                var handle = new WindowInteropHelper(window).Handle;
                Pump();
                if (!window.IsActive)
                    CheckFocus(!typed.IsKeyboardFocused, "The pending request must wait for its private window to activate.");
                SetActiveWindow(handle);
                Pump();
                CheckFocus(window.IsActive && typed.IsKeyboardFocused && InputDesktopName() != desktop &&
                           GetForegroundWindow() != handle,
                    "The initially true request must focus the control inside its active private window only.");

                FocusStock();
                Pump();
                CheckFocus(stock.IsKeyboardFocused, "The consumed request must leave later stock WPF focus changes alone.");

                typed.IsEnabled = false;
                model.IsEditing = false;
                model.IsEditing = true;
                Pump();
                CheckFocus(stock.IsKeyboardFocused, "A disabled target must defer a new request.");
                model.IsEditing = false;
                typed.IsEnabled = true;
                Pump();
                CheckFocus(stock.IsKeyboardFocused, "Clearing the model must cancel a deferred request.");

                model.IsEditing = true;
                Pump();
                CheckFocus(typed.IsKeyboardFocused, "A new false-to-true request must acquire actual keyboard focus.");

                FocusStock();
                var vetoed = 0;
                KeyboardFocusChangedEventHandler veto = (_, args) => { vetoed++; args.Handled = true; };
                typed.PreviewGotKeyboardFocus += veto;
                model.IsEditing = false;
                model.IsEditing = true;
                Pump();
                typed.PreviewGotKeyboardFocus -= veto;
                CheckFocus(vetoed == 1 && stock.IsKeyboardFocused,
                    "Stock WPF must be able to veto the one typed focus attempt.");
                typed.IsEnabled = false;
                typed.IsEnabled = true;
                Pump();
                CheckFocus(stock.IsKeyboardFocused, "A vetoed request must not retry when eligibility changes.");

                alias.DataContext = model;
                model.IsAliasEditing = true;
                Pump();
                view.FocusSection.Children.Remove(alias);
                Pump();
                alias.Visibility = Visibility.Visible;
                alias.IsEnabled = true;
                view.FocusSection.Children.Add(alias);
                Pump();
                CheckFocus(alias.IsLoaded && alias.IsKeyboardFocused && InputDesktopName() != desktop &&
                           GetForegroundWindow() != handle,
                    "An unconsumed alias request must be able to focus after its target is loaded again.");

                void FocusStock()
                {
                    CheckFocus(ReferenceEquals(Keyboard.Focus(stock), stock) && stock.IsKeyboardFocused,
                        "Stock WPF must be able to focus a control in the same private window.");
                }
            }
            finally { window.Close(); }
            File.WriteAllText(receipt, "Private WPF focus passed: stock focus, active window, one-shot, cancellation, veto, and reload.");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(receipt, error.ToString());
            return 1;
        }
    }

    private static void CheckFocus(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string InputDesktopName()
    {
        var desktop = OpenInputDesktop(0, false, 1);
        if (desktop == 0) return "";
        try { return DesktopName(desktop); }
        finally { CloseDesktop(desktop); }
    }

    private static string DesktopName(nint desktop)
    {
        var buffer = new StringBuilder(128);
        if (!GetUserObjectInformation(desktop, 2, buffer, buffer.Capacity * sizeof(char), out _))
            throw new Win32Exception();
        return buffer.ToString();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(nint handle, int index, StringBuilder buffer, int size, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}

public sealed class RoadmapFocusModel : INotifyPropertyChanged
{
    private bool isEditing;
    private bool isAliasEditing;

    public bool IsEditing { get => isEditing; set => Set(ref isEditing, value); }
    public bool IsAliasEditing { get => isAliasEditing; set => Set(ref isAliasEditing, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref bool field, bool value, [CallerMemberName] string? property = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
