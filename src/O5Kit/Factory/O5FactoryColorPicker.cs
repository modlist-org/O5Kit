// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using O5Kit.Behaviour;
using O5Kit.Control;
using O5Kit.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static UnityEngine.EventSystems.PointerEventData;

namespace O5Kit.Factory;

public static partial class O5Factory {
    /// <summary>Builds a color picker: header preview, hex field, wheel popup and channel sliders.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="options">Behaviour. <see cref="O5ColorPickerOptions.CanvasRect"/> is required.</param>
    public static O5ColorPicker ColorPicker(
        O5Context ctx,
        Transform parent,
        string id,
        O5ColorPickerOptions? options = null
    ) {
        options ??= new O5ColorPickerOptions();
        if (options.CanvasRect == null) {
            throw new ArgumentNullException(nameof(options), "O5ColorPickerOptions.CanvasRect is required.");
        }
        RectTransform canvasRect = options.CanvasRect;
        Camera? canvasCamera = options.CanvasCamera;
        Color defaultValue = options.DefaultValue ?? options.Value;
        Color value = options.Value;
        GameObject rootObject = new("ColorPicker");
        rootObject.transform.SetParent(parent, false);
        RectTransform root = rootObject.AddComponent<RectTransform>();
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = Vector2.zero;
        root.offsetMax = Vector2.zero;

        RectTransform header = ControlBackground(ctx, root);
        header.name = "Header";
        header.anchorMin = new Vector2(0f, 1f);
        header.anchorMax = new Vector2(1f, 1f);
        header.pivot = new Vector2(0.5f, 1f);
        float headerH = ctx.Theme.ControlHeightFor(ctx.Theme.FontSizeBody);
        header.offsetMin = new Vector2(0f, -headerH);
        header.offsetMax = Vector2.zero;

        GameObject previewObject = new("Preview");
        previewObject.transform.SetParent(header, false);
        RectTransform previewRect = previewObject.AddComponent<RectTransform>();
        previewRect.anchorMin = new Vector2(0f, 0f);
        previewRect.anchorMax = new Vector2(0.5f, 1f);
        previewRect.offsetMin = new Vector2(9f, 8f);
        previewRect.offsetMax = new Vector2(-5f, -8f);
        Image preview = previewObject.AddComponent<Image>();
        SetSliced(ctx, preview, ctx.Sprites.RoundedControl);
        preview.raycastTarget = false;
        TMPro.TextMeshProUGUI previewLabel = ControlText(ctx, previewRect, 16f);
        previewLabel.name = "ColorLabel";
        previewLabel.text = options.Label ?? string.Empty;
        previewLabel.alignment = TMPro.TextAlignmentOptions.Center;
        previewLabel.verticalAlignment = TMPro.VerticalAlignmentOptions.Middle;
        previewLabel.raycastTarget = false;

        O5ColorPicker? picker = null;
        O5InputField hexInput = Input(
            ctx,
            header,
            id + "_hex",
            new O5InputOptions {
                DefaultValue =
#if IL2CPP
                    O5Kit.Compat.O5ColorCompat.ToHtmlStringRGBA(defaultValue),
#else
                    ColorUtility.ToHtmlStringRGBA(defaultValue),
#endif
                Value =
#if IL2CPP
                    O5Kit.Compat.O5ColorCompat.ToHtmlStringRGBA(value),
#else
                    ColorUtility.ToHtmlStringRGBA(value),
#endif
                OnChanged = text => picker?.ValidateHex(text),
                Placeholder = string.Empty,
                OnEndEdit = text => picker?.CompleteHex(text),
                Monospace = true,
            }
        );
        RectTransform hexRect = hexInput.Rect;
        hexRect.name = "HexInput";
        hexRect.anchorMin = new Vector2(0.62f, 0f);
        hexRect.anchorMax = new Vector2(1f, 1f);
        hexRect.offsetMin = new Vector2(0f, 4f);
        hexRect.offsetMax = new Vector2(-10f, -4f);
        hexRect.GetComponent<Image>().color = Color.clear;
        hexInput.ChangedImage.gameObject.SetActive(false);
        TMPro.TMP_Text hexText = hexInput.InputField.textComponent;
        hexText.fontSize = 19f;
        hexText.alignment = TMPro.TextAlignmentOptions.Right;
        hexInput.InputField.onFocusSelectAll = false;
        hexInput.InputField.characterLimit = 9;
        Transform? hexHover = hexRect.Find("Hover");
        if (hexHover) {
            hexHover.gameObject.SetActive(false);
        }

        Image sharedOutline = O5Effects.HoverOutline(ctx, header.gameObject, header.gameObject.AddComponent<EventTrigger>());
        picker = new O5ColorPicker(
            ctx, id, root, canvasRect, canvasCamera, preview, previewLabel, hexInput, sharedOutline,
            owner => BuildColorPickerPopup(ctx, owner, canvasRect, id, defaultValue),
            options
        );

        GameObject toggleArea = new("ToggleArea");
        toggleArea.transform.SetParent(header, false);
        RectTransform toggleRect = toggleArea.AddComponent<RectTransform>();
        toggleRect.anchorMin = Vector2.zero;
        toggleRect.anchorMax = new Vector2(0.6f, 1f);
        toggleRect.offsetMin = Vector2.zero;
        toggleRect.offsetMax = Vector2.zero;
        Image toggleTarget = toggleArea.AddComponent<Image>();
        toggleTarget.color = Color.clear;
        var toggleOvent = toggleArea.AddComponent<OventHandler>();
        toggleOvent.OnClick += button => {
            switch (button) {
                case InputButton.Left:
                    picker.ToggleExpanded();
                    break;

                case InputButton.Middle:
                    if (ctx.Config.MiddleClickToDefault) {
                        picker.Reset();
                    }

                    break;
            }
        };

        return picker;
    }

