using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TypedXaml.Wpf.Controls;

/// <summary>An OTP / 2FA / PIN multi-cell input with auto-advance, backspace navigation, and clipboard paste.</summary>
[TemplatedControl]
public sealed partial class PinCodeBox : Control
{
    [Part] private partial Panel? CellsHost { get; }

    [DependencyProperty(6)] public partial int Length { get; set; }
    [DependencyProperty(TwoWay = true)] public partial string? Code { get; set; }
    [DependencyProperty(false)] public partial bool IsMasked { get; set; }
    [DependencyProperty(true)] public partial bool DigitsOnly { get; set; }
    [DependencyProperty] public partial ICommand? CompletedCommand { get; set; }

    /// <summary>Raised when all <see cref="Length"/> characters have been entered.</summary>
    public event EventHandler<string>? Completed;

    private readonly List<TextBox> cells = new();
    private char[] buffer = new char[6];
    private bool updating;

    public PinCodeBox()
    {
        Focusable = false;
    }

    partial void OnLengthChanged(int value)
    {
        buffer = new char[Math.Clamp(value, 1, 12)];
        RebuildCells();
        ApplyCodeText(Code, notify: false);
    }

    partial void OnCodeChanged(string? value)
    {
        if (updating) return;
        ApplyCodeText(value, notify: false);
    }

    partial void OnIsMaskedChanged(bool value) => SyncCellsFromBuffer();

    partial void OnDigitsOnlyChanged(bool value)
    {
        if (value) ApplyCodeText(Code, notify: false);
    }

    partial void OnPartsApplied() => RebuildCells();

    partial void OnPartsDetaching()
    {
        DetachCells();
    }

    /// <summary>Distributes a pasted or programmatic string across the input cells.</summary>
    public void PasteCode(string? text)
    {
        ApplyCodeText(text ?? string.Empty, notify: true);
    }

    private void RebuildCells()
    {
        DetachCells();
        if (CellsHost is not { } host) return;

        for (var i = 0; i < buffer.Length; i++)
        {
            var index = i;
            var box = new TextBox
            {
                Width = 38,
                Height = 42,
                MaxLength = 1,
                IsUndoEnabled = false,
                AllowDrop = false,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                Tag = index
            };
            box.SetResourceReference(BackgroundProperty, new ThemeKeyExtension("Surface").ProvideValue(null!));
            box.SetResourceReference(BorderBrushProperty, new ThemeKeyExtension("Border").ProvideValue(null!));
            box.SetResourceReference(ForegroundProperty, new ThemeKeyExtension("Text").ProvideValue(null!));
            box.PreviewTextInput += OnCellPreviewTextInput;
            box.PreviewKeyDown += OnCellPreviewKeyDown;
            box.GotKeyboardFocus += OnCellGotKeyboardFocus;
            CommandManager.AddPreviewExecutedHandler(box, OnCellCommand);
            DataObject.AddPastingHandler(box, OnCellPaste);
            cells.Add(box);
            host.Children.Add(box);
        }

        SyncCellsFromBuffer();
    }

    private void DetachCells()
    {
        foreach (var box in cells)
        {
            box.PreviewTextInput -= OnCellPreviewTextInput;
            box.PreviewKeyDown -= OnCellPreviewKeyDown;
            box.GotKeyboardFocus -= OnCellGotKeyboardFocus;
            CommandManager.RemovePreviewExecutedHandler(box, OnCellCommand);
            DataObject.RemovePastingHandler(box, OnCellPaste);
        }
        cells.Clear();
        CellsHost?.Children.Clear();
    }

    private void OnCellPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = true;
        if (sender is not TextBox box || box.Tag is not int index || index < 0 || index >= buffer.Length || string.IsNullOrEmpty(e.Text)) return;
        var ch = e.Text[0];
        if (!IsAllowedChar(ch)) return;

        buffer[index] = ch;
        SyncCellsFromBuffer();
        CommitBuffer(notifyCompletion: true);

        if (index + 1 < cells.Count)
            cells[index + 1].Focus();
    }

    private void OnCellPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.Tag is not int index || index < 0 || index >= buffer.Length) return;
        if (e.Key == Key.Back)
        {
            e.Handled = true;
            if (buffer[index] != '\0')
            {
                buffer[index] = '\0';
                SyncCellsFromBuffer();
                CommitBuffer(notifyCompletion: false);
            }
            else if (index > 0)
            {
                buffer[index - 1] = '\0';
                SyncCellsFromBuffer();
                CommitBuffer(notifyCompletion: false);
                if (index <= cells.Count) cells[index - 1].Focus();
            }
        }
        else if (e.Key == Key.Delete)
        {
            e.Handled = true;
            if (buffer[index] != '\0')
            {
                buffer[index] = '\0';
                SyncCellsFromBuffer();
                CommitBuffer(notifyCompletion: false);
            }
        }
        else if (e.Key == Key.Left && index > 0)
        {
            e.Handled = true;
            cells[index - 1].Focus();
        }
        else if (e.Key == Key.Right && index + 1 < cells.Count)
        {
            e.Handled = true;
            cells[index + 1].Focus();
        }
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
        }
    }

    private static void OnCellGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) box.SelectAll();
    }

    private static void OnCellCommand(object sender, ExecutedRoutedEventArgs e)
    {
        // Editing a cell directly would bypass the code buffer and could expose a masked digit.
        if (e.Command == ApplicationCommands.Cut || e.Command == ApplicationCommands.Delete)
            e.Handled = true;
    }

    private void OnCellPaste(object sender, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText) &&
            e.DataObject.GetData(DataFormats.UnicodeText) is string text)
        {
            ApplyCodeText(text, notify: true);
        }
    }

    private void ApplyCodeText(string? text, bool notify)
    {
        Array.Clear(buffer, 0, buffer.Length);
        var pos = 0;
        if (!string.IsNullOrEmpty(text))
        {
            foreach (var ch in text)
            {
                if (pos >= buffer.Length) break;
                if (!IsAllowedChar(ch)) continue;
                buffer[pos++] = ch;
            }
        }
        SyncCellsFromBuffer();
        CommitBuffer(notifyCompletion: notify, preserveNull: !notify && text is null);
    }

    private void SyncCellsFromBuffer()
    {
        for (var i = 0; i < cells.Count && i < buffer.Length; i++)
        {
            var ch = buffer[i];
            cells[i].Text = ch == '\0' ? string.Empty : IsMasked ? "●" : ch.ToString();
        }
    }

    private void CommitBuffer(bool notifyCompletion, bool preserveNull = false)
    {
        var chars = buffer.Where(c => c != '\0').ToArray();
        var needsCompact = false;
        for (var i = 0; i < buffer.Length; i++)
        {
            var expected = i < chars.Length ? chars[i] : '\0';
            if (buffer[i] != expected)
            {
                buffer[i] = expected;
                needsCompact = true;
            }
        }
        if (needsCompact)
            SyncCellsFromBuffer();

        var joined = new string(chars);
        if (!(preserveNull && chars.Length == 0 && Code is null))
        {
            updating = true;
            try
            {
                SetCurrentValue(CodeProperty, joined);
            }
            finally
            {
                updating = false;
            }
        }

        if (notifyCompletion && chars.Length == buffer.Length)
        {
            Completed?.Invoke(this, joined);
            if (CompletedCommand is { } command && command.CanExecute(joined))
                command.Execute(joined);
        }
    }

    private bool IsAllowedChar(char ch) =>
        DigitsOnly ? char.IsDigit(ch) : !char.IsControl(ch) && !char.IsWhiteSpace(ch) && !char.IsSurrogate(ch);
}
