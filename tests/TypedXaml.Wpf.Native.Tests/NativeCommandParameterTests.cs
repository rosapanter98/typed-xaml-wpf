using System;
using System.IO;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TypedXaml.Wpf.Core.Native;
using Xunit;

namespace TypedXaml.Wpf.Native.Tests;

public sealed class NativeCommandParameterTests
{
    private static readonly Lazy<MetadataReference> Toolkit = new(() => CreateCommandReference("CommunityToolkit.Mvvm"));
    private static readonly Lazy<MetadataReference> ReactiveUi = new(() => CreateCommandReference("ReactiveUI", ReactiveContracts));

    [Theory]
    [InlineData("{x:Static Visibility.Hidden}", "Visibility.Hidden")]
    [InlineData("{x:Static Returned:CheckoutState.Returned}", "Returned:CheckoutState.Returned")]
    [InlineData("{x:Static Member=&quot;local&#58;CheckoutState.Ret&#x75;rned&quot;}", "local&#58;CheckoutState.Ret&#x75;rned")]
    [InlineData("{x:Static\r\n Member = 'local:CheckoutState.Returned'\r\n}", "local:CheckoutState.Returned")]
    [InlineData("{x:Static Member=&quot;local:CommandParameterValues.Caption&quot;}", "local:CommandParameterValues.Caption")]
    [InlineData("{x:Static local:CommandParameterValues.NoSelection}", "local:CommandParameterValues.NoSelection")]
    [InlineData("{x:Type Button}", "Button")]
    [InlineData("{x:Type TypeName=&quot;local&#58;CommandModel&quot;}", "local&#58;CommandModel")]
    [InlineData("42", null)]
    public void Editor_marks_a_proven_markup_argument_and_leaves_other_positions_unchanged(string argument, string? token)
    {
        var fixture = Prepare($$"""
            <Button xmlns:Returned="clr-namespace:NativePrepareFixture" Tag="{{token}}"
                    Command="{tx:Bind Checkout}" CommandParameter="{{argument}}" />
            """);
        var input = fixture.Input with { Text = fixture.Input.Text.Replace("\r\n", "\n").Replace("\n", "\r\n") };
        var editor = new WpfNativeBindingCompiler().PrepareForEditor(
            input, fixture.Compilation, fixture.Options, namespaceOnly: false, TestContext.Current.CancellationToken);
        var issue = Assert.Single(editor.Diagnostics, diagnostic => diagnostic.Id == "TX0225");
        var source = SourceText.From(input.Text);
        var attribute = input.Text.IndexOf("CommandParameter=", StringComparison.Ordinal);
        var attributePosition = source.Lines.GetLinePosition(attribute);
        Assert.Equal(attributePosition.Line + 1, issue.Line);
        Assert.Equal(attributePosition.Character + 1, issue.Column);
        Assert.Empty(fixture.Result.DiagnosticSpans);
        if (token is null)
        {
            Assert.Empty(editor.DiagnosticSpans);
            return;
        }

        var authored = Assert.Single(editor.DiagnosticSpans);
        Assert.Equal(issue, authored.Key);
        var expected = new TextSpan(input.Text.LastIndexOf(token, StringComparison.Ordinal), token.Length);
        Assert.Equal(expected, authored.Value);
        Assert.Equal(token, source.ToString(authored.Value));
    }

