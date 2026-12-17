using System.Windows;

namespace ProtoLink.Communicator.Windows.Utilities;

/// <summary>
/// NLI1 — after narrow panel switch (GridLength / Visibility / Back XOR), force a synchronous
/// measure+arrange so the target panel and shell ← paint before the next SizeChanged.
/// Complements CLOSED E9h/MBP1/QBP1/TWX1 (product rules stay); this is layout timing only.
/// </summary>
public static class NarrowPanelLayoutInvalidate
{
    /// <summary>
    /// Mark the surface dirty and run layout now. When hosted in a Window, also nudge the
    /// shell so TabToolbar ← (MBP1/QBP1) remeasures with Visibility changes.
    /// </summary>
    public static void AfterPanelSwitch(UIElement? surfaceRoot)
    {
        if (surfaceRoot == null)
            return;

        surfaceRoot.InvalidateMeasure();
        surfaceRoot.InvalidateArrange();
        surfaceRoot.UpdateLayout();

        if (surfaceRoot is not DependencyObject d)
            return;

        var window = Window.GetWindow(d);
        if (window == null || ReferenceEquals(window, surfaceRoot))
            return;

        // Second pass: shell TabToolbar ← / content host may still be dirty after the
        // surface XOR (Messenger remint2 — compact chat overlays column 0 after window nudge).
        window.InvalidateMeasure();
        window.InvalidateArrange();
        window.UpdateLayout();
        surfaceRoot.InvalidateMeasure();
        surfaceRoot.UpdateLayout();
    }
}
