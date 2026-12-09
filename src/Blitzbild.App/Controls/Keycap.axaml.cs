using Avalonia;
using Avalonia.Controls;

namespace Blitzbild.App.Controls;

public partial class Keycap : UserControl
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<Keycap, string>(nameof(Text), string.Empty);

    public Keycap()
    {
        InitializeComponent();
    }

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
