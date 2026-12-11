Imports System
Imports System.Windows
Imports System.Windows.Controls

Namespace SCREENS
    Partial Public Class CLICKVIEW
        Inherits UserControl

        Private xamlClickCount As Integer
        Private handlesClickCount As Integer

        Public Sub New()
            InitializeComponent()
        End Sub

        Friend Sub VerifyButtonClick()
            ClickButton.RaiseEvent(New RoutedEventArgs(Button.ClickEvent))
            If xamlClickCount <> 1 OrElse handlesClickCount <> 1 Then
                Throw New InvalidOperationException($"Expected one Click per handler, got XAML={xamlClickCount}, Handles={handlesClickCount}.")
            End If
        End Sub

        Private Sub OnButtonClick(sender As Object, e As RoutedEventArgs)
            xamlClickCount += 1
        End Sub

        Private Sub OnButtonClickThroughHandles(sender As Object, e As RoutedEventArgs) Handles ClickButton.Click
            handlesClickCount += 1
        End Sub
    End Class
End Namespace
