// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using O5Kit.Behaviour;
using UnityEngine;
using UnityEngine.UI;

namespace O5Kit.Core;

/// <summary>
/// Keeps O5Kit and Overlayer UI rendering identical across Gamma and Linear Unity games.
/// On Gamma games every tracking/sync call is a no-op; on Linear games it enables
/// <c>Canvas.vertexColorAlwaysGammaSpace</c> (Unity 2022+/Unity 6) and compensates
/// hardware linear alpha blending via <see cref="CanvasRenderer.SetColor"/> without
/// mutating <see cref="Graphic.color"/>.
/// </summary>
public static class O5ColorSpace {
    private static bool? _isLinear;

    /// <summary>True when the host Unity player runs in Linear color space.</summary>
    public static bool IsLinear {
        get {
            if (_isLinear.HasValue) {
                return _isLinear.Value;
            }

            try {
                _isLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            } catch {
                _isLinear = false;
            }

            return _isLinear.Value;
        }
    }

    /// <summary>True when this Unity version supports <c>Canvas.vertexColorAlwaysGammaSpace</c>.</summary>
    public static bool HasGammaVertexColors => Runtime.HasGammaVertexColors;

    /// <summary>Forces vertex colors on <paramref name="canvas"/> to stay in gamma space when supported.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnableGammaVertexColors(Canvas? canvas) {
        if (!IsLinear || canvas == null) {
            return;
        }

