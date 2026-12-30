#nullable enable
using System;
using System.Collections.Generic;

namespace RollCallApp.WinUI3.Motion;

public sealed record LiquidGlassMenuEntry(
    string Id,
    string Label,
    string? Detail = null,
    bool IsSeparator = false,
    bool IsChecked = false,
    bool HasSubmenu = false,
    string? SubmenuKey = null,
    bool IsAccent = false);

public sealed class LiquidGlassMenuCardState
{
    public string Key { get; }
    public IReadOnlyList<LiquidGlassMenuEntry> Items { get; }
    public double BaseWidthDip { get; }
    public double AnchorYOffsetDip { get; }
    public LiquidGlassSpring OpenSpring { get; } = new(LiquidGlassSpringSpec.MenuOpen, 0.0);
    public LiquidGlassSpring CornerSpring { get; } = new(LiquidGlassSpringSpec.MenuCorners, 0.0);
    public LiquidGlassSpring DepthSpring { get; } = new(LiquidGlassSpringSpec.MenuUnfold, 0.0);
    public int HoveredItemIndex { get; set; } = -1;
    public int ActiveSubmenuRowIndex { get; set; } = -1;

    public LiquidGlassMenuCardState(
        string key,
        IReadOnlyList<LiquidGlassMenuEntry> items,
        double baseWidthDip,
        double anchorYOffsetDip = 0.0)
    {
        Key = key;
        Items = items;
        BaseWidthDip = baseWidthDip;
        AnchorYOffsetDip = anchorYOffsetDip;
    }

    public double ComputeHeightDip()
    {
        double h = LiquidGlassMenuPhysics.CardPaddingY * 2.0;
        for (int i = 0; i < Items.Count; i++)
        {
            h += Items[i].IsSeparator
                ? LiquidGlassMenuPhysics.SeparatorHeightDip
                : LiquidGlassMenuPhysics.RowHeightDip;
        }

        return h;
    }
}

public readonly record struct ComputedMenuCardLayout(
    LiquidGlassMenuCardState Card,
    GlassRoundedRect Rect,
    double Scale,
    double Alpha,
    double DimOverlayAlpha,
    double ChevronTurnRad);

/// <summary>
/// Pure-C# cascading melt-drop menu stack physics for Apple Liquid Glass:
/// - Root card melts out of the 36x36 [⋮] glass marble (corner morph 18 -&gt; 22dp)
/// - Entering a submenu recedes parent cards by 0.95^depth with subtle dim overlay
/// - Child card unfolds 1.12x horizontally, clamps cleanly inside viewport bounds,
///   and rotates the parent's chevron 90 degrees (0.25 turn) clockwise
/// </summary>
public sealed class LiquidGlassMenuPhysics
{
    public const double RowHeightDip = 32.0;
    public const double SeparatorHeightDip = 9.0;
    public const double CardPaddingX = 6.0;
    public const double CardPaddingY = 6.0;
    public const double CardCornerRadiusDip = 20.0;
    public const double ParentRecedeScaleFactor = 0.95;
    public const double ChildUnfoldWidthMultiplier = 1.12;
    public const double ChevronOpenRadians = Math.PI * 0.5; // 90 deg = 0.25 turn

    private readonly List<LiquidGlassMenuCardState> _stack = new();
    private bool _isClosing;

    public bool IsOpen => _stack.Count > 0 && !_isClosing;
    public bool HasVisibleCards => _stack.Count > 0;
    public int Depth => _stack.Count;
    public IReadOnlyList<LiquidGlassMenuCardState> Stack => _stack;

    public void OpenRoot(IReadOnlyList<LiquidGlassMenuEntry> items, double widthDip = 216.0, bool animate = true)
    {
        _stack.Clear();
        _isClosing = false;
        var root = new LiquidGlassMenuCardState("root", items, widthDip, 0.0);
        if (animate)
        {
            root.OpenSpring.Snap(0.0);
            root.OpenSpring.Target = 1.0;
            root.CornerSpring.Snap(0.0);
            root.CornerSpring.Target = 1.0;
            root.DepthSpring.Snap(0.0);
        }
        else
        {
            root.OpenSpring.Snap(1.0);
            root.CornerSpring.Snap(1.0);
            root.DepthSpring.Snap(0.0);
        }

        _stack.Add(root);
    }

