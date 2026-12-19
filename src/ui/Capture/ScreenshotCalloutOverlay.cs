using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Demo;

namespace WindPark.UI.Capture;

/// <summary>
/// Renders optional auto-tracked tutorial &amp; promotional callouts (highlight boxes, rings,
/// spotlight dimming, numbered badges, and label pills) directly onto a DrawingVisual using
/// live TransformToAncestor coordinates of named WP_* elements—ensuring callouts never drift
/// when UI layout changes.
/// </summary>
public static class ScreenshotCalloutOverlay
{
    public static DrawingVisual? BuildOverlayVisual(
        Visual captureRoot,
        Size captureSize,
        Vector originOffset,
        IReadOnlyList<ScreenshotAnnotationSpec>? annotations,
        double pixelsPerDip = 1.0)
    {
        if (annotations is null || annotations.Count == 0)
        {
            return null;
        }

        var resolved = new List<(ScreenshotAnnotationSpec Spec, Rect Bounds)>();
        foreach (var ann in annotations)
        {
            var el = FindNamedElement(captureRoot, ann.TargetElement);
            if (el is null || el.ActualWidth <= 1 || el.ActualHeight <= 1 || !el.IsVisible)
            {
                continue;
            }

            try
            {
                var transform = el.TransformToAncestor(captureRoot);
                var topLeft = transform.Transform(new Point(0, 0));
                var rect = new Rect(
                    topLeft.X - originOffset.X,
                    topLeft.Y - originOffset.Y,
                    el.ActualWidth,
                    el.ActualHeight);
                resolved.Add((ann, rect));
            }
            catch (InvalidOperationException)
            {
                // Target element is not connected to captureRoot visual tree; skip cleanly.
            }
        }

        if (resolved.Count == 0)
        {
            return null;
        }

        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();

        // 1. Optional spotlight veil dimming areas outside SPOTLIGHT targets.
        var spotlightTargets = resolved
            .Where(static r => string.Equals(r.Spec.Style, "SPOTLIGHT", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (spotlightTargets.Count > 0)
        {
            Geometry veil = new RectangleGeometry(new Rect(0, 0, captureSize.Width, captureSize.Height));
            foreach (var (_, rect) in spotlightTargets)
            {
                var padded = InflateClamped(rect, 6, captureSize);
                veil = new CombinedGeometry(
                    GeometryCombineMode.Exclude,
                    veil,
                    new RectangleGeometry(padded, 6, 6));
            }

            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(135, 5, 8, 13)), null, veil);
        }

        // 2. Draw crisp semantic highlight rings/boxes + numbered badges + label pills.
        foreach (var (ann, rawRect) in resolved)
        {
            Color accent = ResolveColor(ann.ColorToken);
            var padded = InflateClamped(rawRect, 4, captureSize);
            double cornerRadius = string.Equals(ann.Style, "RING", StringComparison.OrdinalIgnoreCase)
                ? Math.Min(padded.Width, padded.Height) * 0.35
                : 6.0;

            // Soft outer halo + crisp inner stroke.
            var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)), 7.0);
            var mainPen = new Pen(new SolidColorBrush(accent), 2.5);
            dc.DrawRoundedRectangle(null, glowPen, padded, cornerRadius, cornerRadius);
            dc.DrawRoundedRectangle(null, mainPen, padded, cornerRadius, cornerRadius);

            bool hasBadge = !string.IsNullOrWhiteSpace(ann.BadgeText);
            bool hasLabel = !string.IsNullOrWhiteSpace(ann.Label);
            if (!hasBadge && !hasLabel)
            {
                continue;
            }

            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            FormattedText? badgeFt = hasBadge
                ? new FormattedText(ann.BadgeText!.Trim(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 13.0, Brushes.White, pixelsPerDip)
                : null;
            FormattedText? labelFt = hasLabel
                ? new FormattedText(ann.Label!.Trim(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 12.0, Brushes.White, pixelsPerDip)
                : null;

            double badgeSize = badgeFt is not null ? Math.Max(24.0, badgeFt.Width + 12.0) : 0.0;
            double pillHeight = 24.0;
            double pillWidth = (badgeFt is not null ? badgeSize : 0.0)
                + (labelFt is not null ? labelFt.Width + 16.0 : 0.0)
                + (badgeFt is not null && labelFt is not null ? 4.0 : 0.0);

            Point anchor = ResolveAnchorPoint(padded, pillWidth, pillHeight, ann.LabelPosition, captureSize);

            if (badgeFt is not null && labelFt is null)
            {
                var center = new Point(anchor.X + badgeSize / 2.0, anchor.Y + badgeSize / 2.0);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(11, 16, 22)), new Pen(new SolidColorBrush(accent), 2.0), center, badgeSize / 2.0, badgeSize / 2.0);
                dc.DrawText(badgeFt, new Point(center.X - badgeFt.Width / 2.0, center.Y - badgeFt.Height / 2.0));
            }
            else
            {
                var pillRect = new Rect(anchor.X, anchor.Y, pillWidth, pillHeight);
                var pillBg = new SolidColorBrush(Color.FromArgb(240, 11, 16, 22));
                var pillPen = new Pen(new SolidColorBrush(accent), 1.6);
                dc.DrawRoundedRectangle(pillBg, pillPen, pillRect, 5.0, 5.0);

                double cursorX = pillRect.X;
                if (badgeFt is not null)
                {
                    var badgeRect = new Rect(cursorX, pillRect.Y, badgeSize, pillHeight);
                    dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, badgeRect, 4.0, 4.0);
                    var darkBadgeFt = new FormattedText(
                        ann.BadgeText!.Trim(),
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        typeface,
                        12.5,
                        new SolidColorBrush(Color.FromRgb(11, 16, 22)),
                        pixelsPerDip);
                    dc.DrawText(darkBadgeFt, new Point(badgeRect.X + (badgeRect.Width - darkBadgeFt.Width) / 2.0, badgeRect.Y + (badgeRect.Height - darkBadgeFt.Height) / 2.0));
                    cursorX += badgeSize + 6.0;
                }
                else
                {
                    cursorX += 8.0;
                }

                if (labelFt is not null)
                {
                    dc.DrawText(labelFt, new Point(cursorX, pillRect.Y + (pillHeight - labelFt.Height) / 2.0));
                }
            }
        }

        return visual;
    }

    public static FrameworkElement? FindNamedElement(DependencyObject root, string elementName)
    {
        if (root is FrameworkElement fe && string.Equals(fe.Name, elementName, StringComparison.Ordinal))
        {
            return fe;
        }

        if (root is FrameworkElement rootFe && rootFe.FindName(elementName) is FrameworkElement direct)
        {
            return direct;
        }

        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var found = FindNamedElement(child, elementName);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static IReadOnlyList<string> DiscoverWpElementNames(DependencyObject root)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        CollectNames(root, names);
        return names.ToList();
    }

    private static void CollectNames(DependencyObject node, ISet<string> names)
    {
        if (node is FrameworkElement fe
            && !string.IsNullOrWhiteSpace(fe.Name)
            && fe.Name.StartsWith("WP_", StringComparison.Ordinal))
        {
            names.Add(fe.Name);
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            CollectNames(VisualTreeHelper.GetChild(node, i), names);
        }
    }

    private static Color ResolveColor(string? token) =>
        (token ?? "ACCENT_TEAL").Trim().ToUpperInvariant() switch
        {
            "AMBER" => Color.FromRgb(245, 158, 11),
            "CRITICAL_RED" => Color.FromRgb(244, 63, 94),
            "NOMINAL_GREEN" => Color.FromRgb(34, 197, 94),
            "PURPLE" => Color.FromRgb(168, 85, 247),
            _ => Color.FromRgb(45, 212, 191)
        };

    private static Rect InflateClamped(Rect rect, double margin, Size bounds)
    {
        double left = Math.Max(2, rect.Left - margin);
        double top = Math.Max(2, rect.Top - margin);
        double right = Math.Min(bounds.Width - 2, rect.Right + margin);
        double bottom = Math.Min(bounds.Height - 2, rect.Bottom + margin);
        return new Rect(left, top, Math.Max(4, right - left), Math.Max(4, bottom - top));
    }

    private static Point ResolveAnchorPoint(Rect target, double pillW, double pillH, string? position, Size bounds)
    {
        string pos = (position ?? "TOP_LEFT").Trim().ToUpperInvariant();
        double x = pos is "TOP_RIGHT" or "BOTTOM_RIGHT"
            ? target.Right - pillW
            : target.Left;
        double y = pos is "BOTTOM_LEFT" or "BOTTOM_RIGHT"
            ? target.Bottom + 6.0
            : target.Top - pillH - 6.0;

        if (y < 4.0)
        {
            y = target.Bottom + 6.0;
        }
        if (y + pillH > bounds.Height - 4.0)
        {
            y = Math.Max(4.0, target.Top + 6.0);
        }

        x = Math.Clamp(x, 4.0, Math.Max(4.0, bounds.Width - pillW - 4.0));
        return new Point(x, y);
    }
}