        Runtime.EnableGammaVertexColors(canvas);
    }

    /// <summary>
    /// Registers <paramref name="canvas"/> for Linear-space color consistency.
    /// Does nothing when the host game already uses Gamma color space.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Track(Canvas? canvas, float fallbackBgLuma = 0.08f) {
        if (!IsLinear || canvas == null) {
            return;
        }

        Runtime.Track(canvas, fallbackBgLuma);
    }

    /// <summary>Unregisters <paramref name="canvas"/> when destroyed or disposed.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Untrack(Canvas? canvas) {
        if (!IsLinear || canvas == null) {
            return;
        }

        Runtime.Untrack(canvas);
    }

    /// <summary>IEC 61966-2-1 sRGB-to-Linear transfer function.</summary>
    public static float SrgbToLinear(float c) {
        c = Clamp01(c);
        return c <= 0.04045f
            ? c / 12.92f
            : (float)Math.Pow((c + 0.055d) / 1.055d, 2.4d);
    }

    /// <summary>IEC 61966-2-1 Linear-to-sRGB transfer function.</summary>
    public static float LinearToSrgb(float c) {
        c = Clamp01(c);
        return c <= 0.0031308f
            ? 12.92f * c
            : (float)((1.055d * Math.Pow(c, 1.0d / 2.4d)) - 0.055d);
    }

    /// <summary>Rec.709 relative luminance computed from sRGB components.</summary>
    public static float RelativeLuminance(Color c)
        => (0.2126f * Clamp01(c.r)) + (0.7152f * Clamp01(c.g)) + (0.0722f * Clamp01(c.b));

    /// <summary>
    /// Folds semi-transparent sRGB ancestor layers (ordered inner-to-outer) onto <paramref name="baseLuma"/>.
    /// </summary>
    public static float CompositeBackgroundLuminance(float baseLuma, IReadOnlyList<(float Luma, float Alpha)>? layersInnerToOuter) {
        float luma = Clamp01(baseLuma);
        if (layersInnerToOuter == null) {
            return luma;
        }

        for (int i = layersInnerToOuter.Count - 1; i >= 0; i--) {
            float a = Clamp01(layersInnerToOuter[i].Alpha);
            float layerLuma = Clamp01(layersInnerToOuter[i].Luma);
            luma = (a * layerLuma) + ((1f - a) * luma);
        }

        return luma;
    }

    /// <summary>
    /// Computes the <see cref="CanvasRenderer"/> multiplier color so hardware Linear blending
    /// over a surface of sRGB luminance <paramref name="bgLuma"/> matches Gamma-space blending.
    /// Returns <see cref="Color.white"/> for fully transparent or fully opaque foreground colors.
    /// </summary>
    public static Color ComputeLinearBlendTint(Color fg, float bgLuma, bool allowRgbBoost) {
        if (fg.a <= 0.001f || fg.a >= 0.999f) {
            return Color.white;
        }

        bgLuma = Clamp01(bgLuma);
        float fgY = RelativeLuminance(fg);
        float targetSrgb = (fg.a * fgY) + ((1f - fg.a) * bgLuma);
        float targetLin = SrgbToLinear(targetSrgb);
        float bgLin = SrgbToLinear(bgLuma);
        float fgLin = SrgbToLinear(fgY);

        if (Math.Abs(fgLin - bgLin) < 1e-4f) {
            return Color.white;
        }

        float aLin = Clamp01((targetLin - bgLin) / (fgLin - bgLin));
        float rgbScale = 1f;

        // Avoid 8-bit Color32 alpha quantization for ultra-faint light tints over dark UI:
        // scale vertex RGB slightly down so effective linear alpha rises above quantization floor.
        if (allowRgbBoost && aLin < 0.04f && fgY > Math.Max(0.45f, bgLuma + 0.25f)) {
            float newFgY = Math.Max(0.42f, bgLuma + 0.25f);
            float newFgLin = SrgbToLinear(newFgY);
            if (newFgLin > bgLin + 1e-4f) {
                float aBoost = (targetLin - bgLin) / (newFgLin - bgLin);
                if (aBoost <= 0.95f) {
                    rgbScale = newFgY / fgY;
                    aLin = aBoost;
                }
            }
        }

        float alphaScale = Math.Min(4f, aLin / fg.a);
        return new Color(rgbScale, rgbScale, rgbScale, alphaScale);
    }

    private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    /// <summary>Frames between two rebuilds of a graphic's cached background chain.</summary>
    internal const int ChainRefreshFrames = 60;

    /// <summary>Frames over which unchanged opaque graphics are re-examined once.</summary>
    internal const int RescanSlices = 8;

    /// <summary>Fully opaque and fully transparent foregrounds blend the same in both color spaces.</summary>
    internal static bool NeedsBlendTint(float combinedAlpha) => combinedAlpha > 0.001f && combinedAlpha < 0.999f;

    /// <summary>Spreads <paramref name="key"/> over 0..<paramref name="period"/>-1. Hashed: instance ids and pointers share their low bits.</summary>
    internal static int StaggerOffset(long key, int period)
        => (int)((((ulong)key * 0x9E3779B97F4A7C15UL) >> 33) % (ulong)period);

    /// <summary>True when slot <paramref name="index"/> belongs to the slice re-examined in <paramref name="frame"/>.</summary>
    internal static bool IsRescanTurn(int index, int frame) => (index + frame) % RescanSlices == 0;

    // Isolated in a nested type so pure-.NET test hosts can exercise the color math
    // and IsLinear guard without loading UnityEngine.UI / UnityEngine.UIModule assemblies.
    private static class Runtime {
        private const int GroupLookupFrames = 60;
        private const int PruneFrames = 300;

        /// <summary>A registered graphic and its sync state, at the graphic's index in <see cref="GraphicRegistry"/>.</summary>
        private struct Slot {
            public Graphic? Graphic;
            public GraphicEntry? Entry;
        }

        private sealed class TrackedCanvas {
            public readonly Canvas Canvas;
            public float FallbackBgLuma;

            // Managed copy of the registry list. Comparing against it finds new graphics without a lookup per graphic.
            public Slot[] Slots = new Slot[64];
            public int Count;

            // Alpha 0 on the canvas root hides everything below it.
            public CanvasGroup? RootGroup;
            public int GroupLookupFrame;
            public bool Hidden;

            public TrackedCanvas(Canvas canvas, float fallbackBgLuma) {
                Canvas = canvas;
                FallbackBgLuma = fallbackBgLuma;
                GroupLookupFrame = -GroupLookupFrames;
            }
        }

        private readonly struct AncestorNode {
            public readonly Graphic Bg;
            public readonly CanvasRenderer? Cr;
            public readonly Mask? Mask;

            public AncestorNode(Graphic bg, CanvasRenderer? cr, Mask? mask) {
                Bg = bg;
                Cr = cr;
                Mask = mask;
            }
        }

        private sealed class GraphicEntry {
            // Identity: an id or pointer can be reused once its object is gone. On IL2CPP this also keeps
            // the native object from being collected, so its pointer stays unique while the entry exists.
            public readonly Graphic Graphic;
            public readonly CanvasRenderer? Cr;
            public readonly Mask? Mask;
            public readonly TMPro.TMP_Text? SubText;
            public readonly bool IsEmpty;
            public readonly bool IsRawImage;
            public readonly int ChainStagger;
#if IL2CPP
            // Color sources readable as plain fields, skipping the interop call of the virtual getter.
            private readonly TMPro.TMP_Text? _textColor;
            private readonly bool _graphicColorField;
#endif
            /// <summary>A blend tint is applied. These entries sync every frame.</summary>
            public bool HasTint;
            public Color LastFg;
            public float LastBgLuma;
            public Color LastTint;
            public int BgChainFrame;
            public bool ChainStale = true;
            public List<AncestorNode>? Ancestors;

            public GraphicEntry(Graphic g, long key) {
                Graphic = g;
                ChainStagger = StaggerOffset(key, ChainRefreshFrames);
                IsEmpty = IsEmptyGraphic(g);
                if (IsEmpty) {
                    return;
                }

                Cr = g.canvasRenderer;
                Mask = g.GetComponent<Mask>();
                TMPro.TMP_SubMeshUI? sub = AsGraphic<TMPro.TMP_SubMeshUI>(g);
                if (sub != null) {
                    SubText = sub.textComponent;
                }
                IsRawImage = AsGraphic<RawImage>(g) != null;
#if IL2CPP
                _textColor = SubText ?? AsGraphic<TMPro.TMP_Text>(g);
                _graphicColorField = _textColor == null
                    && (IsRawImage || AsGraphic<Image>(g) != null || AsGraphic<Text>(g) != null);
#endif
            }

            public Color ReadColor() {
#if IL2CPP
                if (_textColor is not null) {
                    return _textColor.m_fontColor;
                }
                return _graphicColorField ? Graphic.m_Color : Graphic.color;
#else
                return SubText is not null ? SubText.color : Graphic.color;
#endif
            }

            public bool IsRendererAlive => IsAlive(Cr);
        }

        private static readonly PropertyInfo? VertexColorGammaProp =
            typeof(Canvas).GetProperty("vertexColorAlwaysGammaSpace");

        private static readonly List<TrackedCanvas> Tracked = new();
        // Outlives slots: a graphic keeps its tint state while disabled or moved to another canvas.
        private static readonly Dictionary<long, GraphicEntry> Entries = new();
        private static readonly List<long> DeadKeys = new();
        private static readonly List<(float Luma, float Alpha)> AncestorLayers = new(16);
        private static bool _hooked;
        private static Canvas.WillRenderCanvases? _renderHook;
        private static int _lastPruneFrame;

        public static bool HasGammaVertexColors => VertexColorGammaProp != null && VertexColorGammaProp.CanWrite;

        public static void EnableGammaVertexColors(Canvas canvas) {
            if (!HasGammaVertexColors) {
                return;
            }

            try {
                VertexColorGammaProp!.SetValue(canvas, true, null);
            } catch {
            }
        }

        public static void Track(Canvas canvas, float fallbackBgLuma) {
            EnableGammaVertexColors(canvas);

            int id = canvas.GetInstanceID();
            float clampedBg = Clamp01(fallbackBgLuma);
            for (int i = 0; i < Tracked.Count; i++) {
                if (Tracked[i].Canvas != null && Tracked[i].Canvas.GetInstanceID() == id) {
                    Tracked[i].FallbackBgLuma = clampedBg;
                    return;
                }
            }

            Tracked.Add(new TrackedCanvas(canvas, clampedBg));
            EnsureHook(true);
        }

        public static void Untrack(Canvas canvas) {
            int id = canvas.GetInstanceID();
            for (int i = Tracked.Count - 1; i >= 0; i--) {
                Canvas c = Tracked[i].Canvas;
                if (c == null || c.GetInstanceID() == id) {
                    Tracked.RemoveAt(i);
                }
            }

            if (Tracked.Count == 0) {
                EnsureHook(false);
                Entries.Clear();
            }
        }

        private static void EnsureHook(bool on) {
            if (on == _hooked) {
                return;
            }

#if IL2CPP
            _renderHook ??= Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Canvas.WillRenderCanvases>(new Action(SyncAll));
#else
            _renderHook ??= SyncAll;
#endif
            if (on) {
                try {
                    _ = CanvasUpdateRegistry.instance;
                } catch {
                }
                Canvas.willRenderCanvases += _renderHook;
            } else {
                Canvas.willRenderCanvases -= _renderHook;
            }

            _hooked = on;
        }

        private static void SyncAll() {
            int frame = Time.frameCount;
            for (int i = Tracked.Count - 1; i >= 0; i--) {
                TrackedCanvas tracked = Tracked[i];
                if (!tracked.Canvas) {
                    Tracked.RemoveAt(i);
                    continue;
                }

                if (!tracked.Canvas.isActiveAndEnabled) {
                    continue;
                }

                SyncCanvas(tracked, frame);
            }

            if (Tracked.Count == 0) {
                EnsureHook(false);
                Entries.Clear();
            } else if (frame - _lastPruneFrame >= PruneFrames) {
                _lastPruneFrame = frame;
                PruneDeadEntries();
            }
        }

        private static void PruneDeadEntries() {
            foreach (var kv in Entries) {
                if (!IsAlive(kv.Value.Graphic)) {
                    DeadKeys.Add(kv.Key);
                }
            }
            for (int i = 0; i < DeadKeys.Count; i++) {
                Entries.Remove(DeadKeys[i]);
            }
            DeadKeys.Clear();
        }

        private static void SyncCanvas(TrackedCanvas tracked, int frame) {
            if (frame - tracked.GroupLookupFrame >= GroupLookupFrames) {
                tracked.GroupLookupFrame = frame;
                tracked.RootGroup = tracked.Canvas.GetComponent<CanvasGroup>();
            }

            if (tracked.RootGroup != null && tracked.RootGroup.enabled && tracked.RootGroup.alpha <= 0.001f) {
                if (!tracked.Hidden) {
                    tracked.Hidden = true;
                    ClearTints(tracked);
                }
                return;
            }
            tracked.Hidden = false;

            var graphics = GraphicRegistry.GetGraphicsForCanvas(tracked.Canvas);
            if (graphics == null) {
                return;
            }

#if IL2CPP
            var col = graphics.TryCast<Il2CppSystem.Collections.Generic.ICollection<Graphic>>();
            int count = col != null ? col.Count : 0;
            bool reload = count != tracked.Count;
            // Reading the list costs an interop call per element, so it is reread when its length or its last
            // element (additions append) changed, and otherwise verified one slice per frame.
            if (!reload && count > 0) {
                reload = !Holds(tracked.Slots[count - 1], graphics[count - 1]);
                for (int i = 0; i < count && !reload; i++) {
                    reload = IsRescanTurn(i, frame) && !Holds(tracked.Slots[i], graphics[i]);
                }
            }
#else
            int count = graphics.Count;
            const bool reload = true;
#endif
            if (tracked.Slots.Length < count) {
                Array.Resize(ref tracked.Slots, Math.Max(count, tracked.Slots.Length * 2));
            }
            for (int i = count; i < tracked.Count; i++) {
                tracked.Slots[i] = default;
            }
            tracked.Count = count;

            Slot[] slots = tracked.Slots;
            for (int i = 0; i < count; i++) {
                bool rescan = IsRescanTurn(i, frame);
                if (reload) {
                    Graphic g = graphics[i];
                    if (!Holds(slots[i], g)) {
                        slots[i] = Bind(g);
                        rescan = true;
                    }
                }

                GraphicEntry? entry = slots[i].Entry;
                if (entry == null || entry.IsEmpty || !entry.IsRendererAlive) {
                    continue;
                }

                // Tinted graphics follow their background every frame. For the rest one alpha check per frame
                // catches the moment a fade starts, and the full pass runs on their slice only.
                if (!entry.HasTint && !rescan && !NeedsBlendTint(CombinedAlpha(entry))) {
                    continue;
                }

                if (entry.Graphic.isActiveAndEnabled) {
                    SyncGraphic(entry, tracked.FallbackBgLuma, frame);
                }
            }
        }

        private static bool Holds(in Slot slot, Graphic? g) {
#if IL2CPP
            return slot.Graphic is not null && g is not null && slot.Graphic.Pointer == g.Pointer;
#else
            return ReferenceEquals(slot.Graphic, g);
#endif
        }

        private static Slot Bind(Graphic? g) {
            if (g == null) {
                return default;
            }

#if IL2CPP
            long key = g.Pointer.ToInt64();
#else
            long key = g.GetInstanceID();
#endif
            if (!Entries.TryGetValue(key, out GraphicEntry? entry) || !IsSame(entry.Graphic, g)) {
                entry = new GraphicEntry(g, key);
                Entries[key] = entry;
            }

            // Registering again can mean a new parent.
            entry.ChainStale = true;
            return new Slot { Graphic = g, Entry = entry };
        }

        private static bool IsSame(Graphic known, Graphic g) {
#if IL2CPP
            return IsAlive(known) && known.Pointer == g.Pointer;
#else
            return ReferenceEquals(known, g);
#endif
        }

        private static bool IsAlive(UnityEngine.Object? o) {
#if IL2CPP
            // Same test as Unity's null check, as a field read.
            return o is not null && o.m_CachedPtr != IntPtr.Zero;
#else
            return o != null;
#endif
        }

        private static float CombinedAlpha(GraphicEntry entry)
            => Clamp01(entry.ReadColor().a) * Clamp01(entry.Cr!.GetInheritedAlpha());

        private static void ClearTints(TrackedCanvas tracked) {
            for (int i = 0; i < tracked.Count; i++) {
                GraphicEntry? entry = tracked.Slots[i].Entry;
                if (entry != null && entry.HasTint && entry.IsRendererAlive) {
                    ClearTint(entry);
                }
            }
        }

        private static void ClearTint(GraphicEntry entry) {
            if (entry.HasTint) {
                entry.Cr!.SetColor(Color.white);
                entry.HasTint = false;
            }
        }

        private static void SyncGraphic(GraphicEntry entry, float fallbackBgLuma, int frame) {
            if (entry.Mask != null && entry.Mask.enabled && !entry.Mask.showMaskGraphic) {
                ClearTint(entry);
                return;
            }

            float combinedAlpha = CombinedAlpha(entry);
            if (!NeedsBlendTint(combinedAlpha)) {
                ClearTint(entry);
                return;
            }

            CanvasRenderer cr = entry.Cr!;
            Color effectiveColor = entry.ReadColor();
            Color effectiveFg = new(effectiveColor.r, effectiveColor.g, effectiveColor.b, combinedAlpha);
            float bgLuma = FindBackgroundLuminance(entry, fallbackBgLuma, effectiveFg, frame);
            if (entry.HasTint
                && ColorsExact(entry.LastFg, effectiveFg)
                && Math.Abs(entry.LastBgLuma - bgLuma) < 0.005f
                && ColorsExact(cr.GetColor(), entry.LastTint)) {
                return;
            }

            bool allowRgbBoost = HasGammaVertexColors && !entry.IsRawImage;
            Color tint = ComputeLinearBlendTint(effectiveFg, bgLuma, allowRgbBoost);
            cr.SetColor(tint);
            entry.HasTint = true;
            entry.LastFg = effectiveFg;
            entry.LastBgLuma = bgLuma;
            entry.LastTint = tint;
        }

        // Walks to the scene root rather than the tracked canvas: a nested canvas with a transparent root is
        // drawn over its parent canvas, whose backgrounds then decide the luminance.
        private static void RefreshAncestorChain(GraphicEntry entry, int frame) {
            // A build after (re)registration is back-dated by the entry's own offset, so graphics shown
            // together do not all rebuild in the same later frame.
            entry.BgChainFrame = entry.ChainStale ? frame - entry.ChainStagger : frame;
            entry.ChainStale = false;
            if (entry.Ancestors == null) {
                entry.Ancestors = new List<AncestorNode>(4);
            } else {
                entry.Ancestors.Clear();
            }

            Transform? p = entry.Graphic.transform.parent;
            while (p != null) {
                Graphic? bg = p.GetComponent<Graphic>();
                if (bg != null && !IsSkippedBackgroundGraphic(bg)) {
                    entry.Ancestors.Add(new AncestorNode(bg, bg.canvasRenderer, p.GetComponent<Mask>()));
                }
                p = p.parent;
            }
        }

        private static float FindBackgroundLuminance(GraphicEntry entry, float fallbackBgLuma, Color fg, int frame) {
            if (entry.ChainStale || frame - entry.BgChainFrame >= ChainRefreshFrames) {
                RefreshAncestorChain(entry, frame);
            }

            AncestorLayers.Clear();
            float baseLuma = 0f;
            bool foundOpaque = false;

            List<AncestorNode> ancestors = entry.Ancestors!;
            for (int i = 0; i < ancestors.Count; i++) {
                AncestorNode node = ancestors[i];
                Graphic bg = node.Bg;
                if (bg == null || !bg.enabled) {
                    continue;
                }
                if (node.Cr != null && node.Cr.cull) {
                    continue;
                }
                if (node.Mask != null && node.Mask.enabled && !node.Mask.showMaskGraphic) {
                    continue;
                }

                Color c = bg.color;
                float alpha = Clamp01(c.a);
                if (alpha > 0.001f) {
                    float luma = RelativeLuminance(c);
                    if (alpha >= 0.995f) {
                        baseLuma = luma;
                        foundOpaque = true;
                        break;
                    }
                    AncestorLayers.Add((luma, alpha));
                }
            }

            if (!foundOpaque) {
                baseLuma = RelativeLuminance(fg) < 0.25f ? 0.45f : fallbackBgLuma;
            }

            float result = CompositeBackgroundLuminance(baseLuma, AncestorLayers);
            AncestorLayers.Clear();
            return result;
        }

        private static bool IsEmptyGraphic(Graphic g) {
#if IL2CPP
            if (g is EmptyGraphic) {
                return true;
            }
            return Il2CppInterop.Runtime.Il2CppClassPointerStore<EmptyGraphic>.NativeClassPtr != IntPtr.Zero
                && g.TryCast<EmptyGraphic>() != null;
#else
            return g is EmptyGraphic;
#endif
        }

        private static T? AsGraphic<T>(Graphic g) where T : Graphic {
#if IL2CPP
            return g as T ?? g.TryCast<T>();
#else
            return g as T;
#endif
        }

        private static bool IsSkippedBackgroundGraphic(Graphic bg)
            => IsEmptyGraphic(bg)
            || AsGraphic<TMPro.TMP_Text>(bg) != null
            || AsGraphic<TMPro.TMP_SubMeshUI>(bg) != null
            || AsGraphic<Text>(bg) != null;

        private static bool ColorsExact(Color a, Color b)
            => Math.Abs(a.r - b.r) < 1e-4f
            && Math.Abs(a.g - b.g) < 1e-4f
            && Math.Abs(a.b - b.b) < 1e-4f
            && Math.Abs(a.a - b.a) < 1e-4f;
    }
}
