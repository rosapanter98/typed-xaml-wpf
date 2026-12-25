using System.Windows;
using System.Windows.Automation;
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
    [DependencyProperty(TwoWay = true, Coerce = nameof(CoerceCode))] public partial string? Code { get; set; }
    [DependencyProperty(false)] public partial bool IsMasked { get; set; }
    [DependencyProperty(true)] public partial bool DigitsOnly { get; set; }
    [DependencyProperty] public partial ICommand? CompletedCommand { get; set; }

    /// <summary>Raised when all <see cref="Length"/> characters have been entered.</summary>
    public event EventHandler<string>? Completed;

    private readonly List<TextBox> cells = new();
    private char[] buffer = new char[6];
    private bool updating;
    private string? entered;

    public PinCodeBox()
    {
        Focusable = false;
    }

    partial void OnLengthChanged(int value)
    {
        buffer = new char[Math.Clamp(value, 1, 12)];
        RebuildCells();
        Project();
    }

    partial void OnCodeChanged(string? value)
    {
        if (!updating) FillBuffer(value);
    }

    // Coercion keeps the requested code, so Code can be set or bound before Length and DigitsOnly.
    private string? CoerceCode(string? value)
    {
        if (!updating) entered = null;
        return value is null ? null : new string(value.Where(IsAllowedChar).Take(Math.Clamp(Length, 1, 12)).ToArray());
    }

    private void Project()
    {
        // WPF coerces again from the value that was set or bound, not from what the user entered.
        if (entered is { } text) SetEnteredCode(text);
        else CoerceValue(CodeProperty);
        FillBuffer(Code);
    }

    private void SetEnteredCode(string text)
    {
        updating = true;
        try { SetCurrentValue(CodeProperty, text); }
        finally { updating = false; }
        entered = Code;
    }

    partial void OnIsMaskedChanged(bool value) => SyncCellsFromBuffer();

    partial void OnDigitsOnlyChanged(bool value)
    {
        UpdateCellNames();
        Project();
    }

    partial void OnPartsApplied() => RebuildCells();

    partial void OnPartsDetaching()
    {
        DetachCells();
    }

    /// <summary>Distributes a pasted or programmatic string across the input cells.</summary>
    public void PasteCode(string? text)
    {
        ApplyCodeText(text ?? string.Empty);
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
            AutomationProperties.SetName(box, CellLabel(i));
            box.SetResourceReference(BackgroundProperty, Theme.Key("Surface"));
            box.SetResourceReference(BorderBrushProperty, Theme.Key("Border"));
            box.SetResourceReference(ForegroundProperty, Theme.Key("Text"));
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
        // Continue from the first empty cell if the view model replaced the code.
        int next = CommitBuffer(notifyCompletion: true) ? index + 1 : Math.Min(Code?.Length ?? 0, cells.Count - 1);
        if (next >= 0 && next < cells.Count)
            cells[next].Focus();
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
        if (!IsEnabled) return;
        try
        {
            string? text = null;
            if (e.DataObject.GetDataPresent(DataFormats.UnicodeText))
                text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
            else if (e.DataObject.GetDataPresent(DataFormats.Text))
                text = e.DataObject.GetData(DataFormats.Text) as string;
            if (text is not null)
                ApplyCodeText(text);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or System.Runtime.InteropServices.ExternalException)
        {
        }
    }

    private string CellLabel(int index) => $"{(DigitsOnly ? "Digit" : "Character")} {index + 1} of {buffer.Length}";

    private void UpdateCellNames()
    {
        for (var i = 0; i < cells.Count; i++)
            AutomationProperties.SetName(cells[i], CellLabel(i));
    }

    private void ApplyCodeText(string text)
    {
        FillBuffer(text);
        CommitBuffer(notifyCompletion: true);
    }

    private void FillBuffer(string? text)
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
    }

    private void SyncCellsFromBuffer()
    {
        for (var i = 0; i < cells.Count && i < buffer.Length; i++)
        {
            var ch = buffer[i];
            cells[i].Text = ch == '\0' ? string.Empty : IsMasked ? "●" : ch.ToString();
        }
    }

    /// <returns>False if the view model replaced the entered code.</returns>
    private bool CommitBuffer(bool notifyCompletion)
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
        SetEnteredCode(joined);
        // A bound setter can clear or normalize the code before this returns.
        var accepted = Code ?? string.Empty;
        bool unchanged = accepted == joined;
        if (!unchanged)
        {
            joined = accepted;
            FillBuffer(joined);
        }

        if (notifyCompletion && joined.Length == buffer.Length)
        {
            Completed?.Invoke(this, joined);
            if (CompletedCommand is { } command && command.CanExecute(joined))
                command.Execute(joined);
        }
        return unchanged;
    }

    private bool IsAllowedChar(char ch) =>
        DigitsOnly ? char.IsDigit(ch) : !char.IsControl(ch) && !char.IsWhiteSpace(ch) && !char.IsSurrogate(ch);
}
