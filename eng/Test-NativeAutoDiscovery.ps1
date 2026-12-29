#requires -Version 7.0
[CmdletBinding(DefaultParameterSetName='Receipt')]
param(
    [Parameter(Mandatory,ParameterSetName='Receipt')][string]$VerificationRoot,
    [Parameter(Mandatory,ParameterSetName='Archive')][string]$PackageArchive,
    [Parameter(Mandatory,ParameterSetName='Archive')][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$ExpectedPackageSHA256,
    [Parameter(Mandatory)][string]$OutputRoot,
    [ValidateSet('X64','Arm64')][string]$ExpectedHostArchitecture,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$SdkVersion,
    [switch]$IncludePackageIsolation,
    [switch]$IncludeSingleFile
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Native WPF verification requires Windows.' }
if ($ExpectedHostArchitecture) {
    $ExpectedHostArchitecture = if ($ExpectedHostArchitecture -eq 'Arm64') { 'Arm64' } else { 'X64' }
}
. (Join-Path $PSScriptRoot 'NativePublication.Helpers.ps1')
. (Join-Path $PSScriptRoot 'WxsgPackage.Helpers.ps1')

if (-not [IO.Path]::IsPathFullyQualified($OutputRoot) -or (Test-Path -LiteralPath $OutputRoot)) {
    throw 'Use a fresh absolute OutputRoot.'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if ($PSCmdlet.ParameterSetName -eq 'Receipt') {
    $verified = Get-Content -LiteralPath (Join-Path $VerificationRoot 'result.json') -Raw | ConvertFrom-Json
    if ($verified.Passed -ne $true -or $verified.Published -ne $false -or
        $verified.SmokeResult -cne 'Native package smoke: 12 checks passed.') {
        throw 'VerificationRoot must contain a successful eng/Test-Native.ps1 result.'
    }
    $archive = [IO.Path]::GetFullPath([string]$verified.PackagePath)
    $expectedHash = [string]$verified.PackageSHA256
    $packageId = Get-WxsgVerifiedPackageId $verified
    $version = [string]$verified.PackageVersion
} else {
    $archive = (Resolve-Path -LiteralPath $PackageArchive).ProviderPath
    $expectedHash = $ExpectedPackageSHA256.ToUpperInvariant()
}
$packageHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($packageHash -cne $expectedHash) { throw 'The verified package archive hash changed.' }

if ($PSCmdlet.ParameterSetName -eq 'Archive') {
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $manifest = @($zip.Entries | Where-Object FullName -match '^[^/]+\.nuspec$')
        if ($manifest.Count -ne 1) { throw 'Expected one NuGet package manifest.' }
        $reader = [IO.StreamReader]::new($manifest[0].Open())
        try { [xml]$spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $packageId = [string]$spec.package.metadata.id
        if ($packageId -cne 'TypedXaml.Wpf') { throw 'Expected a TypedXaml.Wpf package.' }
        $version = [string]$spec.package.metadata.version
    } finally { $zip.Dispose() }
}
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid verified package version.' }

$source = Join-Path $OutputRoot 'source'
$feed = Join-Path $OutputRoot 'feed'
$packages = Join-Path $OutputRoot 'packages'
$cacheId = $packageId.ToLowerInvariant()
$cacheVersion = $version.ToLowerInvariant()
$installedPackage = Join-Path $packages "$cacheId/$cacheVersion"
$installedArchive = Join-Path $installedPackage "$cacheId.$cacheVersion.nupkg"
$artifacts = Join-Path $OutputRoot 'artifacts'
$intermediate = Join-Path $artifacts 'obj/NativeAutoDiscoverySmoke/release'
$project = Join-Path $source 'NativeAutoDiscoverySmoke.csproj'
$view = Join-Path $source 'DiscoveredView.xaml'
$theme = Join-Path $source 'Theme.xaml'
$config = Join-Path $source 'NuGet.Config'
$temp = Join-Path $OutputRoot 'tmp'
New-Item -ItemType Directory -Path $source,$feed,$packages,$temp | Out-Null
Copy-Item -LiteralPath $archive -Destination (Join-Path $feed "$packageId.$version.nupkg")
if ($SdkVersion) {
    @{ sdk = @{ version = $SdkVersion; rollForward = 'disable' } } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'global.json')
} else {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../global.json') -Destination $source
}

# Test the actual WPF target of each supported SDK, including the indirect consumer.
$targetFramework = if (!$SdkVersion) { 'net10.0-windows' }
    elseif ($SdkVersion -match '^(10|11)\.') { "net$($Matches[1]).0-windows" }
    else { 'net8.0-windows' }
$architectureCheck = ''
if ($ExpectedHostArchitecture) {
    $architectureCheck = @'
  <Target Name="AssertPortableNativeCompiler" AfterTargets="_WxsgPrepareNativeXamlCSharp"
          Condition="'$(TypedXamlEnabled)' == 'true' and '$(MSBuildProjectName)' == 'NativeAutoDiscoverySmoke' and '$(_TargetAssemblyProjectName)' == ''">
    <PropertyGroup>
      <_ExpectNativeCompilerResolution>false</_ExpectNativeCompilerResolution>
      <_ExpectNativeCompilerResolution Condition="'@(_WxsgNativeOriginal)' != '' or ('$(TypedXamlValidateResourceKeys)' == 'true' and '@(_WxsgNativeCompilationContext)' != '')">true</_ExpectNativeCompilerResolution>
    </PropertyGroup>
    <Error Condition="'$(_ExpectNativeCompilerResolution)' == 'true' and '$(_WxsgNativeResolvedDotNetHost)' != '$(DotNetHostPath)'"
           Text="The Native compiler must use the verified dotnet host." />
    <Error Condition="'$(_ExpectNativeCompilerResolution)' == 'true' and '$(_WxsgNativeResolvedCompilerAssembly)' != '$(ExpectedPortableCompiler)'"
           Text="The Native compiler must use the portable assembly in the verified package." />
    <Error Condition="'$(_ExpectNativeCompilerResolution)' == 'false' and ('$(_WxsgNativeResolvedDotNetHost)' != '' or '$(_WxsgNativeResolvedCompilerAssembly)' != '')"
           Text="Manifest-only preparation must leave Native compiler launch outputs empty." />
  </Target>
'@
}

@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$targetFramework</TargetFramework>
    <OutputType>Exe</OutputType>
    <UseWPF>true</UseWPF>
    <UseAppHost>false</UseAppHost>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$packageId" Version="$version" />
  </ItemGroup>
$architectureCheck
</Project>
"@ | Set-Content -LiteralPath $project
'<configuration><packageSources><clear /></packageSources><fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>' |
    Set-Content -LiteralPath $config

$classicView = @'
<UserControl x:Class="NativeAutoDiscoverySmoke.DiscoveredView"
  xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <TextBlock x:Name="Caption" Text="{Binding Name}" />
</UserControl>
'@
$classicView.Replace('DiscoveredView', 'StockView').Replace('<TextBlock ', '<!-- xmlns:tx="urn:typed-xaml" --><TextBlock ') |
    Set-Content -LiteralPath (Join-Path $source 'StockView.xaml')
$markerView = $classicView.Replace('x:Class=', 'xmlns:tx="urn:typed-xaml" x:Class=')
$typedContent = @'
<StackPanel xmlns:local="clr-namespace:NativeAutoDiscoverySmoke" tx:Spacing="4">
    <TextBlock tx:Scope.DataType="local:Model" x:Name="Caption" Text="{tx:Bind TypedName, Mode=OneWay}" />
    <Button x:Name="AncestorFlag" Visibility="{tx:Visible Ready, AncestorType=UserControl, DataType=local:Model}" />
    <DataGrid x:Name="Rows" tx:DataGrid.RowType="local:Model">
      <DataGrid.Columns><DataGridTextColumn Binding="{tx:Bind TypedName, Mode=OneWay}" /></DataGrid.Columns>
    </DataGrid>
    <Grid x:Name="CompactGrid" tx:Grid.Rows="Auto,*" tx:Grid.Columns="100,2*"
          tx:Grid.RowSpacing="8" tx:Grid.ColumnSpacing="12">
      <Border x:Name="CompactChild" tx:Grid.Cell="1,0,1,2" />
    </Grid>
  </StackPanel>
'@
$typedView = $markerView.Replace('<TextBlock x:Name="Caption" Text="{Binding Name}" />', $typedContent)
$typedView | Set-Content -LiteralPath $view

$classicDictionary = @'
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <SolidColorBrush x:Key="Accent" x:Shared="false" Color="Blue" />
</ResourceDictionary>
'@
$classicDictionary.Replace('<ResourceDictionary ', '<ResourceDictionary xmlns:tx="urn:typed-xaml" ') |
    Set-Content -LiteralPath $theme

@'
using System;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: System.Windows.Markup.XmlnsDefinition("urn:auto-discovery-app", "NativeAutoDiscoverySmoke")]

namespace NativeAutoDiscoverySmoke;

public sealed class Model : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private string name = "bound";

    public string Name
    {
        get => name;
        set
        {
            name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
#if TYPED_XAML_ENABLED
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TypedName)));
#endif
        }
    }

    public bool Ready => Name.Length != 0;
    public int PreviewCallCount { get; private set; }
    public void PreviewCall(Button sender, RoutedEventArgs args) => PreviewCallCount++;
    public void PreviewSave() => PreviewCallCount++;

#if TYPED_XAML_ENABLED
    public string TypedName => Name;
#endif
}

public partial class StockView : UserControl
{
    public StockView() => InitializeComponent();
}

public partial class DiscoveredView : UserControl
{
    public DiscoveredView() => InitializeComponent();
}

public sealed class EditorValueProbe : FrameworkElement
{
    public int Number { get; set; } = -1;
}

public sealed class EditorSetterProbe : Setter
{
    public new int Value { get; set; } = -1;
}

public sealed class EditorAsyncPreviewSource : INotifyDataErrorInfo
{
    private string searchQuery = "query";

