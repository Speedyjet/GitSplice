using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GitSplice.App.Views;

public partial class PullRequestWindow : Window
{
    public PullRequestWindow()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);
    }
}
