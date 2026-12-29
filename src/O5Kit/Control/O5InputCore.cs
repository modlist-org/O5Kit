// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using O5Kit.Core;
using UnityEngine;

#if IL2CPP
using MelonLoader;
#endif

namespace O5Kit.Control;

/// <summary>Caret blink curve cut into discrete steps: a slow sine fade to dim, then a quick return to full.</summary>
internal static class O5CaretBlink {
    /// <summary>Highest step (fully visible). Step 0 is the dimmest.</summary>
    public const int Steps = 6;

    /// <summary>Length of one blink in seconds.</summary>
    public const float Period = FadeOut + FadeIn;

    private const float FadeOut = 0.55f;
    private const float FadeIn = 0.12f;
    private const float MinAlpha = 0.35f;

    /// <summary>Visible step at <paramref name="time"/> seconds into the blink.</summary>
    public static int StepAt(float time) {
        double level = time < FadeOut
            ? 0.5d + 0.5d * Math.Cos(Math.PI * Math.Max(0f, time) / FadeOut)
            : Math.Sin(0.5d * Math.PI * Math.Min(1f, (time - FadeOut) / FadeIn));
        return (int)Math.Round(level * Steps);
    }

    /// <summary>Caret alpha of a step.</summary>
    public static float AlphaOf(int step) => MinAlpha + (1f - MinAlpha) * step / Steps;
}

/// <summary>Shared focus/caret/placeholder logic behind text-based controls.</summary>
public class O5InputCore {
    /// <summary>Owning kit context.</summary>
    public O5Context Ctx { get; }

    /// <summary>Current text.</summary>
    public string Value { get; private set; }

    /// <summary>Change callback.</summary>
    public Action<string>? OnChanged { get; set; }

    /// <summary>End-edit (submit/blur) callback.</summary>
    public Action<string>? OnEndEdit { get; set; }

    /// <summary>Underlying TMP input.</summary>
    public TMPro.TMP_InputField InputField { get; }

    /// <summary>Placeholder text. May be null.</summary>
    public TMPro.TextMeshProUGUI? Placeholder { get; }

    private ITweenHandle? _placeholderTween;
    private bool _caretBlinking, _hasFocused;
    private float _caretTime;
    private int _caretStep = O5CaretBlink.Steps;
    private bool _suppressChanged;

    /// <summary>Wires a TMP input with focus tracking and caret animation.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="inputField">TMP input to drive.</param>
    /// <param name="placeholder">Placeholder text, if any.</param>
    /// <param name="value">Initial text.</param>
    /// <param name="onChanged">Change callback.</param>
    /// <param name="onEndEdit">End-edit callback.</param>
    /// <param name="multiline">Multi-line mode.</param>
    public O5InputCore(O5Context ctx, TMPro.TMP_InputField inputField, TMPro.TextMeshProUGUI? placeholder, string value, Action<string>? onChanged, Action<string>? onEndEdit, bool multiline = false) {
        Ctx = ctx;
        InputField = inputField;
        Placeholder = placeholder;
        Value = value;
        OnChanged = onChanged;
        OnEndEdit = onEndEdit;

        SetupInputField(multiline);

        if (InputField.text != (value ?? string.Empty)) {
            InputField.text = value ?? string.Empty;
        }

        InputField.onValueChanged.AddListener(
#if IL2CPP
            new Action<string>(OnValueChanged)
#else
            OnValueChanged
#endif
        );

        InputField.onEndEdit.AddListener(
#if IL2CPP
            new Action<string>(OnValueEndEdit)
#else
            OnValueEndEdit
#endif
        );
    }

    /// <summary>Polls focus state. Call per frame from the owning control.</summary>
    public void OnTick() {
        bool focused = InputField.isFocused;
        if (focused == _hasFocused) {
            if (_caretBlinking) {
                TickCaret();
            }
            return;
        }

        _hasFocused = focused;
        O5InputBlocker.SetFocused(focused, focused ? InputField.gameObject : null);
        try {
            UnityEngine.Input.imeCompositionMode = focused ? IMECompositionMode.On : IMECompositionMode.Auto;
        } catch {
        }

        UpdateCaretAnimation(focused);
        UpdatePlaceholder(focused);
    }