    public void PushSubmenu(
        string key,
        IReadOnlyList<LiquidGlassMenuEntry> items,
        int parentRowIndex,
        double widthDip = 188.0,
        bool animate = true)
    {
        if (_stack.Count == 0)
        {
            return;
        }

        // Replace existing sibling submenu if pushing at same depth
        if (_stack.Count > 1 && _stack[^1].Key == key)
        {
            return;
        }

        while (_stack.Count > 1)
        {
            _stack.RemoveAt(_stack.Count - 1);
        }

        LiquidGlassMenuCardState parent = _stack[0];
        parent.ActiveSubmenuRowIndex = parentRowIndex;
        double offsetY = ComputeRowTopOffset(parent, parentRowIndex);

        var child = new LiquidGlassMenuCardState(key, items, widthDip, offsetY);
        if (animate)
        {
            child.OpenSpring.Snap(0.0);
            child.OpenSpring.Target = 1.0;
            child.CornerSpring.Snap(0.0);
            child.CornerSpring.Target = 1.0;
        }
        else
        {
            child.OpenSpring.Snap(1.0);
            child.CornerSpring.Snap(1.0);
        }

        _stack.Add(child);
        UpdateDepthTargets(animate);
    }

    public void PopSubmenu(bool animate = true)
    {
        if (_stack.Count <= 1)
        {
            return;
        }

        _stack.RemoveAt(_stack.Count - 1);
        _stack[^1].ActiveSubmenuRowIndex = -1;
        UpdateDepthTargets(animate);
    }

    public void Close(bool animate = true)
    {
        if (_stack.Count == 0)
        {
            return;
        }

        if (!animate)
        {
            _stack.Clear();
            _isClosing = false;
            return;
        }

        _isClosing = true;
        for (int i = 0; i < _stack.Count; i++)
        {
            _stack[i].OpenSpring.Target = 0.0;
            _stack[i].CornerSpring.Target = 0.0;
        }
    }

    public bool IsAnimating
    {
        get
        {
            for (int i = 0; i < _stack.Count; i++)
            {
                LiquidGlassMenuCardState c = _stack[i];
                if (!c.OpenSpring.IsSettled() || !c.CornerSpring.IsSettled() || !c.DepthSpring.IsSettled())
                {
                    return true;
                }
            }

            return _isClosing && _stack.Count > 0;
        }
    }

    public void Step(double dtSeconds)
    {
        if (_stack.Count == 0)
        {
            return;
        }

        bool allClosed = _isClosing;
        for (int i = 0; i < _stack.Count; i++)
        {
            LiquidGlassMenuCardState c = _stack[i];
            c.OpenSpring.Step(dtSeconds);
            c.CornerSpring.Step(dtSeconds);
            c.DepthSpring.Step(dtSeconds);
            if (_isClosing && c.OpenSpring.Value > 0.02)
            {
                allClosed = false;
            }
        }

        if (allClosed)
        {
            _stack.Clear();
            _isClosing = false;
        }
    }

    public bool MoveSelection(int delta)
    {
        if (!IsOpen || _stack.Count == 0 || delta == 0)
        {
            return false;
        }

        LiquidGlassMenuCardState top = _stack[^1];
        IReadOnlyList<LiquidGlassMenuEntry> items = top.Items;
        int count = items.Count;
        if (count == 0)
        {
            return false;
        }

        int step = delta > 0 ? 1 : -1;
        int start = top.HoveredItemIndex;
        if (start < 0 || start >= count)
        {
            start = step > 0 ? -1 : count;
        }

        for (int attempt = 0; attempt < count; attempt++)
        {
            int next = ((start + step * (attempt + 1)) % count + count) % count;
            if (!items[next].IsSeparator)
            {
                top.HoveredItemIndex = next;
                return true;
            }
        }

        return false;
    }

    public LiquidGlassMenuEntry? GetSelectedEntry(out int cardIndex, out int rowIndex)
    {
        cardIndex = -1;
        rowIndex = -1;
        if (!IsOpen || _stack.Count == 0)
        {
            return null;
        }

        cardIndex = _stack.Count - 1;
        LiquidGlassMenuCardState top = _stack[cardIndex];
        rowIndex = top.HoveredItemIndex;
        if (rowIndex >= 0 && rowIndex < top.Items.Count && !top.Items[rowIndex].IsSeparator)
        {
            return top.Items[rowIndex];
        }

        return null;
    }

