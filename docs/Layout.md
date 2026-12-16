# Responsive layout in WPF

The optional `TypedXaml.Wpf.Controls` package includes `ResponsiveWrapPanel` and `Layout.HideBelow`. Declare `xmlns:ui="clr-namespace:TypedXaml.Wpf.Controls;assembly=TypedXaml.Wpf.Controls"` on the view.

~~~xml
<ui:ResponsiveWrapPanel ItemMinWidth="220" Spacing="12" StretchItems="True">
    <Button Content="Check out" />
    <Button Content="Return" />
    <Button Content="Show history" ui:Layout.HideBelow="452" />
</ui:ResponsiveWrapPanel>
~~~

On stock WPF children, compact views importing the controls namespace can also use `HideBelow="452"`. Use `ui:Layout.HideBelow` for custom controls.

The panel fits as many columns as the available width allows. At 684 device-independent pixels, three 220-pixel slots fit with two gaps of 12. At 500, each column takes 244 and the third item starts a second row. Below 452, the example hides the history button and stacks the other two. Use a parent that gives the panel a finite width, such as a stretching `Grid` column.

| Property | Default | Behavior |
| --- | --- | --- |
| `ItemMinWidth` | `160` | Positive minimum slot width used for wrapping. A single column can shrink further to fit a narrow parent. |
| `Spacing` | `0` | Nonnegative gap between items and between rows. Outer padding belongs on the parent. |
| `StretchItems` | `True` | Distribute width evenly. The last row keeps the same column widths. Set to `False` for natural item widths subject to the minimum. |

Rows take the height of their tallest item. Child margins, explicit sizes and alignment still follow WPF rules. A collapsed item leaves no gap. A hidden item reserves its slot. With unlimited horizontal space the panel measures one row using natural widths. This panel lays out every child, so use a virtualizing list for large collections.

## Hide secondary content when space is tight

`ui:Layout.HideBelow` also works on direct children of stock WPF panels. A threshold of zero disables the rule. The threshold uses the parent panel's actual width, including when the child occupies a single grid column.

~~~xml
<Grid>
    <TextBlock Text="Equipment" />
    <TextBlock Text="Last reviewed today" HorizontalAlignment="Right"
               Visibility="{Binding ReviewVisibility}"
               ui:Layout.HideBelow="480" />
</Grid>
~~~

Below 480 the second label collapses. At 480 or wider it follows the latest value of `ReviewVisibility`, including changes made while narrow. The rule uses a zero-duration WPF animation to preserve the original binding and avoid writing to a two-way source. Avoid other animations on the same `Visibility` property. Give the parent a width independent of the hidden item's desired size so that it can grow again.