    private static O5ColorPicker.PopupParts BuildColorPickerPopup(
        O5Context ctx,
        O5ColorPicker picker,
        RectTransform canvasRect,
        string id,
        Color defaultValue
    ) {
        Color value = picker.Value;
        GameObject bodyObject = new("Body");
        bodyObject.transform.SetParent(canvasRect, false);
        // Shown by SetExpanded once it sits inside the popup.
        bodyObject.SetActive(false);
        RectTransform body = bodyObject.AddComponent<RectTransform>();
        Image bodyBackground = bodyObject.AddComponent<Image>();
        SetSliced(ctx, bodyBackground, ctx.Sprites.RoundedControl);
        bodyBackground.color = ctx.Theme.PanelBG;
        CanvasGroup bodyCanvas = bodyObject.AddComponent<CanvasGroup>();

        VerticalLayoutGroup bodyLayout = bodyObject.AddComponent<VerticalLayoutGroup>();
        bodyLayout.padding = new RectOffset { left = 14, right = 14, top = 12, bottom = 12 };
        bodyLayout.spacing = 6f;
        bodyLayout.childControlWidth = true;
        bodyLayout.childControlHeight = true;
        bodyLayout.childForceExpandWidth = true;
        bodyLayout.childForceExpandHeight = false;

        GameObject wheelObject = new("Wheel");
        wheelObject.transform.SetParent(body, false);
        RectTransform wheel = wheelObject.AddComponent<RectTransform>();
        LayoutElement wheelLayout = wheelObject.AddComponent<LayoutElement>();
        wheelLayout.preferredHeight = 280f;
        wheelLayout.minHeight = 280f;
        Image wheelImage = wheelObject.AddComponent<Image>();
        wheelImage.preserveAspect = true;
        wheelImage.color = Color.white;

        RectTransform hueHandle = CreateHandle(ctx, wheel, "HueHandle", new Vector2(15f, 15f));
        RectTransform colorHandle = CreateHandle(ctx, wheel, "ColorHandle", new Vector2(13f, 13f));

        RectTransform modeRow = Row(ctx, body, 30f);
        HorizontalLayoutGroup modeLayout = modeRow.gameObject.AddComponent<HorizontalLayoutGroup>();
        modeLayout.spacing = 4f;
        modeLayout.childControlWidth = true;
        modeLayout.childControlHeight = true;
        modeLayout.childForceExpandWidth = true;
        modeLayout.childForceExpandHeight = true;
        var (rgbModeBackground, rgbModeLabel) = CreateModeButton(ctx, modeRow, "RGB", () => picker.SetMode(O5ColorMode.Rgb));
        var (hsvModeBackground, hsvModeLabel) = CreateModeButton(ctx, modeRow, "HSV", () => picker.SetMode(O5ColorMode.Hsv));
        var (oklchModeBackground, oklchModeLabel) = CreateModeButton(ctx, modeRow, "OKLCH", () => picker.SetMode(O5ColorMode.Oklch));

        O5Slider[] sliders = new O5Slider[4];
        string[] names = ["R", "G", "B", "A"];
        Color[] colors = [
            ctx.Theme.ChannelR,
            ctx.Theme.ChannelG,
            ctx.Theme.ChannelB,
            ctx.Theme.ChannelA
        ];
        for (int i = 0; i < sliders.Length; i++) {
            int channel = i;
            RectTransform row = Row(ctx, body, 36f);
            sliders[i] = Slider(
                ctx, row, id + "_" + names[i].ToLowerInvariant(),
                new O5SliderOptions {
                    DefaultValue = (double)ChannelOf(defaultValue, i),
                    Min = 0d,
                    Max = 1d,
                    Value = (double)ChannelOf(value, i),
                    Format = "F2",
                    OnChanged = next => picker.SetChannel(channel, next),
                    OnComplete = _ => {
                        picker.EndLive();
                        picker.OnComplete?.Invoke(picker.Value);
                    },
                    Label = names[i],
                }
            );
            sliders[i].Rect.offsetMax = Vector2.zero;
            sliders[i].AccentColor = colors[i];
            sliders[i].Label.fontSize = 18f;
        }

        EventTrigger wheelTrigger = wheelObject.AddComponent<EventTrigger>();
        UnityUtils.AddEvents(wheelTrigger,
            (EventTriggerType.PointerDown, picker.BeginPointer),
            (EventTriggerType.Drag, picker.DragPointer),
            (EventTriggerType.PointerUp, picker.EndPointer),
            (EventTriggerType.EndDrag, picker.EndPointer),
            (EventTriggerType.Cancel, picker.EndPointer)
        );

        return new O5ColorPicker.PopupParts {
            Body = bodyObject,
            BodyCanvas = bodyCanvas,
            Wheel = wheel,
            HueHandle = hueHandle,
            ColorHandle = colorHandle,
            Sliders = sliders,
            RgbBackground = rgbModeBackground,
            RgbLabel = rgbModeLabel,
            HsvBackground = hsvModeBackground,
            HsvLabel = hsvModeLabel,
            OklchBackground = oklchModeBackground,
            OklchLabel = oklchModeLabel,
        };
    }

