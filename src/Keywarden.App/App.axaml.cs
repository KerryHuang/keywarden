using Avalonia;
using Avalonia.Markup.Xaml;

namespace Keywarden.App;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);
}