    [Theory]
    [InlineData("{x:Static absent:CheckoutState.Returned}")]
    [InlineData("{x:Static local:CheckoutState.Missing}")]
    public void Editor_does_not_invent_a_type_or_span_for_an_unresolved_enum_reference(string argument)
    {
        var fixture = Prepare(Element("Checkout", argument));
        var editor = new WpfNativeBindingCompiler().PrepareForEditor(
            fixture.Input, fixture.Compilation, fixture.Options, namespaceOnly: false, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(editor.Diagnostics, diagnostic => diagnostic.Id == "TX0225");
        Assert.Empty(editor.DiagnosticSpans);
    }

    [Theory]
    [InlineData("CheckoutRow", "{= Count + 1}", "'int'", "NativePrepareFixture.CommandModel")]
    [InlineData("CheckoutLong", "{tx:Expression Count + 1}", "'int'", "long")]
    [InlineData("Checkout", "{tx:Bind Selected.Name}", "'string'", "int")]
    [InlineData("Checkout, NotifyOnSourceUpdated=True", "{tx:Bind Selected.Name}", "'string'", "int")]
    [InlineData("Checkout", "{tx:Bind Selected.Name, NotifyOnTargetUpdated=True}", "'string'", "int")]
    [InlineData("Checkout", "{tx:Bind Slots[0].Name}", "'string'", "int")]
    [InlineData("Checkout", "{tx:Bind 'Bins[\"current\"].Name'}", "'string'", "int")]
    [InlineData("CheckoutRow", "{tx:Bind Slots[0].Name}", "'string'", "NativePrepareFixture.CommandModel")]
    [InlineData("CheckoutRow", "{tx:Bind OtherRows[0]}", "'NativePrepareFixture.AlternateCommandModel'", "NativePrepareFixture.CommandModel")]
    [InlineData("CheckoutLong", "{tx:Bind Path=Count, Mode=OneTime}", "'int'", "long")]
    [InlineData("Checkout", "{x:Static local:CommandParameterValues.Caption}", "'string'", "int")]
    [InlineData("CheckoutLong", "{x:Static Member=local:CommandParameterValues.RowId}", "'int'", "long")]
    [InlineData("Checkout", "{x:Static local:CommandParameterValues.NoSelection}", "null", "int")]
    [InlineData("Checkout", "42", "'string'", "int")]
    [InlineData("CheckoutFlag", "True", "'string'", "bool")]
    [InlineData("Checkout", "{x:Static local:CheckoutState.Returned}", "'NativePrepareFixture.CheckoutState'", "int")]
    [InlineData("Checkout", "{x:Static Orientation.Horizontal}", "'System.Windows.Controls.Orientation'", "int")]
    [InlineData("Checkout", "{x:Static Visibility.Hidden}", "'System.Windows.Visibility'", "int")]
    [InlineData("CheckoutStateCommand", "{x:Static local:OtherState.Returned}", "'NativePrepareFixture.OtherState'", "NativePrepareFixture.CheckoutState")]
    [InlineData("Checkout", "{x:Type Button}", "'System.Type'", "int")]
    [InlineData("CheckoutText", "{x:Type local:CommandModel}", "'System.Type'", "string")]
    [InlineData("CheckoutRow", "{x:Type TypeName=local:CommandModel}", "'System.Type'", "NativePrepareFixture.CommandModel")]
    [InlineData("Checkout", "{x:TypeExtension Button}", "'System.Type'", "int")]
    [InlineData("Checkout", "{x:Type sys:Int32}", "'System.Type'", "int")]
    [InlineData("Checkout", "{}{text}", "'string'", "int")]
    [InlineData("Checkout", "{x:Null}", "null", "int")]
    [InlineData("CheckoutNullable", " {x:Null}", "'string'", "int?")]
    [InlineData("Checkout", " {x:Null}", "'string'", "int")]
    [InlineData("Commands[0]", "42", "'string'", "int")]
    [InlineData("Commands[0]", "{x:Null}", "null", "int")]
    [InlineData("'CommandsByName[\"current\"]'", "{tx:Bind Slots[0].Name}", "'string'", "int")]
    public void Reports_definite_mismatch_on_the_parameter_attribute(
        string command, string parameter, string actual, string expected)
    {
        var markup = Element(command, parameter);
        var fixture = Prepare(markup);

        fixture.AssertFailure("TX0225");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(2, diagnostic.Line);
        Assert.Equal(markup.IndexOf("CommandParameter", StringComparison.Ordinal) + 1, diagnostic.Column);
        Assert.Contains(actual, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("expecting '" + expected + "'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Checkout", "{= Count + 1}", 2)]
    [InlineData("CheckoutNullable", "{tx:Expression MaybeCount + 1}", 2)]
    [InlineData("Checkout", "{tx:Expression Unknown}", 2)]
    [InlineData("CheckoutRow", "{tx:Expression Count + 1, FallbackValue=unknown}", 2)]
    [InlineData("CheckoutRow", "{tx:Expression MaybeCount, TargetNullValue=unknown}", 2)]
    [InlineData("CheckoutRow", "{tx:Expression Count + 1, StringFormat='{}{0:D3}'}", 2)]
    [InlineData("Checkout", "{tx:Bind Selected.Count}", 2)]
    [InlineData("Checkout, NotifyOnSourceUpdated=False", "{tx:Bind Selected.Count, NotifyOnTargetUpdated=True}", 2)]
    [InlineData("Checkout", "{tx:Bind Slots[0].Name, NotifyOnTargetUpdated=True, FallbackValue=Unavailable}", 2)]
    [InlineData("Checkout", "{tx:Bind Slots[0].Count}", 2)]
    [InlineData("Checkout", "{tx:Bind 'Bins[\"current\"].Count'}", 2)]
    [InlineData("CheckoutRow", "{tx:Bind Slots[0]}", 2)]
    [InlineData("CheckoutRow", "{tx:Bind DerivedRows[0]}", 2)]
    [InlineData("Checkout", "{tx:Bind Slots[0].Name, FallbackValue=Unavailable}", 2)]
    [InlineData("Checkout", "{tx:Bind Slots[0].Name, Converter={StaticResource Converter}}", 2)]
    [InlineData("Checkout", "{tx:Bind MaybeCount}", 2)]
    [InlineData("CheckoutNullable", "{x:Null}", 1)]
    [InlineData("Checkout", "{x:Static local:CommandParameterValues.RowId}", 1)]
    [InlineData("CheckoutNullable", "{x:Static local:CommandParameterValues.NoSelection}", 1)]
    [InlineData("Checkout", "{x:Static local:CommandParameterValues.RuntimeText}", 1)]
    [InlineData("CheckoutText", "run", 1)]
    [InlineData("CheckoutText", "{x:Null}", 1)]
    [InlineData("CheckoutText", " {x:Null}", 1)]
    [InlineData("CheckoutObject", "{tx:Bind Count}", 2)]
    [InlineData("Checkout", "{tx:Bind Unknown}", 2)]
    [InlineData("Checkout", "{Binding Name}", 1)]
    [InlineData("Checkout", "{tx:Bind Name, Converter={StaticResource Converter}}", 2)]
    [InlineData("Checkout", "{StaticResource Parameter}", 1)]
    [InlineData("UntypedCommand", "42", 1)]
    [InlineData("AmbiguousCommand", "42", 1)]
    [InlineData("Commands[0]", "{tx:Bind Slots[0].Count}", 2)]
    [InlineData("Commands[0], FallbackValue=Unavailable", "42", 1)]
    [InlineData("Commands[0], Converter={StaticResource Converter}", "42", 1)]
    public void Accepts_compatible_or_runtime_dependent_parameters(string command, string parameter, int bindings)
    {
        Prepare(Element(command, parameter)).AssertSuccess(bindings);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Indexed_command_compares_app_types_from_both_binding_snapshots(bool useBatchedValidation, bool expressionParameter)
    {
        var compatible = PreparePair(expressionParameter ? "{= Selected}" : "{tx:Bind DerivedRows[0]}");
        compatible.AssertSuccess(2);

        var incompatible = PreparePair(expressionParameter ? "{tx:Expression Alternate}" : "{tx:Bind OtherRows[0]}");
        incompatible.AssertFailure("TX0225");
        var issue = Assert.Single(incompatible.Result.Diagnostics, item => item.IsError);
        Assert.Contains("AlternateCommandModel", issue.Message, StringComparison.Ordinal);
        Assert.Contains("expecting 'NativePrepareFixture.CommandModel'", issue.Message, StringComparison.Ordinal);

        NativeFixture PreparePair(string parameter)
        {
            // Put the parameter first to exercise independent binding proof for both attributes.
            var fixture = Prepare($$"""
                <Button CommandParameter="{{parameter}}" Command="{tx:Bind RowCommands[0]}" />
                """);
            return useBatchedValidation ? fixture : fixture with
            {
                Result = new WpfNativeBindingCompiler(useBatchedValidation: false).Prepare(fixture.Input,
                    fixture.Compilation, fixture.Options, TestContext.Current.CancellationToken)
            };
        }
    }

    [Theory]
    [InlineData("Checkout", "<x:Null />", "null", "int")]
    [InlineData("Checkout", "<sys:String>42</sys:String>", "'string'", "int")]
    [InlineData("CheckoutLong", "<sys:Int32>42</sys:Int32>", "'int'", "long")]
    [InlineData("Checkout", "<sys:Boolean>True</sys:Boolean>", "'bool'", "int")]
    [InlineData("CheckoutText", "<sys:Boolean>  fAlSe  </sys:Boolean>", "'bool'", "string")]
    [InlineData("CheckoutNullableState", "<x:Static Member='local:OtherState.Returned' />", "'NativePrepareFixture.OtherState'", "NativePrepareFixture.CheckoutState?")]
    [InlineData("Checkout", "<x:Static Member='Visibility.Hidden' />", "'System.Windows.Visibility'", "int")]
    [InlineData("Checkout", "<x:Static Member='local:CommandParameterValues.Caption' />", "'string'", "int")]
    [InlineData("Checkout", "<x:Static Member='local:CommandParameterValues.NoSelection' />", "null", "int")]
    public void Reports_definite_mismatch_on_the_parameter_property_element(
        string command, string parameter, string actual, string expected)
    {
        var markup = ParameterElement(command, parameter);
        var fixture = Prepare(markup);

        fixture.AssertFailure("TX0225");
        var diagnostic = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Equal(NativeTestSchema.FilePath, diagnostic.FilePath);
        Assert.Equal(3, diagnostic.Line);
        Assert.Equal(markup.Split('\n')[1].IndexOf("Button.CommandParameter", StringComparison.Ordinal) + 1, diagnostic.Column);
        Assert.Contains(actual, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("expecting '" + expected + "'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CheckoutNullable", "<x:Null />", "Null", "")]
    [InlineData("Checkout", "<sys:Int32>42</sys:Int32>", "Int32", "42")]
    [InlineData("CheckoutFlag", "<sys:Boolean>False</sys:Boolean>", "Boolean", "False")]
    [InlineData("CheckoutNullableFlag", "<sys:Boolean>True</sys:Boolean>", "Boolean", "True")]
    [InlineData("CheckoutObject", "<sys:Boolean>tRuE</sys:Boolean>", "Boolean", "tRuE")]
    [InlineData("CheckoutText", "<sys:Boolean>1</sys:Boolean>", "Boolean", "1")]
    [InlineData("CheckoutText", "<sys:Boolean>yes</sys:Boolean>", "Boolean", "yes")]
    [InlineData("CheckoutText", "<sys:String>42</sys:String>", "String", "42")]
    [InlineData("Checkout", "<Binding Path='Name' />", "Binding", "")]
    [InlineData("Checkout", "<local:Null />", "Null", "")]
    [InlineData("CheckoutLong", "<sys:Int32>Invalid</sys:Int32>", "Int32", "Invalid")]
    [InlineData("CheckoutNullableState", "<x:Static xmlns:state='clr-namespace:NativePrepareFixture' Member='state:CheckoutState.Returned' />", "Static", "")]
    [InlineData("CheckoutObject", "<x:Static Member='Visibility.Hidden' />", "Static", "")]
    [InlineData("CheckoutNullable", "<x:Static Member='local:CommandParameterValues.NoSelection' />", "Static", "")]
    [InlineData("Checkout", "<x:Static Member='local:CommandParameterValues.RuntimeText' />", "Static", "")]
    [InlineData("Checkout", "<x:Static Member='local:CheckoutState.Missing' />", "Static", "")]
    [InlineData("Checkout", "<x:Static xmlns:local='clr-namespace:Missing' Member='local:CheckoutState.Returned' />", "Static", "")]
    public void Preserves_compatible_or_unproven_parameter_property_elements(
        string command, string parameter, string expectedName, string expectedText)
    {
        var fixture = Prepare(ParameterElement(command, parameter));
        fixture.AssertSuccess(1);

        var prepared = XDocument.Parse(fixture.Result.PreparedXaml);
        var wrapper = Assert.Single(prepared.Descendants(XName.Get("Button.CommandParameter", NativeTestSchema.Presentation)));
        var child = Assert.Single(wrapper.Elements());
        Assert.Equal(expectedName, child.Name.LocalName);
        Assert.Equal(expectedText, child.Value);
    }

    [Theory]
    [InlineData("xmlns=''")]
    [InlineData("xmlns='clr-namespace:NativePrepareFixture.Missing'")]
    public void Does_not_infer_an_element_contract_for_an_unresolved_property_owner(string declaration)
    {
        var fixture = Prepare($$"""
            <Button Command="{tx:Bind Checkout}">
              <Button.CommandParameter {{declaration}}><x:Null /></Button.CommandParameter>
            </Button>
            """);

        Assert.DoesNotContain(fixture.Result.Diagnostics, item => item.Id == "TX0225");
    }

    [Fact]
    public void Does_not_infer_an_element_contract_for_a_shadowed_Wpf_property()
    {
        Prepare(ParameterElement("Checkout", "<x:Null />", "local:CustomButton")).AssertSuccess(1);
    }

    [Theory]
    [InlineData("CheckoutStateCommand", "{x:Static local:CheckoutState.Returned}")]
    [InlineData("CheckoutStateCommand", "{x:Static Member=local:CheckoutState.Returned}")]
    [InlineData("CheckoutNullableState", "{x:Static local:CheckoutState.Returned}")]
    [InlineData("CheckoutObject", "{x:Static local:CheckoutState.Returned}")]
    [InlineData("CheckoutObject", "{x:Static Visibility.Hidden}")]
    [InlineData("Checkout", "{x:Static local:CheckoutState.DoesNotExist}")]
    [InlineData("Checkout", "{x:Static absent:CheckoutState.Returned}")]
    [InlineData("Checkout", "{x:Static local:CommandParameterValues.CurrentState}")]
    [InlineData("CheckoutText", " {x:Static local:CheckoutState.Returned}")]
    [InlineData("CheckoutText", "{}{x:Static local:CheckoutState.Returned}")]
    public void Preserves_static_enum_markup_or_leaves_it_to_wpf(string command, string parameter)
    {
        var fixture = Prepare(Element(command, parameter));
        fixture.AssertSuccess(1);
        var button = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml)
            .Descendants(XName.Get("Button", NativeTestSchema.Presentation)));
        Assert.Equal(parameter, button.Attribute("CommandParameter")?.Value);
    }

    [Theory]
    [InlineData("CheckoutType", "{x:Type local:CommandModel}")]
    [InlineData("CheckoutType", "{x:Type TypeName=Button}")]
    [InlineData("CheckoutObject", "{x:Type Button}")]
    [InlineData("Checkout", "{x:Type local:Missing}")]
    [InlineData("Checkout", "{x:Type missing:Button}")]
    [InlineData("Checkout", "{x:Type WrongName=Button}")]
    [InlineData("Checkout", "{x:Type Button, TypeName=Button}")]
    [InlineData("Checkout", "{x:Type TypeName={x:Static local:CommandParameterValues.CurrentState}}")]
    [InlineData("Checkout", "{x:type Button}")]
    [InlineData("CheckoutText", " {x:Type Button}")]
    [InlineData("CheckoutText", "{}{x:Type Button}")]
    public void Preserves_compatible_or_unproven_xaml_type_attributes(string command, string parameter)
    {
        var fixture = Prepare(Element(command, parameter));
        Assert.DoesNotContain(fixture.Result.Diagnostics, item => item.Id == "TX0225");
        Assert.Empty(fixture.Result.DiagnosticSpans);
        if (command is "CheckoutType" or "CheckoutObject")
        {
            fixture.AssertSuccess(1);
            var button = Assert.Single(XDocument.Parse(fixture.Result.PreparedXaml)
                .Descendants(XName.Get("Button", NativeTestSchema.Presentation)));
            Assert.Equal(parameter, button.Attribute("CommandParameter")?.Value);
        }
    }

    [Fact]
    public void Validates_an_xaml_language_alias_but_leaves_custom_and_unresolved_ones_to_wpf()
    {
        const string markup = """
            <Button xmlns:language="http://schemas.microsoft.com/winfx/2006/xaml"
                    Command="{tx:Bind Checkout}" CommandParameter="{language:Type Button}" />
            """;
        AssertExplicitMismatch(Prepare(markup), markup, "'System.Type'", "int");

        const string shadowedExtension = """
            <Button xmlns:language="clr-namespace:OtherCommandTypes"
                    Command="{tx:Bind Checkout}" CommandParameter="{language:Type Button}" />
            """;
        const string wrongOperandAssembly = """
            <Button xmlns:fake="clr-namespace:System.Windows.Controls;assembly=MissingAssembly"
                    Command="{tx:Bind Checkout}" CommandParameter="{x:Type fake:Button}" />
            """;
        Prepare(shadowedExtension).AssertSuccess(1);
        Assert.DoesNotContain(Prepare(wrongOperandAssembly).Result.Diagnostics, item => item.Id == "TX0225");
    }

    [Fact]
    public void Resolves_the_enum_owner_in_the_button_namespace_scope()
    {
        const string markup = """
            <StackPanel xmlns:state="clr-namespace:NativePrepareFixture">
              <Border xmlns:state="clr-namespace:OtherCommandTypes">
                <Button Command="{tx:Bind CheckoutStateCommand}" CommandParameter="{x:Static state:CheckoutState.Returned}" />
              </Border>
            </StackPanel>
            """;

        AssertExplicitMismatch(Prepare(markup), markup,
            "'OtherCommandTypes.CheckoutState'", "NativePrepareFixture.CheckoutState");
        Prepare(markup.Replace(" xmlns:state=\"clr-namespace:OtherCommandTypes\"", "", StringComparison.Ordinal))
            .AssertSuccess(1);
    }

    [Fact]
    public void A_shadowed_static_extension_can_supply_a_different_value()
    {
        Prepare("""
            <Button xmlns:x="clr-namespace:OtherCommandTypes"
                    Command="{tx:Bind Checkout}" CommandParameter="{x:Static local:CheckoutState.Returned}" />
            """).AssertSuccess(1);
    }

    [Fact]
    public void An_explicit_ancestor_command_checks_the_typed_row_argument()
    {
        const string markup = """
            <local:CommandHost>
              <ItemsControl>
                <ItemsControl.ItemTemplate>
                  <DataTemplate x:DataType="local:CommandModel">
                    <Button Command="{tx:Bind Checkout, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type local:CommandHost}}}"
                            CommandParameter="{tx:Bind Selected.Name}" />
                  </DataTemplate>
                </ItemsControl.ItemTemplate>
              </ItemsControl>
            </local:CommandHost>
            """;

        var fixture = Prepare(markup, dataType: null);
        AssertExplicitMismatch(fixture, markup, "'string'", "int");
        Prepare(markup.Replace("Selected.Name", "Selected.Count", StringComparison.Ordinal), dataType: null).AssertSuccess(2);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(", NotifyOnTargetUpdated=True", "")]
    [InlineData("", ", NotifyOnSourceUpdated=False")]
    public void Two_named_bindings_supply_the_contract_without_a_data_type(string commandOption, string parameterOption)
    {
        var markup = $$"""
            <StackPanel>
              <local:CommandHost x:Name="Owner" />
              <local:CommandHost x:Name="Argument" />
              <Button CommandParameter="{tx:Bind WrongRow, ElementName=Argument{{parameterOption}}}"
                      Command="{tx:Bind CheckoutRow, ElementName=Owner{{commandOption}}}" />
            </StackPanel>
            """;

        var fixture = Prepare(markup, dataType: null);
        AssertExplicitMismatch(fixture, markup, "'NativePrepareFixture.AlternateCommandModel'", "NativePrepareFixture.CommandModel");
        Prepare(markup.Replace("WrongRow", "RightRow", StringComparison.Ordinal), dataType: null).AssertSuccess(2);
    }

    [Theory]
    [InlineData("42", "'string'")]
    [InlineData("{x:Null}", "null")]
    public void An_authored_named_control_can_check_a_literal_parameter(string parameter, string actual)
    {
        var markup = "<StackPanel><local:BaseCommandHost x:Name='Host' />" +
            Element("Checkout, ElementName=Host", parameter) + "</StackPanel>";
        AssertExplicitMismatch(Prepare(markup, dataType: null), markup, actual, "int");
    }

    [Theory]
    [InlineData("KeyBinding", "Key='F8'")]
    [InlineData("MouseBinding", "MouseAction='LeftClick'")]
    public void A_named_command_checks_the_stock_input_binding_parameter(string element, string gesture)
    {
        var markup = WithInputBinding($$"""
            <{{element}} {{gesture}} Command="{tx:Bind Checkout, ElementName=Host}" CommandParameter="42" />
            """);
        AssertExplicitMismatch(Prepare(markup), markup, "'string'", "int");
        Prepare(markup.Replace("CommandParameter=\"42\"", "CommandParameter=\"{tx:Bind Count}\"", StringComparison.Ordinal))
            .AssertSuccess(2);
    }

    [Fact]
    public void A_keyboard_shortcut_passes_its_boxed_key_to_the_command()
    {
        var markup = WithInputBinding("""
            <KeyBinding Key="F9" Command="{tx:Bind Checkout}" CommandParameter="{tx:Bind Key, RelativeSource={RelativeSource Self}}" />
            """);
        AssertExplicitMismatch(Prepare(markup), markup, "'System.Windows.Input.Key'", "int");
        Prepare(markup.Replace("tx:Bind Checkout}", "tx:Bind CheckoutObject}", StringComparison.Ordinal)).AssertSuccess(2);
    }

    [Fact]
    public void A_custom_input_binding_can_coerce_the_parameter_of_a_named_command()
    {
        var markup = WithInputBinding("""
            <local:NumericShortcut Key="F8" Command="{tx:Bind Checkout, ElementName=Host}" CommandParameter="42" />
            """);
        Prepare(markup).AssertSuccess(1);
    }

    [Fact]
    public void A_stock_self_source_can_supply_the_parameter_type()
    {
        const string parameter = "{tx:Bind Name, RelativeSource={RelativeSource Self}}";
        var markup = Element("Checkout", parameter);
        AssertExplicitMismatch(Prepare(markup), markup, "'string'", "int");
        Prepare(Element("CheckoutText", parameter)).AssertSuccess(2);
    }

    [Theory]
    [InlineData("{tx:Bind Polymorphic.Value, ElementName=Host}")]
    [InlineData("{tx:Bind DescriptorValue.Value, ElementName=Host}")]
    [InlineData("{tx:Bind Opaque.Value, ElementName=Host}")]
    [InlineData("{tx:Bind Misnamed.Value, ElementName=Host}")]
    [InlineData("{tx:Bind Label, ElementName=Host, Converter={x:Null}}")]
    [InlineData("{tx:Bind Label, ElementName=Host, NotifyOnSourceUpdated=True, Converter={x:Null}}")]
    [InlineData("{tx:Bind Label, ElementName=Host, FallbackValue=runtime}")]
    [InlineData("{tx:Bind Label, ElementName=Host, TargetNullValue={x:Null}}")]
    [InlineData("{Binding Label, ElementName=Host}")]
    public void Runtime_parameter_values_do_not_supply_a_definite_type(string parameter)
    {
        var markup = WithCommandHost(Element("Checkout, ElementName=Host", parameter));
        Prepare(markup, dataType: null).AssertSuccess(parameter.StartsWith("{Binding", StringComparison.Ordinal) ? 1 : 2);
    }

    [Theory]
    [InlineData("Checkout, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type local:BaseCommandHost}}")]
    [InlineData("Checkout, RelativeSource={RelativeSource FindAncestor, AncestorType={x:Type local:CommandHost}}, Converter={x:Null}")]
    public void A_polymorphic_or_converted_ancestor_command_does_not_supply_a_contract(string command)
    {
        var markup = "<local:CommandHost>" + Element(command, "42") + "</local:CommandHost>";
        Prepare(markup, dataType: null).AssertSuccess(1);
    }

    [Fact]
    public void A_named_page_root_can_be_derived_at_runtime()
    {
        var fixture = NativeTestSchema.Prepare(Element("RootCommand, ElementName=Root", "42"),
            dataType: null, declarations: """xmlns:tx="urn:typed-xaml" x:Name="Root" """,
            extraSource: Models, reference: Toolkit.Value);
        fixture.AssertSuccess(1);
    }

    [Theory]
    [InlineData("42", 1)]
    [InlineData("{tx:Bind Selected.Name}", 2)]
    public void A_custom_command_target_can_coerce_an_ambient_parameter(string parameter, int bindings)
    {
        Prepare(Element("Checkout", parameter, "local:CoercingCommandButton")).AssertSuccess(bindings);
    }

    [Fact]
    public void A_custom_shortcut_can_coerce_a_literal_parameter_element()
    {
        var shortcut = ParameterElement("Checkout", "<sys:String>42</sys:String>", "local:NumericShortcut");
        Prepare(WithInputBinding(shortcut)).AssertSuccess(1);
    }

    [Fact]
    public void A_class_backed_button_root_can_coerce_its_command_parameter()
    {
        var schema = Prepare("<Border />");
        var input = schema.Input with
        {
            Text = $$"""
                <Button xmlns="{{NativeTestSchema.Presentation}}" xmlns:x="{{NativeTestSchema.Xaml}}"
                        xmlns:local="clr-namespace:NativePrepareFixture" xmlns:tx="urn:typed-xaml"
                        x:Class="NativePrepareFixture.CoercingCommandButton" x:DataType="local:CommandModel"
                        Command="{tx:Bind Checkout}" CommandParameter="42" />
                """
        };
        var result = new WpfNativeBindingCompiler().Prepare(input, schema.Compilation, schema.Options,
            TestContext.Current.CancellationToken);
        (schema with { Input = input, Result = result }).AssertSuccess(1);
    }

    [Fact]
    public void A_custom_command_target_can_coerce_an_explicit_value()
    {
        Prepare(Element("DirectCommand, RelativeSource={RelativeSource Self}", "42", "local:CoercingCommandButton"),
            dataType: null).AssertSuccess(1);
    }

    [Theory]
    [InlineData("Checkout, ElementName=Missing", "{tx:Bind Label, ElementName=Host}")]
    [InlineData("Checkout, ElementName=Host", "{tx:Bind Missing, ElementName=Host}")]
    [InlineData("Checkout, ElementName=Host", "{tx:Bind Selected.Name}")]
    public void A_missing_explicit_source_or_path_keeps_only_the_original_diagnostic(string command, string parameter)
    {
        var fixture = Prepare(WithCommandHost(Element(command, parameter)), dataType: null);
        fixture.AssertFailure("TX0215");
        Assert.Equal("TX0215", Assert.Single(fixture.Result.Diagnostics, item => item.IsError).Id);
    }

    private static string WithCommandHost(string button) =>
        "<StackPanel><local:CommandHost x:Name='Host' />" + button + "</StackPanel>";

    [Fact]
    public void Does_not_infer_a_literal_contract_for_a_shadowed_Wpf_property()
    {
        Prepare(Element("Checkout", "42", element: "local:CustomButton")).AssertSuccess(1);
    }

    [Fact]
    public void Does_not_infer_a_contract_from_an_unrelated_same_named_interface()
    {
        Prepare(Element("Checkout", "42"), CreateCommandReference("OtherCommandLibrary")).AssertSuccess(1);
    }

    [Theory]
    [InlineData("Prism", "Quantity", "42", false)]
    [InlineData("Prism", "Quantity", "{x:Null}", false)]
    [InlineData("Prism", "OptionalQuantity", "{x:Null}", true)]
    [InlineData("Prism", "Label", "42", true)]
    [InlineData("Prism", "State", "{x:Static local:PrismModel.Number}", true)]
    [InlineData("Prism", "State", "{x:Static local:PrismModel.Unsigned}", false)]
    [InlineData("Prism", "OptionalState", "{x:Static local:PrismModel.Number}", false)]
    [InlineData("Prism", "Quantity", "{x:Static local:PrismModel.Today}", true)]
    [InlineData("Prism", "OptionalQuantity", "{x:Static local:PrismModel.Today}", false)]
    [InlineData("OtherLibrary", "Quantity", "42", true)]
    public void Prism_async_delegate_commands_check_the_boxed_argument(string assembly, string command,
        string parameter, bool valid)
    {
        var contracts = CreateCommandReference(assembly, """
            namespace Prism.Commands;
            public abstract class AsyncDelegateCommand<T> : System.Windows.Input.ICommand
            {
                public abstract event System.EventHandler CanExecuteChanged;
                public abstract bool CanExecute(object parameter);
                public abstract void Execute(object parameter);
            }
            """);
        var fixture = NativeTestSchema.Prepare(Element(command, parameter), dataType: "local:PrismModel",
            declarations: """xmlns:tx="urn:typed-xaml" """, reference: contracts, extraSource: """
            namespace NativePrepareFixture;
            using Prism.Commands;
            public class PrismModel : Model
            {
                public const int Number = 1;
                public const uint Unsigned = 1;
                public const System.DayOfWeek Today = System.DayOfWeek.Monday;
                public AsyncDelegateCommand<System.DayOfWeek> State => throw new System.NotImplementedException();
                public AsyncDelegateCommand<System.DayOfWeek?> OptionalState => throw new System.NotImplementedException();
                public AsyncDelegateCommand<int> Quantity => throw new System.NotImplementedException();
                public AsyncDelegateCommand<int?> OptionalQuantity => throw new System.NotImplementedException();
                public AsyncDelegateCommand<string> Label => throw new System.NotImplementedException();
            }
            """);
        if (valid) fixture.AssertSuccess(1);
        else fixture.AssertFailure("TX0225");
    }

    [Theory]
    [InlineData("42")]
    [InlineData("{tx:Bind TextValue}")]
    public void Reports_a_non_null_reactive_command_parameter_type_mismatch(string parameter)
    {
        var fixture = PrepareReactive(Element("ApplyQuantity", parameter));

        fixture.AssertFailure("TX0225");
        var issue = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Contains("'string'", issue.Message, StringComparison.Ordinal);
        Assert.Contains("expecting 'int'", issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{x:Null}", 1)]
    [InlineData("{tx:Bind Quantity}", 2)]
    public void Accepts_the_reactive_command_parameter_or_its_null_default(string parameter, int bindings)
    {
        PrepareReactive(Element("ApplyQuantity", parameter)).AssertSuccess(bindings);
    }

    [Fact]
    public void Does_not_infer_a_contract_from_an_unrelated_same_named_reactive_command()
    {
        PrepareReactive(Element("ApplyQuantity", "42"),
            CreateCommandReference("OtherCommandLibrary", ReactiveContracts)).AssertSuccess(1);
    }

    [Theory]
    [InlineData("Checkout", "{tx:Bind Slots[0].DoesNotExist}")]
    [InlineData("'Commands[\"wrong\"]'", "42")]
    public void Lets_the_existing_path_error_own_an_invalid_binding(string command, string parameter)
    {
        var fixture = Prepare(Element(command, parameter));
        fixture.AssertFailure("TX0215");
        Assert.DoesNotContain(fixture.Result.Diagnostics, diagnostic => diagnostic.Id == "TX0225");
    }

    private static string WithInputBinding(string binding) => $"""
        <UserControl.InputBindings>
          {binding}
        </UserControl.InputBindings>
        <local:CommandHost x:Name="Host" />
        """;

    private static string Element(string command, string parameter, string element = "Button") =>
        $"<{element} Command=\"{{tx:Bind {System.Security.SecurityElement.Escape(command)}}}\" CommandParameter=\"{System.Security.SecurityElement.Escape(parameter)}\" />";

    private static string ParameterElement(string command, string parameter, string element = "Button") => $$"""
        <{{element}} Command="{tx:Bind {{command}}}">
          <{{element}}.CommandParameter>{{parameter}}</{{element}}.CommandParameter>
        </{{element}}>
        """;

    private static void AssertExplicitMismatch(NativeFixture fixture, string markup, string actual, string expected)
    {
        fixture.AssertFailure("TX0225");
        var issue = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        var lines = markup.Split('\n');
        var lineIndex = Array.FindIndex(lines, line => line.Contains("CommandParameter", StringComparison.Ordinal));
        Assert.Equal(NativeTestSchema.FilePath, issue.FilePath);
        Assert.Equal(lineIndex + 2, issue.Line);
        Assert.Equal(lines[lineIndex].IndexOf("CommandParameter", StringComparison.Ordinal) + 1, issue.Column);
        Assert.Contains(actual, issue.Message, StringComparison.Ordinal);
        Assert.Contains("expecting '" + expected + "'", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Submit_checks_the_null_parameter_against_the_bound_command_contract()
    {
        var fixture = Prepare("<TextBox tx:TextBox.Submit='{tx:Bind Checkout}' />");
        fixture.AssertFailure("TX0225");
        var issue = Assert.Single(fixture.Result.Diagnostics, item => item.IsError);
        Assert.Equal(2, issue.Line);
        Assert.Contains("TextBox.Submit passes null", issue.Message, StringComparison.Ordinal);
        Assert.Contains("'int'", issue.Message, StringComparison.Ordinal);

        Prepare("<TextBox tx:TextBox.Submit='{tx:Bind CheckoutNullable}' />").AssertSuccess(1);
        Prepare("<TextBox tx:TextBox.Submit='{tx:Bind CheckoutText}' />").AssertSuccess(1);
        Prepare("<TextBox tx:TextBox.Submit='{tx:Bind UntypedCommand}' />").AssertSuccess(1);
        PrepareReactive("<TextBox tx:TextBox.Submit='{tx:Bind ApplyQuantity}' />").AssertSuccess(1);
    }

    [Fact]
    public void Row_actions_check_the_bound_generic_command_against_the_clicked_item()
    {
        Prepare("<ListBox tx:ListBox.DoubleClick='{tx:Bind CheckoutRow}' ItemsSource='{tx:Bind DerivedRows}' />").AssertSuccess(2);
        Prepare("<DataGrid ItemsSource='{tx:Bind DerivedRows}' tx:DataGrid.RowDoubleClick='{tx:Bind Checkout}' />")
            .AssertFailure("TX0225");
    }

    private static NativeFixture Prepare(string body, MetadataReference? reference = null, string? dataType = "local:CommandModel") =>
        NativeTestSchema.Prepare(body, dataType: dataType,
            declarations: "xmlns:tx=\"urn:typed-xaml\" xmlns:sys=\"clr-namespace:System;assembly=mscorlib\"",
            extraSource: Models, reference: reference ?? Toolkit.Value);

    private static NativeFixture PrepareReactive(string body, MetadataReference? reference = null) =>
        NativeTestSchema.Prepare(body, dataType: "local:ReactiveModel", declarations: "xmlns:tx=\"urn:typed-xaml\"",
            extraSource: ReactiveModels, reference: reference ?? ReactiveUi.Value);

    private static MetadataReference CreateCommandReference(string assemblyName, string contracts = ToolkitContracts)
    {
        var baseline = NativeTestSchema.Prepare("<Border />").Compilation;
        var compilation = CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(contracts)],
            baseline.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    private const string ToolkitContracts = """
        using System.Windows.Input;
        namespace CommunityToolkit.Mvvm.Input
        {
            public interface IRelayCommand<in T> : ICommand { void Execute(T parameter); }
            public interface IAsyncRelayCommand<in T> : IRelayCommand<T> { }
        }
        """;

    private const string ReactiveContracts = """
        namespace ReactiveUI
        {
            public abstract class ReactiveCommand<TParam, TResult> : System.Windows.Input.ICommand
            {
                public abstract event System.EventHandler CanExecuteChanged;
                public abstract bool CanExecute(object parameter);
                public abstract void Execute(object parameter);
            }
        }
        """;

    private const string ReactiveModels = """
        namespace NativePrepareFixture
        {
            public class ReactiveModel : Model
            {
                public ReactiveUI.ReactiveCommand<int, string> ApplyQuantity => throw new System.NotImplementedException();
                public int Quantity => 7;
                public string TextValue => "7";
            }
        }
        """;

    private const string Models = """
        using CommunityToolkit.Mvvm.Input;
        using System.Collections.Generic;
        using System.Windows.Input;

        namespace NativePrepareFixture
        {
            public interface IAmbiguousCommand : IRelayCommand<int>, IRelayCommand<long> { }

            public partial class View
            {
                public IRelayCommand<int> RootCommand => throw new System.NotImplementedException();
            }

            public class CommandModel : Model
            {
                public IRelayCommand<int> Checkout => throw new System.NotImplementedException();
                public IAsyncRelayCommand<long> CheckoutLong => throw new System.NotImplementedException();
                public IRelayCommand<int?> CheckoutNullable => throw new System.NotImplementedException();
                public IRelayCommand<bool> CheckoutFlag => throw new System.NotImplementedException();
                public IRelayCommand<bool?> CheckoutNullableFlag => throw new System.NotImplementedException();
                public IRelayCommand<string> CheckoutText => throw new System.NotImplementedException();
                public IRelayCommand<object> CheckoutObject => throw new System.NotImplementedException();
                public IRelayCommand<System.Type> CheckoutType => throw new System.NotImplementedException();
                public IRelayCommand<CheckoutState> CheckoutStateCommand => throw new System.NotImplementedException();
                public IRelayCommand<CheckoutState?> CheckoutNullableState => throw new System.NotImplementedException();
                public ICommand UntypedCommand => throw new System.NotImplementedException();
                public IRelayCommand<CommandModel> CheckoutRow => throw new System.NotImplementedException();
                public IRelayCommand<int>[] Commands => [Checkout];
                public IRelayCommand<CommandModel>[] RowCommands => [CheckoutRow];
                public Dictionary<string, IRelayCommand<int>> CommandsByName => new() { ["current"] = Checkout };
                public CommandModel[] Slots => [this];
                public DerivedCommandModel[] DerivedRows => [];
                public AlternateCommandModel[] OtherRows => [];
                public Dictionary<string, CommandModel> Bins => new() { ["current"] = this };
                public IAmbiguousCommand AmbiguousCommand => throw new System.NotImplementedException();
                public CommandModel Selected => this;
                public AlternateCommandModel Alternate => new();
                public int Count => 42;
                public int? MaybeCount => 42;
                public object Unknown => 42;
            }

            public enum CheckoutState { Returned = 1 }
            public enum OtherState { Returned = 1 }

            public static class CommandParameterValues
            {
                public const string Caption = "checkout";
                public const int RowId = 42;
                public const string NoSelection = null;
                public static readonly string RuntimeText = "checkout";
                public static CheckoutState CurrentState => CheckoutState.Returned;
            }

            public class DerivedCommandModel : CommandModel { }
            public sealed class AlternateCommandModel { }

            public class BaseCommandHost : System.Windows.Controls.ContentControl
            {
                public IRelayCommand<int> Checkout => throw new System.NotImplementedException();
            }

            public sealed class CommandHost : BaseCommandHost
            {

                public IRelayCommand<CommandModel> CheckoutRow => throw new System.NotImplementedException();
                public AlternateCommandModel WrongRow => new();
                public CommandModel RightRow => new();
                public string Label => "42";
                public BaseRowArgument Polymorphic => new DerivedRowArgument();
                public DescriptorArgument DescriptorValue => new();
                public OpaqueDependencyArgument Opaque => new();
                public MisnamedDependencyArgument Misnamed => new();
            }

            public sealed class OpaqueDependencyArgument : System.Windows.DependencyObject
            {
                public static readonly System.Windows.DependencyProperty ValueProperty = RegisterOpaqueValue();
                private static System.Windows.DependencyProperty RegisterOpaqueValue() =>
                    System.Windows.DependencyProperty.Register(nameof(Value), typeof(object), typeof(OpaqueDependencyArgument));
                public string Value => "not the registered dependency value";
            }

            public sealed class MisnamedDependencyArgument : System.Windows.DependencyObject
            {
                private static readonly System.Windows.DependencyProperty RegisteredValue =
                    System.Windows.DependencyProperty.Register(nameof(Value), typeof(int), typeof(MisnamedDependencyArgument),
                        new System.Windows.PropertyMetadata(42));
                public string Value => "not the registered dependency value";
            }

            public class BaseRowArgument
            {
                public string Value => "42";
            }

            public sealed class DerivedRowArgument : BaseRowArgument
            {
                public new int Value => 42;
            }

            public sealed class DescriptorArgument
            {
                public string Value => "42";
            }

            public sealed class NumericShortcut : System.Windows.Input.KeyBinding
            {
                static NumericShortcut() => CommandParameterProperty.OverrideMetadata(typeof(NumericShortcut),
                    new System.Windows.PropertyMetadata(null, null, (_, _) => 42));
            }

            public sealed partial class CoercingCommandButton : System.Windows.Controls.Button
            {
                public IRelayCommand<int> DirectCommand => throw new System.NotImplementedException();
            }

            public static class ControlMetadata
            {
                public static void Initialize() =>
                    System.Windows.Controls.Button.CommandParameterProperty.OverrideMetadata(typeof(CoercingCommandButton),
                        new System.Windows.PropertyMetadata(null, null, (_, _) => 42));
            }

            public sealed class Null : System.Windows.Markup.MarkupExtension
            {
                public override object ProvideValue(System.IServiceProvider serviceProvider) => 42;
            }

            public class CustomButton : System.Windows.Controls.Button
            {
                public new string CommandParameter { get; set; } = "";
            }
        }

        namespace OtherCommandTypes
        {
            public enum CheckoutState { Returned = 1 }

            public sealed class TypeExtension(string value) : System.Windows.Markup.MarkupExtension
            {
                public override object ProvideValue(System.IServiceProvider serviceProvider) => value.Length;
            }

            public sealed class StaticExtension(string member) : System.Windows.Markup.MarkupExtension
            {
                public override object ProvideValue(System.IServiceProvider serviceProvider) => member.Length;
            }
        }
        """;
}
