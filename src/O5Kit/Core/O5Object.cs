// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using System.Collections.Generic;
using O5Kit.Behaviour;
using UnityEngine;
using UnityEngine.UI;

namespace O5Kit.Core;

/// <summary>Base of every O5Kit control. Tickable, blockable, disposable.</summary>
public abstract class O5Object : IO5TickSlot {
    private static readonly O5TickList<O5Object> _ticks = new();
    // Read by reflection as IList (Overlayer UIKeyboardNav, UISound). May contain null holes during TickAll.
    private static readonly List<O5Object?> _tickables = _ticks.Items;

    /// <summary>Owning kit context. Never shared across consumers.</summary>
    public O5Context Ctx { get; }

    /// <summary>Stable identifier for lookup and debugging.</summary>
    public string Id { get; }

    /// <summary>Root rect of the control.</summary>
    public RectTransform Rect { get; }

    /// <summary>Fired once when the control is disposed.</summary>
    public Action? OnDisposed;

    /// <summary>Whether <see cref="Dispose"/> has run.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// When set, the control auto-blocks/unblocks as the predicate flips.
    /// The owning context broadcasts via <see cref="O5Context.NotifyEnabledChanged"/>.
    /// </summary>
    public Func<bool>? EnabledWhen {
        get;
        set {
            if (field == value) {
                return;
            }

            if (field != null) {
                Ctx.EnabledChanged -= ApplyEnabled;
            }

            field = value;
            if (field != null) {
                Ctx.EnabledChanged += ApplyEnabled;
                SetBlocked(!field(), true);
            }
        }
    }

    /// <summary>Lazy canvas group used for blocking and fading.</summary>
    protected CanvasGroup CanvasGroup {
        get {
            if ((field == null || !field) && Rect != null && Rect) {
                field = Rect.GetComponent<CanvasGroup>() ?? Rect.gameObject.AddComponent<CanvasGroup>();
            }
            return field!;
        }
    }

    private ITweenHandle? _blockTween;

    /// <summary>Creates a control over an existing rect.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="rect">Root rect, usually built by <see cref="Factory.O5Factory"/>.</param>
    protected O5Object(O5Context ctx, string id, RectTransform rect) {
        Ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        Id = id;
        Rect = rect;
        Ctx.AddThemed(this);
        _createdFrame = Time.frameCount;
    }

    internal void HandleThemeTransitioned(O5Theme prev, O5Theme next) {
        if (IsDisposed || Rect == null || !Rect) {
            return;
        }
        OnThemeChanged(prev, next);
    }

    /// <summary>Called when the owning context's theme changes via <see cref="O5Context.SetTheme"/>.</summary>
    protected virtual void OnThemeChanged(O5Theme prev, O5Theme next) {
    }

    private void ApplyEnabled(bool enabled) {
        if (IsDisposed || EnabledWhen == null) {
            return;
        }

        SetBlocked(!enabled);
    }

    /// <summary>Dims and deactivates the control, or restores it.</summary>
    /// <param name="blocked">True to dim and block input.</param>
    /// <param name="noAnimate">Snap instead of fading.</param>
    public virtual void SetBlocked(bool blocked, bool noAnimate = false) {
        if (IsDisposed || Rect == null || !Rect) {
            return;
        }

        var group = CanvasGroup;
        if (group == null || !group) {
            return;
        }

        _blockTween?.Kill();

        float targetAlpha = blocked ? 0.4f : 1f;

        if (blocked) {
            _blockedGroups.Add(group);
        } else {
            _blockedGroups.Remove(group);
        }
        group.interactable = !blocked;
        group.blocksRaycasts = !blocked;

        if (noAnimate) {
            group.alpha = targetAlpha;
            return;
        }

        _blockTween = Ctx.Tween.TweenFloat(
            () => group ? group.alpha : targetAlpha,
            v => {
                if (!IsDisposed && group) {
                    group.alpha = v;
                }
            },
            targetAlpha, 0.2f);
    }

    // ---- external change bar ----