    public int TypedReads { get; private set; }
    public string StockValue => "stock";

    public string SearchQuery
    {
        get { TypedReads++; return searchQuery; }
        set { searchQuery = value; }
    }

    public System.Threading.Tasks.Task<string> LookupTask
    {
        get
        {
            TypedReads++;
            return System.Threading.Tasks.Task.FromResult("result");
        }
    }

    bool INotifyDataErrorInfo.HasErrors => true;
    event EventHandler<DataErrorsChangedEventArgs>? INotifyDataErrorInfo.ErrorsChanged { add { } remove { } }

    System.Collections.IEnumerable INotifyDataErrorInfo.GetErrors(string? propertyName)
    {
        TypedReads++;
        return new[] { "invalid" };
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
#if WXSG_ENABLED
#error The package-only quickstart unexpectedly defined the legacy Typed XAML symbol.
#endif
#if TYPED_XAML_ENABLED
        const bool hasTypedBuild = true;
#else
        const bool hasTypedBuild = false;
#endif
        foreach (var reference in typeof(Program).Assembly.GetReferencedAssemblies())
            if (reference.Name == "TypedXaml.Wpf.DesignTime")
                throw new InvalidOperationException("The application references the editor schema assembly.");
        var actualArchitecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString();
        if (Environment.GetEnvironmentVariable("TYPED_XAML_TEST_HOST_ARCHITECTURE") is { Length: > 0 } expectedArchitecture
            && actualArchitecture != expectedArchitecture)
            throw new InvalidOperationException($"Expected {expectedArchitecture} runtime, found {actualArchitecture}.");
        if (args is ["source-info", var stockPath, var typedPath])
        {
            CheckXamlSourceInfo(new StockView(), stockPath);
            CheckXamlSourceInfo(new DiscoveredView(), typedPath);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
            return;
        }
        if (args is ["schema", var schemaPath])
        {
            CheckEditorSchema(schemaPath);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
            return;
        }
        var typed = args[0] == "typed";
        if (hasTypedBuild != typed)
            throw new InvalidOperationException("Automatic selection changed the preprocessor symbols for a stock build.");
        CheckBinding(new StockView(), typed: false);
        var discovered = new DiscoveredView();
        CheckBinding(discovered, typed);
        if (args.Length == 2 && !Equals(discovered.Tag, args[1]))
            throw new InvalidOperationException("WPF did not load the expected view tag.");
        if (typed && (((DataGrid)discovered.FindName("Rows")).Columns[0] is not DataGridTextColumn column ||
                column.Binding is not Binding rowBinding || rowBinding.Path.Path != "(0)"))
            throw new InvalidOperationException("The editor-visible row type did not supply the compiled column source type.");
        if (typed && ((DataGrid)discovered.FindName("Rows")).Margin != new Thickness(0, 4, 0, 0))
            throw new InvalidOperationException("The package-only StackPanel did not receive its compiled gap.");
        if (typed && (discovered.FindName("CompactGrid") is not Grid compact || compact.RowDefinitions.Count != 3 ||
            !compact.RowDefinitions[0].Height.IsAuto || compact.ColumnDefinitions.Count != 3 ||
            compact.RowDefinitions[1].Height != new GridLength(8) || compact.ColumnDefinitions[1].Width != new GridLength(12) ||
            compact.ColumnDefinitions[2].Width != new GridLength(2, GridUnitType.Star) ||
            discovered.FindName("CompactChild") is not Border child || Grid.GetRow(child) != 2 || Grid.GetColumnSpan(child) != 3))
            throw new InvalidOperationException("The editor-visible Grid attributes did not produce the expected WPF layout.");
        if (typed && (discovered.FindName("AncestorFlag") is not Button flag ||
            BindingOperations.GetBinding(flag, UIElement.VisibilityProperty) is not Binding
                { Path.Path: "DataContext.Ready", RelativeSource: { Mode: RelativeSourceMode.FindAncestor, AncestorType: var ancestor } } ||
            ancestor != typeof(UserControl)))
            throw new InvalidOperationException("The compiler did not lower tx:Visible's DataType option to the expected WPF ancestor binding.");
        var dictionary = new ResourceDictionary
        {
            Source = new Uri("/" + typeof(Program).Assembly.GetName().Name + ";component/Theme.xaml", UriKind.Relative)
        };
        if (dictionary["Accent"] is not SolidColorBrush brush || brush.Color != Colors.Blue ||
            ReferenceEquals(brush, dictionary["Accent"]))
            throw new InvalidOperationException("Compiled dictionary lookup or x:Shared=false changed.");
        Dispatcher.CurrentDispatcher.InvokeShutdown();
    }