    public bool TryOpenSelectedSubmenu(
        Func<string, IReadOnlyList<LiquidGlassMenuEntry>> buildSubmenu,
        double widthDip = 178.0,
        bool animate = true)
    {
        LiquidGlassMenuEntry? selected = GetSelectedEntry(out _, out int rowIndex);
        if (selected is null || !selected.HasSubmenu || string.IsNullOrEmpty(selected.SubmenuKey))
        {
            return false;
        }

        IReadOnlyList<LiquidGlassMenuEntry> subItems = buildSubmenu(selected.SubmenuKey);
        PushSubmenu(selected.SubmenuKey, subItems, rowIndex, widthDip, animate);
        if (_stack.Count > 1)
        {
            MoveSelection(1);
        }

        return true;
    }

    /// <summary>
    /// Computes viewport-clamped rectangles, 0.95^d parent recession, 1.12x child unfold,
    /// and 90-degree chevron turn for every active card in the cascading menu stack.
    /// </summary>
    public ComputedMenuCardLayout[] ComputeCardLayouts(
        GlassRoundedRect anchorButton,
        double viewportWidth,
        double viewportHeight,
        double margin = 12.0)
    {
        if (_stack.Count == 0)
        {
            return Array.Empty<ComputedMenuCardLayout>();
        }

        var list = new List<ComputedMenuCardLayout>(_stack.Count);
        ComputeCardLayouts(anchorButton, viewportWidth, viewportHeight, list, margin);
        return list.ToArray();
    }

    public void ComputeCardLayouts(
        GlassRoundedRect anchorButton,
        double viewportWidth,
        double viewportHeight,
        List<ComputedMenuCardLayout> output,
        double margin = 12.0)
    {
        output.Clear();
        if (_stack.Count == 0)
        {
            return;
        }

        // Root card drops directly below [⋮] right-aligned with the marble.
        // When a cascading submenu opens in a compact viewport, smoothly glide the receding
        // parent rightward proportional to rootDepth so parent and child sit cleanly side-by-side
        // with a crisp 10dp air gap and zero overlap.
        LiquidGlassMenuCardState root = _stack[0];
        double rootOpen = LiquidGlassSpring.Clamp01(root.OpenSpring.Value);
        double rootDepth = Math.Max(0.0, root.DepthSpring.Value);
        double rootScale = Math.Pow(ParentRecedeScaleFactor, rootDepth) * (0.86 + 0.14 * rootOpen);
        double rootH = root.ComputeHeightDip();
        double rootW = root.BaseWidthDip;

        double rootX = anchorButton.Right - rootW;
        double rootY = anchorButton.Bottom + 8.0 - (1.0 - rootOpen) * 10.0;
        rootX = ClampToViewport(rootX, rootW, viewportWidth, margin);
        rootY = ClampToViewport(rootY, rootH, viewportHeight, margin);

        double rootCorner = LiquidGlassSpring.Lerp(18.0, CardCornerRadiusDip, LiquidGlassSpring.Clamp01(root.CornerSpring.Value));
        double rootScaledW = rootW * rootScale;
        double rootScaledH = rootH * rootScale;
        double rootRectX = rootX + (rootW - rootScaledW) * 0.5;
        double rootRectY = rootY + (rootH - rootScaledH) * 0.5;

        const double cascadeGap = 10.0;
        if (_stack.Count > 1)
        {
            LiquidGlassMenuCardState topChild = _stack[1];
            double childOpen = LiquidGlassSpring.Clamp01(topChild.OpenSpring.Value);
            double childUnfoldW = Math.Round(topChild.BaseWidthDip * LiquidGlassSpring.Lerp(0.92, ChildUnfoldWidthMultiplier, childOpen));
            if (rootRectX - childUnfoldW - cascadeGap < margin)
            {
                double pairW = childUnfoldW + cascadeGap + rootScaledW;
                double targetPairLeft = Math.Max(margin, (viewportWidth - pairW) * 0.5);
                double targetRootRectX = Math.Min(viewportWidth - margin - rootScaledW, targetPairLeft + childUnfoldW + cascadeGap);
                rootRectX = LiquidGlassSpring.Lerp(rootRectX, targetRootRectX, Math.Min(1.0, rootDepth));
            }
        }

        double rootDim = Math.Min(0.24, rootDepth * 0.14);
        double rootChevronRad = Math.Min(1.0, rootDepth) * ChevronOpenRadians;

        output.Add(new ComputedMenuCardLayout(
            root,
            new GlassRoundedRect(rootRectX, rootRectY, rootScaledW, rootScaledH, rootCorner),
            rootScale,
            Alpha: LiquidGlassSpring.Clamp01(rootOpen * 1.35),
            DimOverlayAlpha: rootDim,
            ChevronTurnRad: rootChevronRad));

        // Nested cascading submenu card(s): unfold horizontally (1.12x) to the left of root (or right if clamped)
        for (int i = 1; i < _stack.Count; i++)
        {
            LiquidGlassMenuCardState card = _stack[i];
            double open = LiquidGlassSpring.Clamp01(card.OpenSpring.Value);
            double depth = Math.Max(0.0, card.DepthSpring.Value);
            double scale = Math.Pow(ParentRecedeScaleFactor, depth) * (0.88 + 0.12 * open);

            // Unfold slightly wider (up to 1.12x at peak settle) for iOS cascading prominence
            double unfoldFactor = LiquidGlassSpring.Lerp(0.92, ChildUnfoldWidthMultiplier, open);
            double w = Math.Round(card.BaseWidthDip * unfoldFactor);
            double h = card.ComputeHeightDip();

            GlassRoundedRect parentRect = output[i - 1].Rect;
            double preferredLeftX = parentRect.X - w - cascadeGap;
            double preferredRightX = parentRect.Right + cascadeGap;
            double x = preferredLeftX >= margin
                ? preferredLeftX
                : (preferredRightX + w <= viewportWidth - margin ? preferredRightX : ClampToViewport(preferredLeftX, w, viewportWidth, margin));
            double y = ClampToViewport(parentRect.Y + card.AnchorYOffsetDip - 6.0, h, viewportHeight, margin);

            double scaledW = w * scale;
            double scaledH = h * scale;
            double rectX = x + (w - scaledW) * 0.5;
            double rectY = y + (h - scaledH) * 0.5;

            output.Add(new ComputedMenuCardLayout(
                card,
                new GlassRoundedRect(rectX, rectY, scaledW, scaledH, CardCornerRadiusDip),
                scale,
                Alpha: LiquidGlassSpring.Clamp01(open * 1.35),
                DimOverlayAlpha: Math.Min(0.24, depth * 0.14),
                ChevronTurnRad: Math.Min(1.0, depth) * ChevronOpenRadians));
        }
    }