    /// <summary>Replaces the text, optionally invoking <see cref="OnChanged"/>.</summary>
    /// <param name="value">New text.</param>
    /// <param name="invoke">Fire the change callback.</param>
    public void SetValue(string value, bool invoke = true) {
        Value = value ?? string.Empty;
        if (InputField.text != Value) {
            _suppressChanged = true;
            InputField.text = Value;
            _suppressChanged = false;
        }

        if (invoke) {
            OnChanged?.Invoke(Value);
        }
    }

    /// <summary>Re-applies caret and selection colors from the active theme.</summary>
    public void RefreshTheme() {
        if (InputField) {
            var caret = Ctx.Theme.ObjectActive;
            caret.a = InputField.caretColor.a;
            InputField.caretColor = caret;
            InputField.selectionColor = Ctx.Theme.MenuHover;
        }
    }

    private void SetupInputField(bool multiline) {
        InputField.lineType = multiline
            ? TMPro.TMP_InputField.LineType.MultiLineNewline
            : TMPro.TMP_InputField.LineType.SingleLine;
        InputField.lineLimit = 0;
        InputField.richText = false;
        InputField.customCaretColor = true;
        InputField.caretColor = Ctx.Theme.ObjectActive;
        InputField.caretBlinkRate = 0f;
        InputField.caretWidth = 2;
        InputField.selectionColor = Ctx.Theme.MenuHover;
    }

    private void OnValueChanged(string value) {
        Value = value;
        UpdateCaretAnimation(InputField.isFocused);
        if (!_suppressChanged) {
            OnChanged?.Invoke(value);
        }
    }

    private void OnValueEndEdit(string value) => OnEndEdit?.Invoke(value);

    private void UpdateCaretAnimation(bool focused) {
        if (focused == _caretBlinking) {
            return;
        }

        _caretBlinking = focused;
        _caretTime = 0f;
        _caretStep = O5CaretBlink.Steps;
        InputField.caretColor = Ctx.Theme.ObjectActive;
    }

    // Writing caretColor rebuilds the caret mesh and rebatches the canvas, so only a changed step is written.
    private void TickCaret() {
        float speed = Ctx.Config.AnimationSpeed;
        _caretTime = speed > 0f ? (_caretTime + Time.unscaledDeltaTime * speed) % O5CaretBlink.Period : 0f;
        int step = O5CaretBlink.StepAt(_caretTime);
        if (step == _caretStep) {
            return;
        }

        _caretStep = step;
        var color = InputField.caretColor;
        color.a = O5CaretBlink.AlphaOf(step);
        InputField.caretColor = color;
    }

    private void UpdatePlaceholder(bool focused) {
        if (Placeholder == null) {
            return;
        }

        _placeholderTween?.Kill();

        float target = focused ? 0f : Ctx.Theme.TextFaintAlpha;
        float duration = focused ? 0.2f : 0.3f;

        var ph = Placeholder;
        _placeholderTween = Ctx.Tween.TweenFloat(
            () => ph ? ph.color.a : target,
            v => {
                if (ph) {
                    Color c = ph.color;
                    c.a = v;
                    ph.color = c;
                }
            },
            target, duration, ease: O5Ease.OutQuad);
    }

    /// <summary>Releases focus state and tweens. The owning control calls this on dispose.</summary>
    public void Dispose() {
        if (_hasFocused) {
            _hasFocused = false;
            O5InputBlocker.SetFocused(false);
            try {
                UnityEngine.Input.imeCompositionMode = IMECompositionMode.Auto;
            } catch {
            }
        }

        _caretBlinking = false;
        _placeholderTween?.Kill();
        _placeholderTween = null;
    }
}
