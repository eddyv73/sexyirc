using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SexyIRC.App.Presentation;

namespace SexyIRC.App.Views;

/// <summary>
/// A 4 px strip over the border of a pane: dragging it resizes <see cref="Target"/>, double-click restores the default.
/// The pointer is measured in window coordinates, which stay put while the border moves with the width.
/// </summary>
public sealed class ResizeGrip : Border
{
    private double _startX;
    private double _startWidth;
    private bool _dragging;

    public ResizeGrip()
    {
        Width = 4;
        Background = Brushes.Transparent;              // transparent still receives the pointer
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        DoubleTapped += OnDoubleTap;
    }

    /// <summary>The pane whose width changes.</summary>
    public Control? Target { get; set; }

    public PaneLimits Limits { get; set; } = PaneWidths.Tree;

    /// <summary>Tree: the border is on its right, so moving right widens it. Nicks: the opposite.</summary>
    public bool GrowsToTheRight { get; set; }

    /// <summary>The widest the pane can be right now; null means <see cref="PaneLimits.Max"/>.</summary>
    public Func<double>? MaxNow { get; set; }

    /// <summary>The width after a drag ends or was reset (to save it).</summary>
    public event EventHandler<double>? WidthCommitted;

    /// <summary>Back to the default width.</summary>
    public void Reset()
    {
        if (Target is null) return;
        Target.Width = Limits.Default;
        WidthCommitted?.Invoke(this, Target.Width);
    }

    private double WindowX(PointerEventArgs e) => e.GetPosition(TopLevel.GetTopLevel(this)).X;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Target is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        _startX = WindowX(e);
        _startWidth = Target.Bounds.Width;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || Target is null) return;
        double dx = WindowX(e) - _startX;
        double max = Math.Max(Limits.Min, MaxNow?.Invoke() ?? Limits.Max);
        Target.Width = Math.Clamp(_startWidth + (GrowsToTheRight ? dx : -dx), Limits.Min, max);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        Commit();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_dragging) return;
        _dragging = false;
        Commit();
    }

    // A click without movement changes nothing and saves nothing.
    private void Commit()
    {
        if (Target is not null && Target.Width != _startWidth) WidthCommitted?.Invoke(this, Target.Width);
    }

    private void OnDoubleTap(object? sender, TappedEventArgs e)
    {
        Reset();
        e.Handled = true;
    }
}
