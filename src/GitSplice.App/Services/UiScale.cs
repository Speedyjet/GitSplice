using Avalonia.Controls;
using Avalonia.Media;

namespace GitSplice.App.Services;

/// <summary>Zooms every window (text, icons, spacing) by wrapping its content in a LayoutTransformControl.</summary>
public static class UiScale
{
    public static readonly double[] Steps = { 0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6, 1.8 };
    private static double _value = 1.0;
    public static event Action? Changed;

    public static double Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, Steps[0], Steps[^1]);
            if (Math.Abs(clamped - _value) < 0.001) return;
            _value = clamped;
            Changed?.Invoke();
        }
    }

    public static void ZoomIn() => Value = Steps.FirstOrDefault(step => step > _value + 0.001, Steps[^1]);
    public static void ZoomOut() => Value = Steps.LastOrDefault(step => step < _value - 0.001, Steps[0]);

    /// <summary>Call once the window's content is set (e.g. at the end of its constructor).</summary>
    public static void Attach(Window window)
    {
        if (window.Content is not Control content || content is LayoutTransformControl) return;
        var host = new LayoutTransformControl { LayoutTransform = new ScaleTransform(_value, _value) };
        window.Content = null;
        host.Child = content;
        window.Content = host;
        void Update() => host.LayoutTransform = new ScaleTransform(_value, _value);
        Changed += Update;
        window.Closed += (_, _) => Changed -= Update;
    }
}
