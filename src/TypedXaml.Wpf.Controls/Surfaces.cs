using System.Windows.Controls;

namespace TypedXaml.Wpf.Controls;

[TemplatedControl]
public sealed partial class Card : HeaderedContentControl { }

[TemplatedControl]
public sealed partial class Divider : Separator { }

[TemplatedControl]
public sealed partial class ExpandableSection : Expander { }

[TemplatedControl]
public sealed partial class ToggleSwitch : CheckBox { }
