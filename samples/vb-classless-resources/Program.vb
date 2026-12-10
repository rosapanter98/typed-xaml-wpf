Imports System
Imports System.Windows
Imports System.Windows.Media

Public Class PaletteEntry
    Public Property Label As String
End Class

Module Program
    <STAThread>
    Sub Main()
        Dim app As New Application()
        Dim local As New ResourceDictionary With {.Source = New Uri("/Presentation;component/Local.xaml", UriKind.Relative)}
        Dim entry = DirectCast(local("Local"), PaletteEntry)
        If entry.Label <> "local" Then Throw New InvalidOperationException("Local resource has the wrong value.")

        Dim external As New ResourceDictionary With {.Source = New Uri("/Presentation;component/External.xaml", UriKind.Relative)}
        Dim first = DirectCast(external("Fresh"), SolidColorBrush)
        Dim second = DirectCast(external("Fresh"), SolidColorBrush)
        If first.Color <> Colors.Coral OrElse second.Color <> Colors.Coral OrElse Object.ReferenceEquals(first, second) Then
            Throw New InvalidOperationException("The unshared external brush must be coral and distinct on each lookup.")
        End If
        Dim sharedBrush = DirectCast(external("Shared"), SolidColorBrush)
        If sharedBrush.Color <> Colors.Blue OrElse Not Object.ReferenceEquals(sharedBrush, external("Shared")) Then
            Throw New InvalidOperationException("The default shared brush must be reused.")
        End If
        Dim view As New Screens.ClickView()
        view.VerifyButtonClick()
        Console.WriteLine("WXSG-SAMPLE-OK")
    End Sub
End Module