    /// <summary>Length of the change flash in seconds (OutExpo fade from full).</summary>
    public const float ChangeFlashDuration = 0.3f;
    private const float ChangeBarWidth = 3f;
    private const float ChangeBarInset = 4f;
    private const float ChangeBarFallbackGap = 10f;

    /// <summary>When false, <see cref="FlashExternalChange"/> does nothing (controls inside
    /// another control, such as a color picker's own sliders).</summary>
    public bool FlashOnExternalChange { get; set; } = true;

    /// <summary>Shown value for controls that aren't one of the value controls (which report
    /// their own through <see cref="ShownValue"/>).</summary>
    public Func<string?>? ValueProbe { get; set; }

    /// <summary>The value as displayed, for telling whether a rebuilt control now shows something
    /// else. Null when the control has no value.</summary>
    public virtual string? ShownValue => ValueProbe?.Invoke();

    // Groups dimmed by SetBlocked: change bars look through these (a locked field's bar stays
    // as bright as any other) but still follow real fades such as the window fading out.
    private static readonly HashSet<CanvasGroup> _blockedGroups = new();

    private readonly int _createdFrame;
    private CanvasGroup? _changeBarGroup;
    private Image? _changeBar;
    private ITweenHandle? _changeTween;
    private float _changeProgress = 1f;
    private float _changeStart = -1f;
    // Tween value minus shown progress: lets a new change rewind the bar without restarting the tween.
    private float _changeOffset;
    private float _changeTweenValue;
    private Vector3 _changePlacedAt;
    private Rect _changePlacedRect;
    private List<CanvasGroup>? _changeGroups;

    /// <summary>Seconds since the running change flash started, or -1 when none is showing.</summary>
    public float ChangeFlashElapsed {
        get {
            if (_changeStart < 0f || _changeProgress >= 1f) {
                return -1f;
            }
            return Time.unscaledTime - _changeStart;
        }
    }

    /// <summary>
    /// Lights a rounded bar in the empty gutter left of the control, as tall as the control
    /// (a little shorter), then fades it out: the value was changed from outside, not by the
    /// pointer on this control. Calling it again returns the running flash to full brightness.
    /// </summary>
    /// <param name="elapsed">Seconds already played (to carry a flash over to a rebuilt control).</param>
    public void FlashExternalChange(float elapsed = 0f) {
        if (IsDisposed || !FlashOnExternalChange || Rect == null || !Rect || !Rect.gameObject.activeInHierarchy) {
            return;
        }
        float start = Mathf.Clamp01(elapsed / ChangeFlashDuration);
        if (start >= 1f) {
            return;
        }

        bool running = _changeProgress < 1f && _changeBar && _changeTween is { IsAlive: true };
        var bar = EnsureChangeBar();
        if (!running || Rect.localPosition != _changePlacedAt || Rect.rect != _changePlacedRect) {
            _changePlacedAt = Rect.localPosition;
            _changePlacedRect = Rect.rect;
            PlaceChangeBar(bar);
        }

        _changeStart = Time.unscaledTime - elapsed;
        _changeProgress = start;
        if (running) {
            // A value synced every frame lands here: no new tween, no new layout pass.
            _changeOffset = _changeTweenValue - start;
            ApplyChangeBar();
            return;
        }

        CollectChangeGroups(bar.transform.parent);
        ApplyChangeBar();
        PlayChangeFade();
    }

    private void PlayChangeFade() {
        float from = _changeProgress;
        _changeOffset = 0f;
        _changeTweenValue = from;
        _changeTween?.Kill();
        _changeTween = Ctx.Tween.TweenFloat(
            () => from,
            v => {
                if (IsDisposed) {
                    return;
                }
                _changeTweenValue = v;
                _changeProgress = Mathf.Clamp01(v - _changeOffset);
                ApplyChangeBar();
            },
            1f, ChangeFlashDuration * (1f - from),
            () => {
                // Rewound while running: the tween is over but the fade is not.
                if (!IsDisposed && _changeProgress < 1f) {
                    PlayChangeFade();
                }
            },
            O5Ease.Linear);
    }

