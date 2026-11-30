using System;
using System.Windows;
using System.Windows.Controls;

namespace NativeElementSourceProbe;

public static class OrdinaryScopeData
{
    public static readonly DependencyProperty NameScopeProperty =
        DependencyProperty.RegisterAttached("NameScope", typeof(string), typeof(OrdinaryScopeData));

    public static void SetNameScope(DependencyObject target, string value) => target.SetValue(NameScopeProperty, value);
    public static string GetNameScope(DependencyObject target) => (string)target.GetValue(NameScopeProperty);
}

public sealed class ShadowStyleTextBlock : TextBlock
{
    public static int AccessCount { get; private set; }

    public new string Style
    {
        get { AccessCount++; throw new InvalidOperationException("The hidden CLR Style getter must not execute."); }
        set { AccessCount++; throw new InvalidOperationException("The hidden CLR Style setter must not execute."); }
    }
}
