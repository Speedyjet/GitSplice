using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class DiffView : UserControl
{
    public DiffView()
    {
        AvaloniaXamlLoader.Load(this);
        var list = this.FindControl<ListBox>("Lines")!;
        var side = this.FindControl<ListBox>("SideLines")!;

        list.SelectionChanged += (_, _) =>
        {
            if (Main is { } vm)
                vm.SelectedDiffLines = list.SelectedItems?.OfType<DiffLineViewModel>().ToList() ?? new List<DiffLineViewModel>();
        };
        side.SelectionChanged += (_, _) =>
        {
            if (Main is { } vm)
                vm.SelectedDiffLines = side.SelectedItems?.OfType<SideRowViewModel>().SelectMany(row => row.InlineLines).Distinct().ToList()
                                       ?? new List<DiffLineViewModel>();
        };

        void Keys(object? _, KeyEventArgs e)
        {
            if (Main is not { } vm || DataContext is not DiffViewModel diffView) return;
            if (e.Key == Key.S && diffView.CanStage) { vm.StageLinesCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.U && diffView.CanUnstage) { vm.UnstageLinesCommand.Execute(null); e.Handled = true; }
        }
        list.KeyDown += Keys;
        side.KeyDown += Keys;

        this.FindControl<Button>("StageBtn")!.Click += (_, _) => Main?.StageLinesCommand.Execute(null);
        this.FindControl<Button>("UnstageBtn")!.Click += (_, _) => Main?.UnstageLinesCommand.Execute(null);
        this.FindControl<Button>("DiscardBtn")!.Click += (_, _) => Main?.DiscardLinesCommand.Execute(null);
    }

    private MainViewModel? Main => TopLevel.GetTopLevel(this)?.DataContext as MainViewModel;
}