    /// <summary>For a control's own <c>Set(value, notify)</c>: flashes when the shown value
    /// changed and the call came from code (<paramref name="notify"/> false), not while the
    /// control is still being built.</summary>
    protected void FlashIfExternal(bool changed, bool notify) {
        if (changed && !notify && Time.frameCount != _createdFrame) {
            FlashExternalChange();
        }
    }

    private Image EnsureChangeBar() {
        if (_changeBar != null && _changeBar) {
            return _changeBar;
        }
        var go = new GameObject("ChangeBar");
        var rect = go.AddComponent<RectTransform>();
        // Beside the control, not inside it: a blocked (dimmed) control mustn't dim its bar.
        rect.SetParent(Rect.parent != null ? Rect.parent : Rect, false);
        go.AddComponent<LayoutElement>().ignoreLayout = true;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        var image = go.AddComponent<Image>();
        Ctx.Shapes.Assign(image, new O5Shape(ChangeBarWidth * 0.5f));
        image.type = Image.Type.Sliced;
        image.raycastTarget = false;
        image.color = Color.clear;
        _changeBarGroup = go.AddComponent<CanvasGroup>();
        _changeBarGroup.ignoreParentGroups = true;
        _changeBarGroup.interactable = false;
        _changeBarGroup.blocksRaycasts = false;
        _changeBar = image;
        return image;
    }

    private static readonly Vector3[] _corners = new Vector3[4];

    // Centred in the gutter: the left padding of the nearest layout around the control (a card's
    // content), or else the gap to the first ancestor that starts further left (a scroll view's inset).
    private void PlaceChangeBar(Image bar) {
        var rect = bar.rectTransform;
        // Reordering dirties the parent's layout: only when the bar would draw under its control.
        if (rect.parent == Rect.parent && rect.GetSiblingIndex() < Rect.GetSiblingIndex()) {
            rect.SetAsLastSibling();
        }
        Rect.GetWorldCornersSafe(_corners);
        float controlLeft = _corners[0].x;
        float? center = null;
        for (Transform? t = Rect.parent; t != null; t = t.parent) {
            var ancestor = t.AsRectTransform();
            if (ancestor == null) {
                continue;
            }
            var group = ancestor.GetComponent<LayoutGroup>();
            bool isHorizontal = group != null && (
#if IL2CPP
                group.TryCast<HorizontalLayoutGroup>() != null
#else
                group is HorizontalLayoutGroup
#endif
            );
            if (group != null && group.enabled && group.padding.left > 0 && !isHorizontal) {
                ancestor.GetWorldCornersSafe(_corners);
                float scale = ancestor.lossyScale.x;
                center = _corners[0].x + group.padding.left * 0.5f * scale;
                break;
            }
        }
        if (center == null) {
            float prevLeft = controlLeft;
            for (Transform? t = Rect.parent; t != null; t = t.parent) {
                var ancestor = t.AsRectTransform();
                if (ancestor == null) {
                    continue;
                }
                ancestor.GetWorldCornersSafe(_corners);
                float left = _corners[0].x;
                if (left < prevLeft - 0.5f * Mathf.Max(0.0001f, ancestor.lossyScale.x)) {
                    center = (left + prevLeft) * 0.5f;
                    break;
                }
                prevLeft = left;
            }
        }
        float worldX = center ?? controlLeft - ChangeBarFallbackGap * 0.5f * Rect.lossyScale.x;
        Rect.GetWorldCornersSafe(_corners);
        float worldY = (_corners[0].y + _corners[1].y) * 0.5f;
        var parent = rect.parent.AsRectTransform();
        float parentScaleY = parent != null ? Mathf.Max(0.0001f, parent.lossyScale.y) : 1f;
        float height = Rect.rect.height * Rect.lossyScale.y / parentScaleY;
        rect.sizeDelta = new Vector2(ChangeBarWidth, Mathf.Max(0f, height - ChangeBarInset * 2f));
        rect.position = new Vector3(worldX, worldY, Rect.position.z);
    }

