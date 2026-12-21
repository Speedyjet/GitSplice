using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GitSplice.App.Views;

public partial class CompareWindow : Window
{
    public CompareWindow()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);
    }
}