    /// <summary>Builds a color picker with inline configuration.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="configure">Mutates a fresh <see cref="O5ColorPickerOptions"/>.</param>
    public static O5ColorPicker ColorPicker(
        O5Context ctx,
        Transform parent,
        string id,
        Action<O5ColorPickerOptions> configure
    ) {
        var options = new O5ColorPickerOptions();
        configure?.Invoke(options);
        return ColorPicker(ctx, parent, id, options);
    }

    /// <param name="ctx">Owning kit context.</param>
    private static (Image Background, TMPro.TextMeshProUGUI Label) CreateModeButton(
        O5Context ctx,
        Transform parent,
        string text,
        Action onClick
    ) {
        GameObject buttonObject = new(text);
        buttonObject.transform.SetParent(parent, false);
        RectTransform rect = buttonObject.AddComponent<RectTransform>();
        Image background = buttonObject.AddComponent<Image>();
        SetSliced(ctx, background, ctx.Sprites.RoundedControl);
        TMPro.TextMeshProUGUI label = ControlText(ctx, rect, 15f);
        label.text = text;
        label.alignment = TMPro.TextAlignmentOptions.Center;
        label.rectTransform.offsetMin = Vector2.zero;
        label.rectTransform.offsetMax = Vector2.zero;
        label.raycastTarget = false;
        var ovent = buttonObject.AddComponent<OventHandler>();
        ovent.OnClick += button => {
            if (button == InputButton.Left) {
                onClick();
            }
        };
        return (background, label);
    }

    /// <param name="ctx">Owning kit context.</param>
    private static RectTransform CreateHandle(O5Context ctx, RectTransform parent, string name, Vector2 size) {
        GameObject handleObject = new(name);
        handleObject.transform.SetParent(parent, false);
        RectTransform rect = handleObject.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        Image image = handleObject.AddComponent<Image>();
        SetSliced(ctx, image, ctx.Sprites.RoundedOutline);
        image.color = Color.white;
        image.raycastTarget = false;
        return rect;
    }

    /// <summary>Reads one RGBA channel (0..3) without the stripped Color indexer.</summary>
    private static float ChannelOf(Color color, int channel) => channel switch {
        0 => color.r,
        1 => color.g,
        2 => color.b,
        _ => color.a,
    };
}