    private void ApplyChangeBar() {
        if (_changeBar == null || !_changeBar) {
            return;
        }
        // OutExpo: bright at once, then a fast falloff.
        float alpha = _changeProgress >= 1f ? 0f : Mathf.Pow(2f, -10f * _changeProgress);
        Color c = Ctx.Theme.ObjectActive;
        c.a = alpha;
        _changeBar.color = c;
        if (_changeBarGroup != null && _changeBarGroup) {
            _changeBarGroup.alpha = alpha > 0f ? InheritedAlpha() : 1f;
        }
    }

    private void CollectChangeGroups(Transform? from) {
        _changeGroups ??= new List<CanvasGroup>();
        _changeGroups.Clear();
        for (Transform? t = from; t != null; t = t.parent) {
            var group = t.GetComponent<CanvasGroup>();
            if (group != null) {
                _changeGroups.Add(group);
            }
        }
    }

    // What the parents' canvas groups would multiply in, minus the dimming of blocked controls.
    private float InheritedAlpha() {
        float alpha = 1f;
        if (_changeGroups == null) {
            return alpha;
        }
        for (int i = 0; i < _changeGroups.Count; i++) {
            var group = _changeGroups[i];
            if (group == null || !group.enabled) {
                continue;
            }
            if (!_blockedGroups.Contains(group)) {
                alpha *= group.alpha;
            }
            if (group.ignoreParentGroups) {
                break;
            }
        }
        return alpha;
    }

    /// <summary>Releases tweens, tick registration and event hooks. Idempotent.</summary>
    public virtual void Dispose() {
        if (IsDisposed) {
            return;
        }

        IsDisposed = true;
        if (Rect != null && Rect && Rect.GetComponent<CanvasGroup>() is { } ownGroup) {
            _blockedGroups.Remove(ownGroup);
        }
        _blockTween?.Kill();
        _blockTween = null;
        _changeTween?.Kill();
        _changeTween = null;
        if (_changeBar != null && _changeBar) {
            UnityEngine.Object.Destroy(_changeBar.gameObject);
        }
        _changeBar = null;
        _changeGroups = null;
        if (EnabledWhen != null) {
            Ctx.EnabledChanged -= ApplyEnabled;
        }

        UnregisterTick();
        OnDisposed?.Invoke();
        OnDisposed = null;
    }

    /// <summary>Opts into per-frame <see cref="Tick"/> calls.</summary>
    protected void RegisterTick() {
        _tickObject = Rect ? Rect.gameObject : null;
        _ticksWhileInactive = this is O5Watcher || GetType().Assembly != typeof(O5Object).Assembly;
        _ticks.Add(this);
    }

    /// <summary>Opts out of per-frame <see cref="Tick"/> calls.</summary>
    protected void UnregisterTick() => _ticks.Remove(this);

    /// <summary>
    /// Whether <see cref="Tick"/> also runs while <see cref="Rect"/> is inactive in the hierarchy. Defaults to
    /// false for O5Kit's own controls, which get one trailing tick after they are hidden, and to true for
    /// <see cref="O5Watcher"/> and controls defined outside O5Kit.
    /// </summary>
    protected virtual bool TicksWhileInactive => _ticksWhileInactive;

    int IO5TickSlot.TickIndex { get; set; } = -1;

    private GameObject? _tickObject;
    private bool _ticksWhileInactive;
    private bool _tickedActive = true;
    private bool _tickFaultLogged;

    /// <summary>
    /// Disposes controls whose GameObject died without <see cref="Dispose"/>
    /// (e.g. a scene wipe that ignores DontDestroyOnLoad, as seen in
    /// Superliminal 2019.4) and drops them from the tick list. Otherwise a
    /// single dead control throws every frame and starves the rest.
    /// Returns the number removed.
    /// </summary>
    public static int PurgeDead() {
        _blockedGroups.RemoveWhere(group => group == null || !group);
        int removed = 0;
        for (int i = _ticks.Count - 1; i >= 0; i--) {
            // Disposing can drop more than one entry.
            O5Object? t = i < _ticks.Count ? _ticks[i] : null;
            if (t == null) {
                continue;
            }
            bool dead;
            try {
                dead = t.IsDisposed || t.Rect == null;
            } catch {
                dead = true;
            }
            if (!dead) {
                continue;
            }
            try {
                t.Dispose();
            } catch {
            }
            _ticks.Remove(t);
            removed++;
        }
        return removed;
    }