    public static int HitTestRowIndex(ComputedMenuCardLayout cardLayout, double px, double py)
    {
        if (!cardLayout.Rect.ContainsPoint(px, py))
        {
            return -1;
        }

        double localY = (py - cardLayout.Rect.Y) / Math.Max(0.1, cardLayout.Scale);
        double cursorY = CardPaddingY;
        IReadOnlyList<LiquidGlassMenuEntry> items = cardLayout.Card.Items;
        for (int i = 0; i < items.Count; i++)
        {
            double h = items[i].IsSeparator ? SeparatorHeightDip : RowHeightDip;
            if (!items[i].IsSeparator && localY >= cursorY && localY < cursorY + h)
            {
                return i;
            }

            cursorY += h;
        }

        return -1;
    }

    public static double ComputeRowTopOffset(LiquidGlassMenuCardState card, int rowIndex)
    {
        double y = CardPaddingY;
        int limit = Math.Min(rowIndex, card.Items.Count);
        for (int i = 0; i < limit; i++)
        {
            y += card.Items[i].IsSeparator ? SeparatorHeightDip : RowHeightDip;
        }

        return y;
    }

    private void UpdateDepthTargets(bool animate)
    {
        int topIndex = _stack.Count - 1;
        for (int i = 0; i < _stack.Count; i++)
        {
            double depthFromTop = topIndex - i;
            if (animate)
            {
                _stack[i].DepthSpring.Target = depthFromTop;
            }
            else
            {
                _stack[i].DepthSpring.Snap(depthFromTop);
            }
        }
    }

    private static double ClampToViewport(double pos, double size, double viewportSize, double margin)
    {
        if (viewportSize <= size + margin * 2.0)
        {
            return Math.Max(4.0, (viewportSize - size) * 0.5);
        }

        return Math.Clamp(pos, margin, viewportSize - size - margin);
    }
}
