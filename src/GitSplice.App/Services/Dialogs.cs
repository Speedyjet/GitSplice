using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace GitSplice.App.Services;

/// <summary>Small code-built dialogs (message, confirm, text input, simple forms, folder picker).</summary>
public static class Dialogs
{
    private static Window CreateShell(string title, double width = 460)
        => new()
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };

    private static StackPanel ButtonRow(params Button[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 14, 0, 0),
        };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    private static TextBlock Text(string text, bool wrap = true)
        => new() { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, Margin = new Thickness(0, 0, 0, 6) };

    public static async Task ShowMessageAsync(Window owner, string title, string message, bool isError = false)
    {
        var w = CreateShell(title, 560);
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) => w.Close();
        var body = new SelectableTextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = isError ? new FontFamily("Cascadia Mono, Consolas, Menlo, monospace") : FontFamily.Default,
            MaxHeight = 420,
        };
        w.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children = { new ScrollViewer { Content = body, MaxHeight = 420 }, ButtonRow(ok) },
        };
        UiScale.Attach(w);
        await w.ShowDialog(owner);
    }

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string okText = "OK", bool destructive = false)
    {
        var w = CreateShell(title, 520);
        var result = false;
        var ok = new Button { Content = okText, IsDefault = !destructive, MinWidth = 90 };
        if (destructive) ok.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = destructive, MinWidth = 90 };
        ok.Click += (_, _) => { result = true; w.Close(); };
        cancel.Click += (_, _) => w.Close();
        w.Content = new StackPanel { Margin = new Thickness(18), Children = { Text(message), ButtonRow(ok, cancel) } };
        UiScale.Attach(w);
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>Asks the user to choose between several options. Returns the chosen index or -1.</summary>
    public static async Task<int> ChooseAsync(Window owner, string title, string message, params string[] options)
    {
        var w = CreateShell(title, 560);
        var result = -1;
        var buttons = new List<Button>();
        for (int i = 0; i < options.Length; i++)
        {
            var idx = i;
            var b = new Button { Content = options[i], MinWidth = 80, IsDefault = i == 0 };
            b.Click += (_, _) => { result = idx; w.Close(); };
            buttons.Add(b);
        }
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => w.Close();
        buttons.Add(cancel);
        var row = ButtonRow(buttons.ToArray());
        w.Content = new StackPanel { Margin = new Thickness(18), Children = { Text(message), row } };
        UiScale.Attach(w);
        await w.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> PromptAsync(Window owner, string title, string label, string initial = "", bool multiline = false, string okText = "OK")
    {
        var w = CreateShell(title, multiline ? 620 : 460);
        string? result = null;
        var box = new TextBox
        {
            Text = initial,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 220 : double.NaN,
        };
        if (multiline) box.Classes.Add("mono");
        var ok = new Button { Content = okText, IsDefault = !multiline, MinWidth = 90 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        ok.Click += (_, _) => { result = box.Text ?? ""; w.Close(); };
        cancel.Click += (_, _) => w.Close();
        w.Content = new StackPanel { Margin = new Thickness(18), Children = { Text(label), box, ButtonRow(ok, cancel) } };
        w.Opened += (_, _) => { box.Focus(); if (!multiline) box.SelectAll(); };
        UiScale.Attach(w);
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>A field in a simple form dialog.</summary>
    public sealed class Field
    {
        public required string Label { get; init; }
        public string Value { get; set; } = "";
        public bool IsCheckbox { get; init; }
        public bool Checked { get; set; }
        public IReadOnlyList<string>? Choices { get; init; }
        public bool Multiline { get; init; }
        public string? Hint { get; init; }
    }

    /// <summary>Shows a form; returns false when cancelled. Field values are updated in place.</summary>
    public static async Task<bool> FormAsync(Window owner, string title, string? description, IReadOnlyList<Field> fields, string okText = "OK", Func<bool>? validate = null)
    {
        var w = CreateShell(title, 540);
        var ok = false;
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 4 };
        if (!string.IsNullOrEmpty(description)) panel.Children.Add(Text(description));
        var readers = new List<Action>();
        Control? first = null;

        foreach (var f in fields)
        {
            if (f.IsCheckbox)
            {
                var cb = new CheckBox { Content = f.Label, IsChecked = f.Checked };
                readers.Add(() => f.Checked = cb.IsChecked == true);
                panel.Children.Add(cb);
                continue;
            }
            panel.Children.Add(new TextBlock { Text = f.Label, Margin = new Thickness(0, 6, 0, 2) });
            if (f.Choices != null)
            {
                var combo = new ComboBox { ItemsSource = f.Choices, HorizontalAlignment = HorizontalAlignment.Stretch };
                combo.SelectedItem = f.Choices.Contains(f.Value) ? f.Value : f.Choices.FirstOrDefault();
                readers.Add(() => f.Value = combo.SelectedItem as string ?? "");
                panel.Children.Add(combo);
                first ??= combo;
            }
            else
            {
                var tb = new TextBox
                {
                    Text = f.Value,
                    Watermark = f.Hint,
                    AcceptsReturn = f.Multiline,
                    TextWrapping = f.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    Height = f.Multiline ? 140 : double.NaN,
                };
                readers.Add(() => f.Value = tb.Text ?? "");
                panel.Children.Add(tb);
                first ??= tb;
            }
        }

        var okBtn = new Button { Content = okText, IsDefault = true, MinWidth = 90 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        okBtn.Click += (_, _) =>
        {
            foreach (var r in readers) r();
            if (validate != null && !validate()) return;
            ok = true;
            w.Close();
        };
        cancel.Click += (_, _) => w.Close();
        panel.Children.Add(ButtonRow(okBtn, cancel));
        w.Content = panel;
        w.Opened += (_, _) => first?.Focus();
        UiScale.Attach(w);
        await w.ShowDialog(owner);
        return ok;
    }

    public static async Task<string?> PickFolderAsync(Window owner, string title)
    {
        var result = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return result.FirstOrDefault()?.TryGetLocalPath();
    }
}