    /// <summary>Per-frame update for ticking controls. Called by <see cref="TickAll"/>.</summary>
    public virtual void Tick() {
    }

    private static readonly Action<O5Object> _tickOne = t => t.TickIfNeeded();

    /// <summary>Ticks every registered control. Call once per frame. An exception in one control does not stop the others.</summary>
    public static void TickAll() => _ticks.ForEach(_tickOne);

    private void TickIfNeeded() {
        try {
            if (!TicksWhileInactive) {
                bool active = _tickObject != null && _tickObject.activeInHierarchy;
                // The trailing tick lets a hidden control drop its hover and release its input focus.
                if (!active && !_tickedActive) {
                    return;
                }
                _tickedActive = active;
            }
            Tick();
        } catch (Exception e) {
            // A control destroyed without Dispose() fails here until PurgeDead(): expected, not worth a log.
            bool destroyed = _tickObject is not null && !_tickObject;
            if (!_tickFaultLogged && !destroyed) {
                _tickFaultLogged = true;
                Debug.LogError($"[O5Kit] Tick failed for '{Id}' ({GetType().Name}), further errors from it are not logged: {e}");
            }
        }
    }
}

/// <summary>Index storage for <see cref="O5TickList{T}"/>.</summary>
internal interface IO5TickSlot {
    /// <summary>Position in the list, or -1 when absent.</summary>
    int TickIndex { get; set; }
}

/// <summary>
/// Unordered list with O(1) removal through an index stored on the item. Items removed during
/// <see cref="ForEach"/> leave a hole that is closed afterwards, so no other item is skipped or visited twice.
/// </summary>
internal sealed class O5TickList<T> where T : class, IO5TickSlot {
    private readonly List<T?> _items = new();
    private int _iterating;
    private bool _holes;

    /// <summary>Underlying list instance for legacy reflection readers (may contain null holes while iterating).</summary>
    internal List<T?> Items => _items;

    /// <summary>Slots in use, including holes left during iteration.</summary>
    public int Count => _items.Count;

    /// <summary>Item at a slot, or null for a hole.</summary>
    public T? this[int index] => _items[index];

    /// <summary>Appends <paramref name="item"/>. No-op when already present.</summary>
    public void Add(T item) {
        if (item.TickIndex >= 0) {
            return;
        }
        item.TickIndex = _items.Count;
        _items.Add(item);
    }

    /// <summary>Removes <paramref name="item"/>. No-op when absent.</summary>
    public void Remove(T item) {
        int index = item.TickIndex;
        if (index < 0) {
            return;
        }
        item.TickIndex = -1;
        if (_iterating > 0) {
            _items[index] = null;
            _holes = true;
            return;
        }

        int last = _items.Count - 1;
        T? moved = _items[last];
        _items[index] = moved;
        _items.RemoveAt(last);
        if (index != last && moved != null) {
            moved.TickIndex = index;
        }
    }

    /// <summary>Visits every item, including ones added by <paramref name="visit"/>.</summary>
    public void ForEach(Action<T> visit) {
        _iterating++;
        try {
            for (int i = 0; i < _items.Count; i++) {
                T? item = _items[i];
                if (item != null) {
                    visit(item);
                }
            }
        } finally {
            if (--_iterating == 0 && _holes) {
                _holes = false;
                CloseHoles();
            }
        }
    }

    private void CloseHoles() {
        int kept = 0;
        for (int i = 0; i < _items.Count; i++) {
            T? item = _items[i];
            if (item != null) {
                item.TickIndex = kept;
                _items[kept++] = item;
            }
        }
        _items.RemoveRange(kept, _items.Count - kept);
    }
}
