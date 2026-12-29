// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using UnityEngine;
using UnityEngine.UI;
using O5Kit.Input;

namespace O5Kit.Core;

/// <summary>Floating tooltip that follows the cursor. Owned by an <see cref="O5Context"/>: initialize once under your canvas, tick per frame.</summary>
public sealed class O5Tooltip : IDisposable {
    private const float ShowDelay = 0.14f;
    private const float FadeDuration = 0.16f;

    private readonly O5Context _ctx;

    private GameObject? _obj;
    private RectTransform? _rect;
    private CanvasGroup? _canvas;
    private Image? _bgImage;
    private TMPro.TextMeshProUGUI? _text;

    private Vector2 _velocity;
    private bool _visible;
    private bool _hiding;
    private float _showTimer;
    private ITweenHandle? _fade;
    private bool _disposed;

    /// <summary>Creates an uninitialized tooltip bound to <paramref name="ctx"/>.</summary>
    /// <param name="ctx">Owning kit context.</param>
    public O5Tooltip(O5Context ctx) {
        _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
    }

    /// <summary>Builds the hidden tooltip under <paramref name="parent"/>.</summary>
    /// <param name="parent">Canvas to parent under.</param>
    public void Initialize(Transform parent) {
        Dispose();

        _disposed = false;
        _obj = new GameObject("Tooltip");
        _obj.transform.SetParent(parent, false);

        _rect = _obj.AddComponent<RectTransform>();
        _rect.anchorMin = _rect.anchorMax = new Vector2(0.5f, 0.5f);
        _rect.pivot = new Vector2(0f, 1f);

        _canvas = _obj.AddComponent<CanvasGroup>();
        _canvas.alpha = 0f;
        _canvas.blocksRaycasts = false;

        var bg = new GameObject("Bg").AddComponent<RectTransform>();
        bg.SetParent(_obj.transform, false);
        bg.anchorMin = Vector2.zero;
        bg.anchorMax = Vector2.one;
        bg.offsetMin = bg.offsetMax = Vector2.zero;

        var img = bg.gameObject.AddComponent<Image>();
        img.color = _ctx.Theme.TooltipBG;
        img.sprite = _ctx.Sprites.RoundedControl;
        img.type = Image.Type.Sliced;
        _ctx.Shapes.Track(img);
        _bgImage = img;
        _ctx.ThemeChanged += OnThemeChanged;

        _text = new GameObject("Text").AddComponent<TMPro.TextMeshProUGUI>();
        _text.transform.SetParent(_obj.transform, false);
        _text.font = _ctx.Fonts.Regular;
        _text.fontSize = 20f;
        _text.color = _ctx.Theme.Text;
        _text.alignment = TMPro.TextAlignmentOptions.Left;
        var tr = _text.rectTransform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = new Vector2(16f, 16f);
        tr.offsetMax = new Vector2(-16f, -16f);

        _obj.SetActive(false);
    }

    /// <summary>Advances the show delay and cursor follow. Call once per frame.</summary>
    public void Tick() {
        if (!_ctx.Config.TooltipEnabled || !_visible || _obj == null || _rect == null) {
            return;
        }

        // The fade-out ended without completing (killed or dropped by the tween backend).
        if (_hiding && (_fade == null || !_fade.IsAlive)) {
            FinishHide();
            return;
        }

        if (_showTimer > 0f) {
            _showTimer -= Time.unscaledDeltaTime;
            if (_showTimer <= 0f && _canvas != null) {
                _fade?.Kill();
                var c = _canvas;
                _fade = FadeTo(c, Mathf.Clamp01(_ctx.Config.TooltipOpacity));
            }

            return;
        }

        // Track live opacity changes once the fade-in has finished.
        if (_canvas != null && (_fade == null || !_fade.IsAlive)) {
            float opacity = Mathf.Clamp01(_ctx.Config.TooltipOpacity);
            if (!Mathf.Approximately(_canvas.alpha, opacity)) {
                _canvas.alpha = opacity;
            }
        }

        float scale = _ctx.Config.UIScale;
        Vector2 target = ClampToScreen(O5Input.MousePosition + new Vector2(24f, -28f) * scale);

        Vector2 next = Vector2.SmoothDamp(
            _rect.position, target, ref _velocity, 0.02f,
            float.PositiveInfinity, Time.unscaledDeltaTime);
        if (next != (Vector2)_rect.position) {
            _rect.position = next;
        }
    }

    // Pushes the top-left pivot so the whole box stays on screen. Overlay
    // canvases map world units to screen pixels, so lossyScale is the real scale.
    private Vector2 ClampToScreen(Vector2 topLeft) {
        if (_rect == null) {
            return topLeft;
        }

        Vector2 size = _rect.sizeDelta * _rect.lossyScale.x;
        topLeft.x = Mathf.Clamp(topLeft.x, 0f, Mathf.Max(0f, Screen.width - size.x));
        topLeft.y = Mathf.Clamp(topLeft.y, Mathf.Min(size.y, Screen.height), Screen.height);
        return topLeft;
    }

    /// <summary>Shows a tooltip near the cursor after a short delay.</summary>
    /// <param name="tip">Text to display. Ignored when tooltips are disabled.</param>
    public void Show(string tip) {
        if (!_ctx.Config.TooltipEnabled || _obj == null || _rect == null || _text == null || _canvas == null) {
            return;
        }

        _fade?.Kill();

        _obj.SetActive(true);
        _obj.transform.SetSiblingIndex(_obj.transform.parent.childCount - 1);
        _text.text = tip;

        Vector2 size = _text.GetPreferredValues(tip);
        _rect.sizeDelta = new Vector2(size.x + 32f, size.y + 32f);
        _rect.position = ClampToScreen(O5Input.MousePosition + new Vector2(20f, -20f));

        _canvas.alpha = 0f;
        _hiding = false;
        _visible = true;
        _showTimer = ShowDelay;
    }

    /// <summary>Fades the tooltip out. Ignored when tooltips are disabled.</summary>
    public void Hide() {
        if (!_ctx.Config.TooltipEnabled || !_visible || _hiding || _obj == null || _canvas == null) {
            return;
        }

        _fade?.Kill();
        _showTimer = 0f;
        _hiding = true;
        _fade = FadeTo(_canvas, 0f, FinishHide);
    }

    private void FinishHide() {
        _hiding = false;
        _visible = false;
        if (_obj) {
            _obj!.SetActive(false);
        }
    }

    // The canvas can be destroyed under a running fade (scene wipe, canvas teardown).
    private ITweenHandle FadeTo(CanvasGroup group, float alpha, Action? onComplete = null)
        => _ctx.Tween.TweenFloat(
            () => group ? group.alpha : alpha,
            v => {
                if (group) {
                    group.alpha = v;
                }
            },
            alpha, FadeDuration, onComplete);

    /// <summary>Hides and destroys the tooltip.</summary>
    public void Dispose() {
        if (_disposed) {
            return;
        }

        _disposed = true;
        _visible = false;
        _hiding = false;
        _showTimer = 0f;
        _velocity = Vector2.zero;
        _fade?.Kill();
        _fade = null;

        _ctx.ThemeChanged -= OnThemeChanged;
        if (_obj != null) {
            UnityEngine.Object.Destroy(_obj);
        }

        _obj = null;
        _rect = null;
        _canvas = null;
        _bgImage = null;
        _text = null;
    }

    private void OnThemeChanged(O5Theme theme) {
        if (_bgImage) {
            _bgImage.color = theme.TooltipBG;
        }
        if (_text) {
            _text.color = theme.Text;
        }
    }
}