    private static void CheckXamlSourceInfo(UserControl view, string authoredPath)
    {
        var source = System.Xml.Linq.XDocument.Load(authoredPath, System.Xml.Linq.LoadOptions.SetLineInfo);
        var name = System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
        var caption = System.Linq.Enumerable.Single(source.Descendants(), node => (string?)node.Attribute(name) == "Caption");
        var expectedLine = ((System.Xml.IXmlLineInfo)caption).LineNumber;
        var expectedUri = $"pack://application:,,,/{typeof(Program).Assembly.GetName().Name};component/{System.IO.Path.GetFileName(authoredPath)}";
        var actual = System.Windows.Diagnostics.VisualDiagnostics.GetXamlSourceInfo(view.FindName("Caption"));
        if (actual is null || actual.LineNumber != expectedLine ||
            !string.Equals(actual.SourceUri?.OriginalString, expectedUri, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected {expectedUri}:{expectedLine}, found {actual?.SourceUri}:{actual?.LineNumber}.");

        Console.WriteLine($"{actual.SourceUri}:{actual.LineNumber}");
    }

    private static void CheckEditorSchema(string path)
    {
        var schema = Assembly.LoadFrom(path);
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:tx="urn:typed-xaml"
                        xmlns:probe="clr-namespace:NativeAutoDiscoverySmoke;assembly=NativeAutoDiscoverySmoke"
                        xmlns:scope="urn:typed-xaml:scope"
                        xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        mc:Ignorable="scope" tx:Scope.DataType="probe:Model"
                        tx:Scope.PreviewBindings="True" tx:StackPanel.Spacing="8px">
              <StackPanel.Resources>
                <Style x:Key="ScopedStyle" TargetType="TextBlock" tx:Scope.DataType="probe:Model" />
                <DataTemplate x:Key="ScopedTemplate" tx:Scope.DataType="probe:Model"><TextBlock /></DataTemplate>
              </StackPanel.Resources>
              <TextBlock scope:DataType="probe:Model" Text="{tx:Bind Name}" />
              <TextBlock Text="{tx:Expression 'Name.Length'}" />
              <Button Visibility="{tx:Visible Ready}" IsEnabled="{tx:Not Ready}" />
              <Border Background="{tx:Resource Accent}" />
              <DataGrid tx:DataGrid.RowType="local:Order" AutoGenerateColumns="False">
                <DataGrid.Columns><DataGridTextColumn Binding="{tx:Bind Name}" /></DataGrid.Columns>
              </DataGrid>
              <probe:EditorValueProbe Number="{tx:Resource Count}" />
              <TextBlock Name="SelfProbe" Tag="relative"
                         Text="{tx:Self Tag, Mode=OneWay, StringFormat='preview {0}'}" />
              <Button Name="TemplateProbe" Content="parent">
                <Button.Template>
                  <ControlTemplate TargetType="Button">
                    <TextBlock Name="TemplateText" Text="{tx:TemplatedParent Path=Content, Mode=OneWay}" />
                  </ControlTemplate>
                </Button.Template>
              </Button>
              <TextBlock Name="QuotedExpression"
                         Text="{tx:Expression Code='Name.Length is > 0 ? &quot;Ready&quot; : &quot;Enter a name&quot;'}" />
              <Button Name="CallPreview" Click="{tx:Call PreviewCall(sender, args), When='!Ready'}" />
              <TextBox KeyDown="{tx:Call PreviewKeyDown(sender, args)}" />
              <Button Name="CommandPreview" Command="{tx:Call PreviewSave()}" />
              <Grid Name="LayoutPreview" tx:Grid.Rows="Auto,*" tx:Grid.Columns="100,2*"
                    tx:Grid.RowSpacing="8" tx:Grid.ColumnSpacing="12">
                <Border tx:Grid.Cell="1,0,1,2" />
              </Grid>
            </StackPanel>
            """;
        var panel = (StackPanel)System.Windows.Markup.XamlReader.Parse(xaml);
        var scopeType = schema.GetType("TypedXaml.Wpf.DesignTime.Scope", throwOnError: true)!;
        var getDataType = scopeType.GetMethod("GetDataType")!;
        foreach (var owner in new[] { panel, panel.Resources["ScopedStyle"], panel.Resources["ScopedTemplate"] })
            if (!Equals(getDataType.Invoke(null, new[] { owner }), "probe:Model"))
                throw new InvalidOperationException("WPF must resolve the editor scope on controls, styles, and templates.");
        if (panel.DataContext is not null)
            throw new InvalidOperationException("The editor scope must leave DataContext alone.");
        var spacing = (DependencyProperty)schema.GetType("TypedXaml.Wpf.DesignTime.StackPanel", throwOnError: true)!
            .GetField("SpacingProperty")!.GetValue(null)!;
        if (!Equals(panel.GetValue(spacing), "8px") || ((TextBlock)panel.Children[1]).Margin != default)
            throw new InvalidOperationException("The stock WPF reader did not get the inert spacing property.");
        var layout = (Grid)panel.FindName("LayoutPreview");
        var gridSchema = schema.GetType("TypedXaml.Wpf.DesignTime.Grid", throwOnError: true)!;
        DependencyProperty LayoutProperty(string name) => (DependencyProperty)gridSchema.GetField(name + "Property")!.GetValue(null)!;
        if (!Equals(layout.GetValue(LayoutProperty("Rows")), "Auto,*") ||
            !Equals(layout.GetValue(LayoutProperty("Columns")), "100,2*") ||
            !Equals(layout.GetValue(LayoutProperty("RowSpacing")), "8") ||
            !Equals(layout.GetValue(LayoutProperty("ColumnSpacing")), "12") ||
            !Equals(layout.Children[0].GetValue(LayoutProperty("Cell")), "1,0,1,2") ||
            layout.RowDefinitions.Count != 0 || layout.ColumnDefinitions.Count != 0 || Grid.GetRow(layout.Children[0]) != 0)
            throw new InvalidOperationException("The stock WPF reader must store the Grid directives without applying layout.");
        var grid = (DataGrid)panel.Children[4];
        if (((TextBlock)panel.Children[0]).Text != "" || ((TextBlock)panel.Children[1]).Text != "" ||
            panel.Children[2] is not Button { Visibility: Visibility.Visible, IsEnabled: true } ||
            ((Border)panel.Children[3]).Background is not null || ((EditorValueProbe)panel.Children[5]).Number != 0 ||
            ((DataGridTextColumn)grid.Columns[0]).Binding is not Binding { Source: null, Mode: BindingMode.OneTime })
            throw new InvalidOperationException("The stock WPF reader did not get inert editor values.");

        var model = new Model();
        panel.DataContext = model;
        var callPreview = (Button)panel.FindName("CallPreview");
        callPreview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, callPreview));
        if (model.PreviewCallCount != 0 || !callPreview.IsEnabled)
            throw new InvalidOperationException("Event preview must neither call the model nor apply the guard.");
        var commandPreview = (Button)panel.FindName("CommandPreview");
        if (commandPreview.Command is not { } command || command.CanExecute(null) || commandPreview.IsEnabled)
            throw new InvalidOperationException("Command preview must provide an inactive WPF command.");
        command.Execute(null);
        if (model.PreviewCallCount != 0)
            throw new InvalidOperationException("Command preview invoked the model.");
        if (BindingOperations.IsDataBound((TextBlock)panel.Children[0], TextBlock.TextProperty) ||
            ((TextBlock)panel.Children[0]).Text != "")
            throw new InvalidOperationException("A preview opt-in must remain inert in the stock, non-Designer reader.");
        panel.DataContext = null;

        if (panel.FindName("QuotedExpression") is not TextBlock { Text: "" })
            throw new InvalidOperationException("The stock reader did not resolve the quoted quickstart expression.");

        var self = (TextBlock)panel.FindName("SelfProbe");
        var templatedParent = (Button)panel.FindName("TemplateProbe");
        templatedParent.ApplyTemplate();
        var templateText = templatedParent.Template.FindName("TemplateText", templatedParent) as TextBlock ??
            throw new InvalidOperationException("The stock WPF reader did not create the preview template.");
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        if (BindingOperations.GetBinding(self, TextBlock.TextProperty) is not
                { RelativeSource.Mode: RelativeSourceMode.Self, Path.Path: "Tag", Mode: BindingMode.OneWay } ||
            self.Text != "preview relative" ||
            BindingOperations.GetBinding(templateText, TextBlock.TextProperty) is not
                { RelativeSource.Mode: RelativeSourceMode.TemplatedParent, Path.Path: "Content", Mode: BindingMode.OneWay } ||
            templateText.Text != "parent")
            throw new InvalidOperationException("The stock WPF reader did not resolve both relative binding shorthand previews.");

        const string ancestorXaml = """
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:tx="urn:typed-xaml"
                    xmlns:probe="clr-namespace:NativeAutoDiscoverySmoke;assembly=NativeAutoDiscoverySmoke"
                    Visibility="{tx:Visible Ready, AncestorType=Grid, DataType=probe:Model}" />
            """;
        var ancestorPreview = (Border)System.Windows.Markup.XamlReader.Parse(ancestorXaml);
        if (ancestorPreview.Visibility != Visibility.Visible ||
            BindingOperations.IsDataBound(ancestorPreview, UIElement.VisibilityProperty))
            throw new InvalidOperationException("The ancestor visibility schema must accept both type options and return an inert value.");

        CheckAsyncAndValidationInSchema();
        CheckBindingTargetsInSchema();
        CheckEditingAndTemplatesInSchema();
    }

    private static void CheckEditingAndTemplatesInSchema()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:tx="urn:typed-xaml" tx:Scope.DefaultBindMode="OneWay"
                        tx:Scope.DefaultUpdateSourceTrigger="PropertyChanged" tx:Form.IsTextReadOnly="True">
              <StackPanel.Resources>
                <DataTemplate x:Key="Empty"><TextBlock Text="Nothing here" /></DataTemplate>
              </StackPanel.Resources>
              <ListBox Name="Results" tx:Items.EmptyTemplate="{StaticResource Empty}" />
              <DataGrid Name="SelectedColumns" tx:DataGrid.Columns="Name,Count" />
              <TextBlock Name="Formatted" Text="{tx:Format 'Items for {Name}: {Count:D2}'}" />
              <Label Name="Caption" Content="_Edit" tx:Label.For="Edit" />
              <TextBox Name="Edit" tx:Focus.When="{tx:Bind Ready}"
                       tx:TextBox.Placeholder="Search" tx:TextBox.SelectAllOnFocus="True"
                       Text="{tx:Bind Format(Name), BindBack=Parse, Mode=TwoWay, ValidatesOnExceptions=True}">
                <TextBox.Style>
                  <Style TargetType="TextBox">
                    <Style.Triggers>
                      <tx:Trigger When="Ready"><Setter Property="IsReadOnly" Value="True" /></tx:Trigger>
                    </Style.Triggers>
                  </Style>
                </TextBox.Style>
              </TextBox>
              <ContentControl Name="Details" Content="actual" tx:ContentControl.Load="{tx:Bind Ready}">
                <ContentControl.Template>
                  <ControlTemplate TargetType="ContentControl">
                    <TextBlock Name="Caption" Text="{tx:TemplateBind Content}" />
                  </ControlTemplate>
                </ContentControl.Template>
              </ContentControl>
              <ContentControl Name="State">
                <tx:Match.Cases>
                  <tx:Case When="Ready"><DataTemplate><TextBlock Text="Ready" /></DataTemplate></tx:Case>
                  <tx:Default><DataTemplate><TextBlock Text="Waiting" /></DataTemplate></tx:Default>
                </tx:Match.Cases>
              </ContentControl>
            </StackPanel>
            """;
        var panel = (StackPanel)System.Windows.Markup.XamlReader.Parse(xaml);
        panel.DataContext = new Model();
        var edit = (TextBox)panel.FindName("Edit");
        var details = (ContentControl)panel.FindName("Details");
        details.ApplyTemplate();
        if (panel.FindName("SelectedColumns") is not DataGrid { Columns.Count: 0 } ||
            panel.FindName("Formatted") is not TextBlock { Text: "" } ||
            panel.FindName("Caption") is not Label { Target: null } ||
            panel.FindName("Results") is not ListBox { HasItems: false, ItemTemplate: null } ||
            edit.IsReadOnly || edit.Text != "" || BindingOperations.IsDataBound(edit, TextBox.TextProperty) ||
            details.Template.FindName("Caption", details) is not TextBlock { Text: "" } ||
            panel.FindName("State") is not ContentControl { Content: null, ContentTemplate: null })
            throw new InvalidOperationException("Editor directives must leave editing and template selection to Native.");
    }

    private static void CheckAsyncAndValidationInSchema()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:tx="urn:typed-xaml"
                        xmlns:probe="clr-namespace:NativeAutoDiscoverySmoke;assembly=NativeAutoDiscoverySmoke">
              <StackPanel.DataContext><probe:EditorAsyncPreviewSource /></StackPanel.DataContext>
              <TextBlock Name="ErrorPositional" Text="{tx:Error SearchQuery}"
                         Visibility="{tx:Visible HasError(SearchQuery), Hidden=True}" />
              <TextBlock Name="ErrorNamed" Text="{tx:Error Path=SearchQuery, FallbackValue=Unavailable}" />
              <Button Name="Save" IsEnabled="{tx:Not HasError(Debounced)}"
                      Visibility="{tx:Visible HasError(Element), ElementName=Debounced}" />
              <TextBlock Name="AsyncResult" Text="{tx:Async LookupTask, FallbackValue=Loading, TargetNullValue=Empty}" />
              <TextBlock Name="AsyncStatus" Text="{tx:Async Path=LookupTask, Status=True}" />
              <TextBox Name="Debounced" Text="{tx:Bind SearchQuery, Mode=TwoWay, Debounce=250}" />
              <TextBlock Name="Stock" Text="{Binding StockValue, ValidatesOnNotifyDataErrors=False}" />
            </StackPanel>
            """;
        var panel = (StackPanel)System.Windows.Markup.XamlReader.Parse(xaml);
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);

        if (panel.FindName("Stock") is not TextBlock { Text: "stock" })
            throw new InvalidOperationException("The schema preview must keep the stock binding active.");
        foreach (var name in new[] { "ErrorPositional", "ErrorNamed", "AsyncResult", "AsyncStatus" })
        {
            var preview = (TextBlock)panel.FindName(name);
            if (preview.Text != string.Empty || preview.Visibility != Visibility.Visible ||
                BindingOperations.IsDataBound(preview, TextBlock.TextProperty) ||
                BindingOperations.IsDataBound(preview, UIElement.VisibilityProperty))
                throw new InvalidOperationException("The editor preview did not preserve the property defaults for " + name + ".");
        }

        var save = (Button)panel.FindName("Save");
        if (!save.IsEnabled || save.Visibility != Visibility.Visible ||
            BindingOperations.IsDataBound(save, UIElement.IsEnabledProperty) ||
            BindingOperations.IsDataBound(save, UIElement.VisibilityProperty))
            throw new InvalidOperationException("The editor must leave control validation to the Native compiler.");
        var editor = (TextBox)panel.FindName("Debounced");
        if (editor.Text != string.Empty || BindingOperations.IsDataBound(editor, TextBox.TextProperty))
            throw new InvalidOperationException("The editor preview installed a live debounce binding.");
        if (panel.DataContext is not EditorAsyncPreviewSource { TypedReads: 0 })
            throw new InvalidOperationException("The editor preview read the authored model, task, or validation errors.");
    }

    private static void CheckBindingTargetsInSchema()
    {
        const string xaml = """
            <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        xmlns:tx="urn:typed-xaml">
              <StackPanel.Resources>
                <Style x:Key="OpacityPreview" TargetType="TextBlock">
                  <Setter Property="Opacity" Value="{tx:Bind TypedOpacity}" />
                </Style>
              </StackPanel.Resources>
              <TextBlock Name="StyleProbe" Style="{StaticResource OpacityPreview}" />
              <TextBlock Name="MultiProbe">
                <TextBlock.Text>
                  <MultiBinding StringFormat="{}{0}: {1}">
                    <tx:Bind Path="TypedValue" Mode="TwoWay" />
                    <Binding Path="StockValue" />
                  </MultiBinding>
                </TextBlock.Text>
              </TextBlock>
              <TextBlock Name="PriorityProbe">
                <TextBlock.Text>
                  <PriorityBinding>
                    <PriorityBinding.Bindings>
                      <tx:Bind Path="TypedValue" Mode="TwoWay" />
                      <Binding Path="StockValue" />
                    </PriorityBinding.Bindings>
                  </PriorityBinding>
                </TextBlock.Text>
              </TextBlock>
            </StackPanel>
            """;
        var panel = (StackPanel)System.Windows.Markup.XamlReader.Parse(xaml);
        var source = new EditorReadProbe();
        panel.DataContext = source;
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        var multi = (TextBlock)panel.FindName("MultiProbe");
        var priority = (TextBlock)panel.FindName("PriorityProbe");
        CheckChildren(BindingOperations.GetMultiBinding(multi, TextBlock.TextProperty)?.Bindings);
        CheckChildren(BindingOperations.GetPriorityBinding(priority, TextBlock.TextProperty)?.Bindings);
        var style = (TextBlock)panel.FindName("StyleProbe");
        var previewBinding = BindingOperations.GetBinding(style, UIElement.OpacityProperty);
        if (style.Opacity != 1 || previewBinding is not (null or Binding { Mode: BindingMode.OneTime, Source: null, Path: null or { Path: "" } }))
            throw new InvalidOperationException("The setter preview did not preserve the dependency-property default.");
        if (source.TypedReads != 0)
            throw new InvalidOperationException("The editor preview evaluated an authored typed getter.");

        const string customSetterXaml = """
            <probe:EditorSetterProbe xmlns:probe="clr-namespace:NativeAutoDiscoverySmoke;assembly=NativeAutoDiscoverySmoke"
                                    xmlns:tx="urn:typed-xaml" Value="{tx:Bind TypedValue}" />
            """;
        if (System.Windows.Markup.XamlReader.Parse(customSetterXaml) is not EditorSetterProbe { Value: 0 })
            throw new InvalidOperationException("A custom CLR property named Value did not keep its typed default.");

        static void CheckChildren(System.Collections.ObjectModel.Collection<BindingBase>? children)
        {
            if (children is not { Count: 2 } ||
                children[0] is not Binding { Mode: BindingMode.OneTime, Source: null, Path: null or { Path: "" } } ||
                children[1] is not Binding { Path.Path: "StockValue" })
                throw new InvalidOperationException("The WPF reader did not preserve the stock child and inert typed preview.");
        }
    }

    private sealed class EditorReadProbe
    {
        public int TypedReads { get; private set; }
        public string TypedValue
        {
            get
            {
                TypedReads++;
                return "typed";
            }
        }

        public double TypedOpacity
        {
            get
            {
                TypedReads++;
                return 0.25;
            }
        }

        public string StockValue => "stock";
    }

    private static void CheckBinding(UserControl view, bool typed)
    {
        var caption = (TextBlock)view.FindName("Caption");
        var binding = BindingOperations.GetBinding(caption, TextBlock.TextProperty);
        if (binding?.Path.Path != (typed ? "(0)" : "Name"))
            throw new InvalidOperationException("Unexpected binding path for " + view.GetType().Name);
        var model = new Model();
        view.DataContext = model;
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        if (caption.Text != "bound") throw new InvalidOperationException("Binding did not reach its WPF target.");
        model.Name = "updated";
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        if (caption.Text != "updated") throw new InvalidOperationException("The live update did not reach its WPF target.");
    }
}
'@ | Set-Content -LiteralPath (Join-Path $source 'Program.cs')

# Shared by dotnet build, restore and msbuild. SDK 8 msbuild requires the
# verbosity value on the same switch.
$restoreOptions = @("-p:RestorePackagesPath=$packages", '-p:RestoreFallbackFolders=',
    '-p:RestoreAdditionalProjectFallbackFolders=', '-p:RestoreAdditionalProjectSources=', '-p:NuGetAudit=false',
    '-v:quiet')
$common = @("-p:RestoreSources=$feed", "-p:RestoreConfigFile=$config") + $restoreOptions
$hostOptions = @()
function Run-DotNet([string]$Step, [string[]]$Arguments) {
    Write-Host $Step
    $log = Join-Path $OutputRoot "$Step.log"
    & dotnet @Arguments *> $log
    if ($LASTEXITCODE -ne 0 -or
        (Select-String -LiteralPath $log -Pattern 'warning (CS9057|CS8032|CS8784|CS8785|AD0001):' -Quiet)) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "$Step failed. See $log"
    }
}

function Build-Phase([string]$Name, [bool]$Typed, [bool]$Restore = $false, [string]$ExpectedTag, [int]$ExpectedSources = 1) {
    $arguments = @('build', $project, '-c', 'Release', '--disable-build-servers', '--artifacts-path', $artifacts) + $common
    if (-not $Restore) { $arguments += '--no-restore' }
    Run-DotNet $Name $arguments
    $publication = Read-WxsgPublication (Join-Path $intermediate 'wxsg')
    $pages = @($publication.Document.SelectNodes('/NativeOutputs/Page'))
    $factories = @($publication.Document.SelectNodes("/NativeOutputs/Source[not(@Kind='BindingSupport')]"))
    if ($Typed) {
        $prepared = @($pages | ForEach-Object { $_.GetAttribute('TargetPath') } | Sort-Object)
        if (($prepared -join ',') -cne 'DiscoveredView.xaml,Theme.xaml' -or
            @($pages | Where-Object { $_.GetAttribute('NamespaceOnly') -ceq 'true' -and
                    $_.GetAttribute('TargetPath') -ceq 'Theme.xaml' }).Count -ne 1 -or $factories.Count -ne $ExpectedSources) {
            throw 'Expected one prepared classed view and one namespace-only dictionary.'
        }
    } elseif ($pages.Count -ne 0 -or $publication.Document.SelectNodes('/NativeOutputs/Source').Count -ne 0) {
        throw 'Expected an empty Native publication.'
    }
    $mode = if ($Typed) { 'typed' } else { 'classic' }
    $application = Join-Path $artifacts 'bin/NativeAutoDiscoverySmoke/release/NativeAutoDiscoverySmoke.dll'
    $extraAssemblies = @(Get-ChildItem -LiteralPath (Split-Path $application) -Filter '*.dll' -Recurse -File |
        Where-Object FullName -ine $application)
    if ($extraAssemblies.Count) { throw 'The package-only application has unexpected runtime assemblies.' }
    $runtimeArguments = @($application, $mode)
    if ($ExpectedTag) { $runtimeArguments += $ExpectedTag }
    Run-DotNet "$Name-runtime" $runtimeArguments
    return $publication
}

function Assert-DesignTimeSelection([string]$Step, [bool]$Selected, [string]$File = $view, [string]$Kind = 'Page') {
    $selectedItems = "_WxsgNativeDesignTime$Kind"
    Run-DotNet $Step @('msbuild', $project, '-nologo', '-v:quiet', '-nr:false', "-p:ArtifactsPath=$artifacts",
        '-p:UseArtifactsOutput=true', '-p:Configuration=Release', '-p:DesignTimeBuild=true', '-p:SkipCompilerExecution=true',
        '-t:_WxsgSelectNativeDesignTimeXaml', "-getItem:$selectedItems,Page,AdditionalFiles")
    $items = (Get-Content -LiteralPath (Join-Path $OutputRoot "$Step.log") -Raw | ConvertFrom-Json).Items
    $nativeCount = @($items.$selectedItems | Where-Object FullPath -eq $File).Count
    $stockCount = @($items.Page | Where-Object FullPath -eq $File).Count
    $editorCount = @($items.AdditionalFiles | Where-Object {
        $_.FullPath -eq $File -and $_.SourceItemGroup -ceq "WxsgNative$Kind"
    }).Count
    if ($nativeCount -ne [int]$Selected -or $stockCount -ne [int](-not $Selected) -or $editorCount -ne $nativeCount) {
        throw "Unexpected Native design-time selection of $File in $Step."
    }
}

function Test-RuntimeXamlSourceInfo {
    Run-DotNet 'xaml-source-info-build' (@('build', $project, '-c', 'Debug', '--no-restore',
        '--disable-build-servers', '--artifacts-path', $artifacts) + $common)
    $application = Join-Path $artifacts 'bin/NativeAutoDiscoverySmoke/debug/NativeAutoDiscoverySmoke.dll'
    $previousSourceInfo = $env:ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO
    try {
        $env:ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO = '1'
        Run-DotNet 'xaml-source-info-runtime' @($application, 'source-info', (Join-Path $source 'StockView.xaml'), $view)
    } finally {
        $env:ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO = $previousSourceInfo
    }
}

function Get-PeMachine([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try { $pe.PEHeaders.CoffHeader.Machine.ToString() }
        finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}

function Test-SingleFile([string]$RuntimeIdentifier, [string]$Machine, [string]$Architecture) {
    $bundle = Join-Path $OutputRoot 'single-file'
    $launchDirectory = Join-Path $OutputRoot 'single-file-launch'
    $publishArtifacts = Join-Path $OutputRoot 'single-file-artifacts'
    $publishConfig = Join-Path $OutputRoot 'SingleFile.NuGet.Config'
    # The SDK restores ILLink and runtime packs for single-file analysis. Keep the
    # tested package mapped exclusively to the verified local feed.
    [xml]$publishSources = @'
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSourceMapping>
    <packageSource key="candidate"><package pattern="" /></packageSource>
    <packageSource key="nuget.org">
      <package pattern="Microsoft.NET.ILLink.Tasks" />
      <package pattern="Microsoft.NETCore.App.Runtime.win-*" />
      <package pattern="Microsoft.WindowsDesktop.App.Runtime.win-*" />
      <package pattern="Microsoft.AspNetCore.App.Runtime.win-*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
'@
    $publishSources.SelectSingleNode('/configuration/packageSources/add[@key="candidate"]').SetAttribute('value', $feed)
    $publishSources.SelectSingleNode('/configuration/packageSourceMapping/packageSource[@key="candidate"]/package').SetAttribute('pattern', $packageId)
    $publishSources.Save($publishConfig)
    Run-DotNet 'single-file-publish' (@('publish', $project, '-c', 'Release', '-r', $RuntimeIdentifier, '--self-contained', 'false',
        '--disable-build-servers', '--artifacts-path', $publishArtifacts, '-o', $bundle,
        '-p:PublishSingleFile=true', '-p:UseAppHost=true', '-p:DebugType=embedded',
        "-p:RestoreConfigFile=$publishConfig") + $restoreOptions + $hostOptions)

    $executable = Join-Path $bundle 'NativeAutoDiscoverySmoke.exe'
    $files = @(Get-ChildItem -LiteralPath $bundle -Recurse -Force -File)
    if ($files.Count -ne 1 -or $files[0].FullName -ine $executable) {
        throw 'Expected only the WPF application executable in the single-file publish directory.'
    }

    $bundleMachine = Get-PeMachine $executable
    if ($bundleMachine -cne $Machine) {
        throw "The single-file app for $RuntimeIdentifier has machine $bundleMachine. Expected $Machine."
    }

    $log = Join-Path $OutputRoot 'single-file-runtime.log'
    New-Item -ItemType Directory -Path $launchDirectory | Out-Null
    $previousArchitecture = $env:TYPED_XAML_TEST_HOST_ARCHITECTURE
    Push-Location $launchDirectory
    try {
        $env:TYPED_XAML_TEST_HOST_ARCHITECTURE = $Architecture
        & $executable typed *> $log
        $exitCode = $LASTEXITCODE
    } finally {
        $env:TYPED_XAML_TEST_HOST_ARCHITECTURE = $previousArchitecture
        Pop-Location
    }
    if ($exitCode -ne 0) {
        Get-Content -LiteralPath $log -Tail 35 | Write-Host
        throw "The single-file WPF application failed with exit code $exitCode. See $log."
    }
    Write-Host "Native single-file smoke: the $targetFramework WPF executable ran its typed binding and resource checks."
}

function Test-EditorSchema {
    $schemaName = 'TypedXaml.Wpf.DesignTime'
    $schemaFile = "$schemaName.dll"
    $expected = Join-Path $packages "$($packageId.ToLowerInvariant())/$($version.ToLowerInvariant())/tools/design-time/net8.0-windows/$schemaFile"
    $buildFolder = Join-Path $artifacts 'bin/NativeAutoDiscoverySmoke/release'
    $entry = Join-Path $buildFolder 'NativeAutoDiscoverySmoke.dll'
    if ((Test-Path -LiteralPath (Join-Path $buildFolder $schemaFile)) -or
        (Select-String -LiteralPath (Join-Path $buildFolder 'NativeAutoDiscoverySmoke.deps.json') -SimpleMatch $schemaName -Quiet)) {
        throw 'The design-time schema leaked into the normal application outputs.'
    }

    $references = @('msbuild', $project, '-nologo', '-v:quiet', "-p:ArtifactsPath=$artifacts",
        '-p:UseArtifactsOutput=true', '-p:Configuration=Release', '-t:ResolveAssemblyReferences',
        '-getItem:ReferencePath,ReferenceCopyLocalPaths')
    $designTime = @('-p:DesignTimeBuild=true', '-p:SkipCompilerExecution=true')
    $cases = @(
        @{ Name = 'normal'; Options = @(); Expected = 0 },
        @{ Name = 'design-time'; Options = $designTime; Expected = 1 },
        @{ Name = 'disabled'; Options = $designTime + '-p:TypedXamlEnabled=false'; Expected = 0 },
        @{ Name = 'building-project'; Options = $designTime + '-p:BuildingProject=true'; Expected = 0 })
    foreach ($case in $cases) {
        $step = 'editor-schema-' + $case.Name
        Run-DotNet $step ($references + $case.Options)
        $items = (Get-Content -LiteralPath (Join-Path $OutputRoot "$step.log") -Raw | ConvertFrom-Json).Items
        $schema = @($items.ReferencePath | Where-Object Filename -eq $schemaName)
        if ($schema.Count -ne $case.Expected -or
            @($items.ReferenceCopyLocalPaths | Where-Object Filename -eq $schemaName).Count -ne 0) {
            throw "Unexpected editor schema reference or copy-local membership in $($case.Name)."
        }
        if ($case.Expected -eq 1 -and ($schema[0].FullPath -ine $expected -or
                !(Test-Path -LiteralPath ([IO.Path]::ChangeExtension($expected, '.xml')) -PathType Leaf))) {
            throw 'Design-time resolution did not use the packaged schema and adjacent XML docs.'
        }
    }
    Run-DotNet 'editor-schema-wpf-reader' @($entry, 'schema', $expected)
}

function Test-PackageIsolation {
    $dependent = Join-Path $OutputRoot 'dependent'
    New-Item -ItemType Directory -Path $dependent | Out-Null
    $dependentProject = Join-Path $dependent 'NativePackageDependent.csproj'
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$targetFramework</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../source/NativeAutoDiscoverySmoke.csproj" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $dependentProject

    $artifactOptions = @("-p:ArtifactsPath=$artifacts", '-p:UseArtifactsOutput=true')
    Run-DotNet 'package-isolation-restore' (@('restore', $dependentProject) + $artifactOptions + $common)
    $evaluationOptions = $artifactOptions + @('-nologo', '-v:quiet',
        '-p:Configuration=Release', '-t:ResolvePackageAssets',
        '-getProperty:TypedXamlEnabled,TypedXamlBackend', '-getItem:Analyzer,ResolvedAnalyzers')
    Run-DotNet 'package-isolation-direct' (@('msbuild', $project) + $evaluationOptions)
    Run-DotNet 'package-isolation-dependent' (@('msbuild', $dependentProject) + $evaluationOptions)

    $direct = Get-Content -LiteralPath (Join-Path $OutputRoot 'package-isolation-direct.log') -Raw | ConvertFrom-Json
    $indirect = Get-Content -LiteralPath (Join-Path $OutputRoot 'package-isolation-dependent.log') -Raw | ConvertFrom-Json
    $generatorPattern = '*TypedXaml.Wpf.Generator.dll'
    $directAnalyzers = @($direct.Items.Analyzer) + @($direct.Items.ResolvedAnalyzers)
    $indirectAnalyzers = @($indirect.Items.Analyzer) + @($indirect.Items.ResolvedAnalyzers)
    if ($direct.Properties.TypedXamlEnabled -cne 'true' -or
        @($directAnalyzers | Where-Object Identity -like $generatorPattern).Count -ne 1) {
        throw 'The project with a direct package reference did not activate Typed XAML and load its analyzer exactly once.'
    }
    if ($indirect.Properties.TypedXamlEnabled -or $indirect.Properties.TypedXamlBackend -or
        @($indirectAnalyzers | Where-Object Identity -like $generatorPattern).Count -ne 0) {
        throw 'A project that only references the Typed XAML project activated its targets or analyzer.'
    }
    Run-DotNet 'package-isolation-dependent-schema' @('msbuild', $dependentProject, '-nologo', '-v:quiet',
        "-p:ArtifactsPath=$artifacts", '-p:UseArtifactsOutput=true', '-p:Configuration=Release',
        '-p:DesignTimeBuild=true', '-p:SkipCompilerExecution=true', '-p:BuildProjectReferences=false',
        '-t:ResolveAssemblyReferences', '-getItem:ReferencePath')
    $dependencies = (Get-Content -LiteralPath (Join-Path $OutputRoot 'package-isolation-dependent-schema.log') -Raw | ConvertFrom-Json).Items.ReferencePath
    if (@($dependencies | Where-Object Filename -eq 'TypedXaml.Wpf.DesignTime').Count -ne 0) {
        throw 'An indirect consumer resolved the Typed XAML design-time schema.'
    }
    Write-Host 'Package isolation smoke: direct tooling active and absent from the indirect consumer.'
}

$environmentNames = @('TEMP','TMP','NUGET_PACKAGES','NUGET_HTTP_CACHE_PATH','NUGET_PLUGINS_CACHE_PATH',
    'NUGET_SCRATCH','DOTNET_CLI_HOME','DOTNET_ADD_GLOBAL_TOOLS_TO_PATH','DOTNET_GENERATE_ASPNET_CERTIFICATE','MSBUILDDISABLENODEREUSE','TYPED_XAML_TEST_HOST_ARCHITECTURE')
$previous = @{}
foreach ($name in $environmentNames) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
Push-Location $source
try {
    $env:TEMP = $temp
    $env:TMP = $temp
    $env:NUGET_PACKAGES = $packages
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $OutputRoot 'http-cache'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $OutputRoot 'plugin-cache'
    $env:NUGET_SCRATCH = Join-Path $OutputRoot 'nuget-scratch'
    $env:DOTNET_CLI_HOME = Join-Path $OutputRoot 'dotnet-home'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:MSBUILDDISABLENODEREUSE = '1'
    Run-DotNet 'sdk' @('--version')
    $env:TYPED_XAML_TEST_HOST_ARCHITECTURE = $ExpectedHostArchitecture
    if ($ExpectedHostArchitecture -or $IncludeSingleFile) {
        $dotnetHost = [IO.Path]::GetFullPath((Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source)
        $machine = Get-PeMachine $dotnetHost
        $architecture = switch ($machine) {
            'Amd64' { 'X64' }
            'Arm64' { 'Arm64' }
            default { throw "The dotnet host at $dotnetHost has unsupported machine $machine." }
        }
        if ($ExpectedHostArchitecture -and $architecture -cne $ExpectedHostArchitecture) {
            throw "The dotnet host at $dotnetHost has architecture $architecture. Expected $ExpectedHostArchitecture."
        }
    }
    if ($ExpectedHostArchitecture) {
        $portableCompiler = Join-Path $installedPackage 'buildTransitive/native/net8.0/TypedXaml.Wpf.Compiler.dll'
        $hostOptions = @("-p:DotNetHostPath=$dotnetHost","-p:ExpectedPortableCompiler=$portableCompiler")
        $common += $hostOptions
    }
    $typed = Build-Phase '01-package-only' $true -Restore $true
    # A project upgrading from the previous package may still use its old settings.
    # Inspect their effective values after targets have run, including generator exclusions.
    $settings = @{
        TypedXamlCompilerTimeoutSeconds = '87'; TypedXamlMappingTimeoutSeconds = '12'
        TypedXamlReadyToRun = 'false'; TypedXamlSkipGenerators = 'Example.dll'; TypedXamlReuseCompilerProcess = 'true'
    }
    Run-DotNet '01-upgrade-settings' (@('msbuild', $project, '-nologo', '-nr:false', '-t:PrepareForBuild',
        "-p:ArtifactsPath=$artifacts", '-p:UseArtifactsOutput=true', '-p:Configuration=Release',
        '-p:TypedXamlBackend=Native', '-p:TypedXamlNativeTimeoutSeconds=87', '-p:TypedXamlNativeMappingTimeoutSeconds=12',
        '-p:TypedXamlNativeReadyToRun=false', '-p:TypedXamlNativeSkipPeerAssemblies=Example.dll',
        '-p:TypedXamlNativeReuseCompilerProcess=true', ('-getProperty:' + ($settings.Keys -join ','))) + $common)
    $effective = (Get-Content (Join-Path $OutputRoot '01-upgrade-settings.log') -Raw | ConvertFrom-Json).Properties
    foreach ($key in $settings.Keys) {
        if ($effective.$key -ne $settings[$key]) { throw "Expected $key=$($settings[$key]) after upgrading settings." }
    }
    $assets = Get-Content -LiteralPath (Join-Path $artifacts 'obj/NativeAutoDiscoverySmoke/project.assets.json') -Raw | ConvertFrom-Json
    $packageFolders = @($assets.packageFolders.PSObject.Properties.Name)
    if ($assets.libraries.PSObject.Properties.Name -notcontains "$packageId/$version" -or
        $packageFolders.Count -ne 1 -or [IO.Path]::GetFullPath($packageFolders[0]).TrimEnd('\','/') -ine $packages) {
        throw 'The smoke project did not resolve the verified package from its isolated cache.'
    }
    Test-EditorSchema
    Test-RuntimeXamlSourceInfo
    if ($IncludePackageIsolation) { Test-PackageIsolation }
    if ($IncludeSingleFile) {
        $singleFileRuntimeIdentifier = 'win-' + $architecture.ToLowerInvariant()
        Test-SingleFile -RuntimeIdentifier $singleFileRuntimeIdentifier -Machine $machine -Architecture $architecture
    }

    $baseProjectXml = [IO.File]::ReadAllText($project)
    try {
        $namespaceProject = $baseProjectXml.Replace('</PropertyGroup>',
            '<TypedXamlGlobalXmlnsPrefixes>model=clr-namespace:NativeAutoDiscoverySmoke</TypedXamlGlobalXmlnsPrefixes></PropertyGroup>')
        [IO.File]::WriteAllText($project, $namespaceProject)
        $typedView.Replace(' xmlns:local="clr-namespace:NativeAutoDiscoverySmoke"', '').Replace('local:Model', 'model:Model') |
            Set-Content -LiteralPath $view
        $typed = Build-Phase '01-project-namespace-prefix' $true
        $scopedProject = $namespaceProject.Replace('model=clr-namespace:NativeAutoDiscoverySmoke</', 'model=clr-namespace:NativeAutoDiscoverySmoke;tx=urn:typed-xaml</')
        [IO.File]::WriteAllText($project, $scopedProject)
        $projectAliasView = $typedView.Replace('xmlns:tx="urn:typed-xaml"', '').
            Replace(' xmlns:local="clr-namespace:NativeAutoDiscoverySmoke"', '').Replace('local:Model', 'model:Model')
        [IO.File]::WriteAllText($view, $projectAliasView)
        $typed = Build-Phase '01-project-typed-alias' $true

        $authoredTheme = [IO.File]::ReadAllText($theme)
        try {
            $clrTheme = $classicDictionary.Replace('<ResourceDictionary ',
                '<pf:ResourceDictionary xmlns:pf="clr-namespace:System.Windows;assembly=PresentationFramework" ').
                Replace('</ResourceDictionary>', '</pf:ResourceDictionary>')
            [IO.File]::WriteAllText($theme, $clrTheme)
            Assert-DesignTimeSelection '01-clr-dictionary-unmarked-design-time' $false -File $theme -Kind ResourceDictionary

            $markedTheme = $clrTheme.Replace('<pf:ResourceDictionary ', '<pf:ResourceDictionary tx:ResourceKeys.Class="NativeAutoDiscoverySmoke.ThemeKeys" ')
            [IO.File]::WriteAllText($theme, $markedTheme)
            Assert-DesignTimeSelection '01-clr-dictionary-marked-design-time' $true -File $theme -Kind ResourceDictionary

            $keyView = $projectAliasView.Replace('x:Class=', 'xmlns:app="urn:auto-discovery-app" Tag="{x:Static app:ThemeKeys.Accent}" x:Class=')
            [IO.File]::WriteAllText($view, $keyView)
            $typed = Build-Phase '01-mapped-resource-key' $true -ExpectedTag 'Accent' -ExpectedSources 2
            [IO.File]::WriteAllText($view, $projectAliasView)

            [IO.File]::WriteAllText($theme, $markedTheme.Replace('assembly=PresentationFramework', 'assembly=Foreign'))
            Assert-DesignTimeSelection '01-clr-dictionary-foreign-design-time' $false -File $theme -Kind ResourceDictionary
        } finally {
            [IO.File]::WriteAllText($theme, $authoredTheme)
        }

        $scopeOnlyView = $classicView.Replace('x:Class=', 'tx:Scope.DataType="model:Model" x:Class=')
        [IO.File]::WriteAllText($view, $scopeOnlyView)
        Assert-DesignTimeSelection '01-project-alias-scope-design-time' $true

        $caption = '<TextBlock x:Name="Caption" Text="{Binding Name}" />'
        $stockLookalikes = @'
<StackPanel>
    <TextBlock xmlns:tx="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Text="{tx:Binding Name}" />
    <TextBlock xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
               xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d"
               d:Text="{tx:Bind Name}" />
    <TextBlock xmlns:notes="urn:fixture-notes"
               xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="notes"
               notes:Sample="{tx:Bind Name}" />
    <d:DesignPreview xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                     xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d">
      <TextBlock Text="{tx:Bind Name}" />
    </d:DesignPreview>
    <notes:Metadata xmlns:notes="urn:fixture-notes"
                    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="notes">
      <TextBlock Text="{tx:Bind Name}" />
    </notes:Metadata>
    <TextBlock Text="{}{tx:Bind Name}" />
    <TextBlock Text=" {tx:Bind Name}" />
    <TextBlock Text="{Binding Source='sample {tx:Bind Name}'}" />
  </StackPanel>
'@
        $stockAliasView = $classicView.Replace($caption, $stockLookalikes)
        [IO.File]::WriteAllText($view, $stockAliasView)
        Assert-DesignTimeSelection '01-project-alias-stock-design-time' $false

        $processContentView = $classicView.Replace($caption, @'
<notes:Metadata xmlns:notes="urn:fixture-notes"
                xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                mc:Ignorable="notes" mc:ProcessContent="notes:Metadata">
    <TextBlock x:DataType="model:Model" Text="{Binding Name}" />
  </notes:Metadata>
'@)
        [IO.File]::WriteAllText($view, $processContentView)
        Assert-DesignTimeSelection '01-project-alias-existing-process-content-design-time' $true

        # The local stock alias has ended by the time a following sibling uses the project alias.
        $directOnlyView = $stockAliasView.Replace('</StackPanel>', '<TextBlock Text="{tx:Bind Name}" /></StackPanel>')
        [IO.File]::WriteAllText($view, $directOnlyView)
        Assert-DesignTimeSelection '01-project-alias-direct-design-time' $true

        [IO.File]::WriteAllText($project, $scopedProject.Replace('</Project>',
            '<ItemGroup><Page Update="DiscoveredView.xaml" TypedXamlCompile="false" /></ItemGroup></Project>'))
        Assert-DesignTimeSelection '01-project-alias-opt-out-design-time' $false
        [IO.File]::WriteAllText($project, $scopedProject)

        # The designer-safe scope annotation is the only local Typed XAML signal.
        $typedView.Replace('xmlns:tx="urn:typed-xaml"', 'xmlns:compiler="urn:typed-xaml:scope" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="compiler"').
            Replace('tx:Scope.DataType=', 'compiler:DataType=') | Set-Content -LiteralPath $view
        $typed = Build-Phase '01-designer-safe-scope' $true
    } finally {
        [IO.File]::WriteAllText($project, $baseProjectXml)
    }

    $classicView | Set-Content -LiteralPath $view
    $classicDictionary | Set-Content -LiteralPath $theme
    $empty = Build-Phase '02-remove-last-signal' $false
    $obsolete = @($typed.Document.SelectNodes('/NativeOutputs/Page | /NativeOutputs/Source') |
        Where-Object { Test-Path -LiteralPath $_.GetAttribute('Path') })
    if ($obsolete.Count -ne 0) { throw 'Old prepared XAML or generated binding sources survived empty selection.' }
    if ($empty.Version -ne 2 -or $empty.DependencyFiles.Count -ne 2) {
        throw 'An empty Native publication must own only its context inputs and carrier.'
    }
    $emptyFiles = @(Get-Item -LiteralPath @($empty.ManifestPath, $empty.InputsPath, $empty.ContextPath) | ForEach-Object {
        [pscustomobject]@{ Path = $_.FullName; UtcTicks = $_.LastWriteTimeUtc.Ticks; SHA256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
    })
    $stockViewBytes = [IO.File]::ReadAllBytes($view)
    $stockViewTime = [IO.File]::GetLastWriteTimeUtc($view)
    $encoding = [Text.UTF8Encoding]::new($false, $true)
    $stockXaml = $encoding.GetString($stockViewBytes)
    $stockTag = 'stock edit'
    $rootTag = '<UserControl x:Class="NativeAutoDiscoverySmoke.DiscoveredView"'
    if ([regex]::Matches($stockXaml, [regex]::Escape($rootTag)).Count -ne 1) { throw 'Expected one stock view root.' }
    try {
        $editedXaml = $stockXaml.Replace($rootTag, $rootTag + ' Tag="' + $stockTag + '"')
        [IO.File]::WriteAllBytes($view, $encoding.GetBytes($editedXaml))
        $afterEdit = Build-Phase '02-stock-content-edit' $false -ExpectedTag $stockTag
        if ($afterEdit.InputSignature -cne $empty.InputSignature -or $afterEdit.ManifestPath -cne $empty.ManifestPath -or
            $afterEdit.InputsPath -cne $empty.InputsPath -or $afterEdit.ContextPath -cne $empty.ContextPath -or
            ($afterEdit.RecordPaths -join '|') -cne ($empty.RecordPaths -join '|')) {
            throw 'Editing only a stock view changed the empty Native publication identity.'
        }
        foreach ($file in $emptyFiles) {
            if ([IO.File]::GetLastWriteTimeUtc($file.Path).Ticks -ne $file.UtcTicks -or
                (Get-FileHash -LiteralPath $file.Path).Hash -cne $file.SHA256) {
                throw "Editing only a stock view changed $($file.Path)."
            }
        }
    } finally {
        [IO.File]::WriteAllBytes($view, $stockViewBytes)
        [IO.File]::SetLastWriteTimeUtc($view, $stockViewTime)
    }

    # The Native compiler owns ordinary Binding validation, including builds without Roslyn analyzers.
    $misspelled = $typedView.Replace('{tx:Bind TypedName, Mode=OneWay}', '{Binding TypedNmae}')
    [IO.File]::WriteAllText($view, $misspelled)
    Run-DotNet '03-validate-without-analyzers' (@('build', $project, '-c', 'Release', '--disable-build-servers',
        '--artifacts-path', $artifacts, '--no-restore', '-p:TypedXamlValidateBindings=true',
        '-p:RunAnalyzers=false', '-p:RunAnalyzersDuringBuild=false') + $common)
    if (!(Select-String -LiteralPath (Join-Path $OutputRoot '03-validate-without-analyzers.log') `
        -Pattern 'DiscoveredView\.xaml\(.+warning TX0210:.*TypedNmae' -Quiet)) {
        throw 'Native did not report the misspelled Binding path with Roslyn analyzers disabled.'
    }

    # Keep a real namespace signal while leaving the view valid for stock WPF.
    $markerView | Set-Content -LiteralPath $view
    $override = @'
  <ItemGroup>
    <Page Update="DiscoveredView.xaml" TypedXamlCompile="false" />
  </ItemGroup>
</Project>
'@
    $projectXml = $baseProjectXml.Replace('</Project>', $override)
    [IO.File]::WriteAllText($project, $projectXml)
    $null = Build-Phase '03-explicit-opt-out' $false

    $legacyFixtures = @(
        @{
            Name = '03-retired-sourcegen'
            Project = $projectXml.Replace('</PropertyGroup>', '<TypedXamlBackend>SourceGen</TypedXamlBackend></PropertyGroup>')
            Diagnostic = 'error TX0317: TypedXaml.Wpf removed the SourceGen backend'
        },
        @{
            Name = '03-retired-resource-merging'
            Project = $projectXml.Replace('</PropertyGroup>', '<TypedXamlAutoMergeClasslessResources>true</TypedXamlAutoMergeClasslessResources></PropertyGroup>')
            Diagnostic = 'error TX0317: Remove SourceGen-only options'
        },
        @{
            Name = '03-conflicting-compiler-settings'
            Project = $projectXml.Replace('</PropertyGroup>', '<TypedXamlNativeTimeoutSeconds>30</TypedXamlNativeTimeoutSeconds><TypedXamlCompilerTimeoutSeconds>90</TypedXamlCompilerTimeoutSeconds></PropertyGroup>')
            Diagnostic = 'error TX0302: Conflicting settings: TypedXamlNativeTimeoutSeconds and TypedXamlCompilerTimeoutSeconds'
        },
        @{
            Name = '03-unknown-backend'
            Project = $projectXml.Replace('</PropertyGroup>', '<TypedXamlBackend>Typo</TypedXamlBackend></PropertyGroup>')
            Diagnostic = 'error TX0304: TypedXamlBackend only accepts Native'
        },
        @{
            Name = '03-legacy-project-setting'
            Project = $projectXml.Replace('</PropertyGroup>', '    <WpfXsgEnabled>false</WpfXsgEnabled>' + [Environment]::NewLine + '  </PropertyGroup>')
            Diagnostic = 'error TX0302: Replace WpfXsg* project settings'
        },
        @{
            Name = '03-legacy-peer-generator-setting'
            Project = $projectXml.Replace('</PropertyGroup>', '<WpfXsgNativeSkipPeerAssemblies>One.dll;Two.dll</WpfXsgNativeSkipPeerAssemblies></PropertyGroup>')
            Diagnostic = 'error TX0302: Replace WpfXsgNativeSkipPeerAssemblies with TypedXamlSkipGenerators and separate assembly filenames with commas.'
        },
        @{
            Name = '03-legacy-compiler-switch'
            Project = $projectXml.Replace('</PropertyGroup>', '<XamlSourceGenEnabled>true</XamlSourceGenEnabled></PropertyGroup>')
            Diagnostic = 'error TX0302: Replace XamlSourceGenEnabled with TypedXamlEnabled and remove XamlSourceGenBackend.'
        },
        @{
            Name = '03-legacy-parser-setting'
            Project = $projectXml.Replace('</PropertyGroup>', '<AvaloniaSourceGenInferClassFromPath>true</AvaloniaSourceGenInferClassFromPath></PropertyGroup>')
            Diagnostic = 'error TX0302: Remove AvaloniaSourceGenInferClassFromPath and declare x:Class'
        },
        @{
            Name = '03-legacy-prefixes'
            Project = $projectXml.Replace('</PropertyGroup>', '<AvaloniaSourceGenGlobalXmlnsPrefixes>old=clr-namespace:Old</AvaloniaSourceGenGlobalXmlnsPrefixes></PropertyGroup>')
            Diagnostic = 'error TX0302: Use TypedXamlGlobalXmlnsPrefixes'
        },
        @{
            Name = '03-legacy-page-setting'
            Project = $projectXml.Replace('TypedXamlCompile="false"', 'WpfXsgCompile="false"')
            Diagnostic = 'error TX0302: Replace WpfXsgCompile item metadata'
        }
    )
    try {
        foreach ($fixture in $legacyFixtures) {
            [IO.File]::WriteAllText($project, $fixture.Project)
            $log = Join-Path $OutputRoot "$($fixture.Name).log"
            & dotnet @(@('build', $project, '-c', 'Release', '--disable-build-servers', '--artifacts-path', $artifacts, '--no-restore') + $common) *> $log
            if ($LASTEXITCODE -eq 0 -or !(Select-String -LiteralPath $log -SimpleMatch $fixture.Diagnostic -Quiet)) {
                Get-Content -LiteralPath $log -Tail 20 | Write-Host
                throw "Expected a migration diagnostic for $($fixture.Name)."
            }
        }
    } finally {
        [IO.File]::WriteAllText($project, $projectXml)
    }

    try {
        $disabled = $projectXml.Replace('</PropertyGroup>',
            '<TypedXamlEnabled>false</TypedXamlEnabled><XamlSourceGenEnabled>true</XamlSourceGenEnabled><AvaloniaSourceGenGlobalXmlnsPrefixes>peer=clr-namespace:Peer</AvaloniaSourceGenGlobalXmlnsPrefixes></PropertyGroup>')
        [IO.File]::WriteAllText($project, $disabled)
        Run-DotNet '03-disabled-with-peer-settings' (@('build', $project, '-c', 'Release', '--disable-build-servers',
            '--artifacts-path', $artifacts, '--no-restore') + $common)
        Run-DotNet '03-disabled-with-peer-settings-runtime' @(
            (Join-Path $artifacts 'bin/NativeAutoDiscoverySmoke/release/NativeAutoDiscoverySmoke.dll'), 'classic')
    } finally {
        [IO.File]::WriteAllText($project, $projectXml)
    }

    # The retired URI alone must route to the authored migration diagnostic.
    try {
        [IO.File]::WriteAllText($project, $baseProjectXml)
        $retiredNamespaces = [ordered]@{
            '03-legacy-namespace' = 'urn:wxsg'
            '03-conditional-legacy-namespace' = "urn:wxsg?ApiInformation.IsTypePresent('System.Windows.Controls.TextBlock')"
        }
        foreach ($scenario in $retiredNamespaces.GetEnumerator()) {
            $markerView.Replace('urn:typed-xaml', $scenario.Value).Replace('{Binding Name}', '{tx:Bind Name}') |
                Set-Content -LiteralPath $view
            $legacyNamespaceLog = Join-Path $OutputRoot "$($scenario.Key).log"
            & dotnet @(@('build', $project, '-c', 'Release', '--disable-build-servers', '--artifacts-path', $artifacts, '--no-restore') + $common) *> $legacyNamespaceLog
            if ($LASTEXITCODE -eq 0 -or !(Select-String -LiteralPath $legacyNamespaceLog -Pattern 'DiscoveredView\.xaml\(\d+,\d+\): error TX0229:.*urn:typed-xaml' -Quiet)) {
                Get-Content -LiteralPath $legacyNamespaceLog -Tail 20 | Write-Host
                throw "The retired XAML namespace did not produce a migration diagnostic for $($scenario.Key)."
            }
        }
    } finally {
        [IO.File]::WriteAllText($project, $projectXml)
        $markerView | Set-Content -LiteralPath $view
    }

    # No selected pages should leave a stock designer's immutable paths alone.
    $stockPaths = @("-p:IntermediateOutputPath=$intermediate\", "-p:GeneratedMSBuildEditorConfigFile=$intermediate\Stock.editorconfig")
    Run-DotNet '04-stock-design-time' (@('msbuild', $project, '-nologo', '-v:quiet', "-p:ArtifactsPath=$artifacts",
        '-p:UseArtifactsOutput=true', '-p:Configuration=Release', '-p:DesignTimeBuild=true',
        '-p:SkipCompilerExecution=true', '-t:_WxsgSelectNativeDesignTimeXaml;_WxsgScopeNativeDesignTimeMarkupOutput') + $stockPaths)

    [IO.File]::WriteAllText($project, $projectXml.Replace('TypedXamlCompile="false"', 'TypedXamlCompile="true"'))
    $markerView.Replace('<TextBlock x:Name=', '<TextBlock x:DataType="local:Model" xmlns:local="clr-namespace:NativeAutoDiscoverySmoke" x:Name=').
        Replace('{Binding Name}', '{tx:Bind MissingMember}') | Set-Content -LiteralPath $view
    $invalidLog = Join-Path $OutputRoot '05-typed-diagnostic.log'
    & dotnet @(@('build', $project, '-c', 'Release', '--disable-build-servers', '--artifacts-path', $artifacts, '--no-restore') + $common) *> $invalidLog
    if ($LASTEXITCODE -eq 0 -or !(Select-String -LiteralPath $invalidLog -Pattern 'DiscoveredView\.xaml\(\d+,\d+\): error TX0215:.*MissingMember' -Quiet)) {
        Get-Content -LiteralPath $invalidLog -Tail 20 | Write-Host
        throw 'An invalid typed binding did not produce TX0215 at the authored view.'
    }
    $invalidSpacing = $markerView.Replace('<TextBlock x:Name="Caption" Text="{Binding Name}" />',
        '<StackPanel tx:Spacing="-1"><TextBlock x:Name="Caption" Text="{Binding Name}" /></StackPanel>')
    $offset = $invalidSpacing.IndexOf('tx:Spacing', [StringComparison]::Ordinal)
    if ($offset -lt 0) { throw 'The invalid spacing fixture did not match the view.' }
    $prefix = $invalidSpacing.Substring(0, $offset)
    $line = [regex]::Matches($prefix, '\n').Count + 1
    $column = $offset - $prefix.LastIndexOf([char]10)
    $invalidSpacing | Set-Content -LiteralPath $view
    $spacingLog = Join-Path $OutputRoot '05-invalid-spacing.log'
    & dotnet @(@('build', $project, '-c', 'Release', '--disable-build-servers', '--artifacts-path', $artifacts, '--no-restore') + $common) *> $spacingLog
    $expectedSpacing = "DiscoveredView\.xaml\($line,$column\): error TX0226:.*finite nonnegative length"
    if ($LASTEXITCODE -eq 0 -or !(Select-String -LiteralPath $spacingLog -Pattern $expectedSpacing -Quiet)) {
        Get-Content -LiteralPath $spacingLog -Tail 20 | Write-Host
        throw 'Invalid StackPanel spacing did not produce TX0226 at the authored attribute.'
    }
    $typedView | Set-Content -LiteralPath $view
    $identityProbe = @'
  <Import Project="Identity.props" />
  <Target Name="CaptureTemporaryAssemblyIdentity" AfterTargets="CoreCompile"
          Condition="'$(_TargetAssemblyProjectName)' != ''">
    <Copy SourceFiles="@(IntermediateAssembly)"
          DestinationFiles="$(MSBuildProjectDirectory)/../temporary-identity.dll" />
  </Target>
</Project>
'@
    # A real project name may contain the same token as WPF's generated project.
    $identityProjectName = 'NativeAutoDiscovery_wpftmp_Smoke'
    $identityProject = Join-Path $source "$identityProjectName.csproj"
    Move-Item -LiteralPath $project -Destination $identityProject
    [IO.File]::WriteAllText($identityProject, $projectXml.Replace('TypedXamlCompile="false"', 'TypedXamlCompile="true"').
        Replace('</Project>', $identityProbe))
    $identityProps = Join-Path $source 'Identity.props'
    $unconditionalName = @'
<Project>
  <PropertyGroup>
    <AssemblyName>Identity.$(MSBuildProjectName)</AssemblyName>
  </PropertyGroup>
</Project>
'@
    $unconditionalName | Set-Content -LiteralPath $identityProps
    $identityArtifacts = Join-Path $OutputRoot 'identity-artifacts'
    $identityArguments = @('build', $identityProject, '-c', 'Release', '--disable-build-servers', '--artifacts-path', $identityArtifacts) + $common
    $identityLog = Join-Path $OutputRoot '06-temporary-identity-mismatch.log'
    $temporaryAssembly = Join-Path $OutputRoot 'temporary-identity.dll'
    $assemblyName = "Identity.$identityProjectName"
    $escapedAssemblyName = [regex]::Escape($assemblyName)
    $identityMismatch = "error TX0306:.*'${escapedAssemblyName}_\w+_wpftmp'.*'$escapedAssemblyName'"
    & dotnet @identityArguments *> $identityLog
    if ($LASTEXITCODE -eq 0 -or (Test-Path -LiteralPath $temporaryAssembly) -or
        !(Select-String -LiteralPath $identityLog -Pattern $identityMismatch -Quiet)) {
        Get-Content -LiteralPath $identityLog -Tail 20 | Write-Host
        throw 'An imported assembly name changing in the temporary project did not fail the Native identity check.'
    }

    $parentOnlyAssignment = @'
<AssemblyName Condition="'$(_TargetAssemblyProjectName)' == ''">
'@
    $unconditionalName.Replace('<AssemblyName>', $parentOnlyAssignment) | Set-Content -LiteralPath $identityProps
    Run-DotNet '07-stable-temporary-identity' ($identityArguments + '--no-restore')
    $finalAssembly = Join-Path $identityArtifacts "bin/$identityProjectName/release/$assemblyName.dll"
    if ([Reflection.AssemblyName]::GetAssemblyName($temporaryAssembly).Name -cne $assemblyName -or
        [Reflection.AssemblyName]::GetAssemblyName($finalAssembly).Name -cne $assemblyName) {
        throw 'The temporary and final WPF assemblies did not have the same expected identity.'
    }
    Run-DotNet '07-stable-temporary-identity-runtime' @($finalAssembly, 'typed')
    Run-DotNet '08-renamed-project-editor-schema' @('msbuild', $identityProject, '-nologo', '-v:quiet',
        "-p:ArtifactsPath=$identityArtifacts", '-p:UseArtifactsOutput=true', '-p:Configuration=Release',
        '-p:DesignTimeBuild=true', '-p:SkipCompilerExecution=true', '-t:ResolveAssemblyReferences', '-getItem:ReferencePath')
    $renamedReferences = (Get-Content -LiteralPath (Join-Path $OutputRoot '08-renamed-project-editor-schema.log') -Raw | ConvertFrom-Json).Items.ReferencePath
    if (@($renamedReferences | Where-Object Filename -eq 'TypedXaml.Wpf.DesignTime').Count -ne 1) {
        throw 'A real WPF project with _wpftmp in its name did not resolve the editor schema.'
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne $packageHash -or
        (Get-FileHash -LiteralPath $installedArchive -Algorithm SHA256).Hash -cne $packageHash) {
        throw 'The original and restored package archives must match the verified hash.'
    }
    $receipt = [ordered]@{
        Passed = $true; PackageId = $packageId; PackageVersion = $version; PackageSHA256 = $packageHash
        SdkVersion = (Get-Content -LiteralPath (Join-Path $OutputRoot 'sdk.log') -Raw).Trim()
        TargetFramework = $targetFramework
        VerifiedHostArchitecture = $ExpectedHostArchitecture
        AddedRuntimeDlls = 0
        WpfXamlSourceInfo = $true
        ProjectAliasesAutoDiscovered = $true
        StockOnlyEditReusedNativePublication = $true
        SingleFileSmoke = $IncludeSingleFile.IsPresent
    }
    if ($IncludeSingleFile) { $receipt['SingleFileRuntimeIdentifier'] = $singleFileRuntimeIdentifier }
    $receipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputRoot 'result.json')
    Write-Host 'Native auto-discovery smoke: runtime, project namespace settings, opt-out, editor schema isolation, authored diagnostics, and temporary assembly identity passed.'
} finally {
    Pop-Location
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
}
