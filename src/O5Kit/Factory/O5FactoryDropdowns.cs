// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using System.Collections.Generic;
using O5Kit.Behaviour;
using O5Kit.Control;
using O5Kit.Core;
using O5Kit.Resource;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static UnityEngine.EventSystems.PointerEventData;

namespace O5Kit.Factory;

public static partial class O5Factory {
    /// <summary>
    /// Returns the callback that moves a dropdown row between header and list height. The first call snaps, and a
    /// call that changes nothing starts no tween.
    /// </summary>
    private static Action ListHeightUpdater(
        O5Context ctx,
        Transform parent,
        CanvasGroup list,
        float headerHeight,
        float listGap,
        Func<bool> isDisposed,
        Func<bool> isExpanded,
        Func<int> rowCount,
        Action<ITweenHandle?> setHeightTween
    ) {
        LayoutElement? row = parent.GetComponent<LayoutElement>();
        RectTransform? rowRect = parent.AsRectTransform();
        ITweenHandle? heightTween = null, fadeTween = null;
        float lastHeight = -1f;
        bool lastExpanded = false;

        return () => {
            if (isDisposed()) {
                return;
            }

            bool expanded = isExpanded();
            float targetHeight = headerHeight;
            if (expanded) {
                targetHeight += listGap + rowCount() * ctx.Theme.ControlHeightFor(ctx.Theme.FontSizeBody);
            }

            bool first = lastHeight < 0f;
            bool settled = heightTween is { IsAlive: true } || !row || Mathf.Approximately(row!.preferredHeight, targetHeight);
            if (!first && expanded == lastExpanded && Mathf.Approximately(targetHeight, lastHeight) && settled) {
                return;
            }

            lastHeight = targetHeight;
            lastExpanded = expanded;
            float targetAlpha = expanded ? 1f : 0f;
            heightTween = null;
            setHeightTween(null);
            fadeTween?.Kill();

            if (first) {
                if (row) {
                    row!.preferredHeight = targetHeight;
                }
                if (list) {
                    list.alpha = targetAlpha;
                }
                return;
            }

            if (row) {
                float startHeight = row!.preferredHeight;
                heightTween = ctx.Tween.TweenFloat(
                    () => 0f,
                    t => {
                        if (row) {
                            // Dirties the layout, which uGUI rebuilds once before rendering.
                            row.preferredHeight = Mathf.LerpUnclamped(startHeight, targetHeight, t);
                        }
                    },
                    1f, 0.14f,
                    () => {
                        if (rowRect) {
                            RebuildLayoutRoot(rowRect!);
                        }
                    },
                    O5Ease.OutBack);
                setHeightTween(heightTween);
            }

            float startAlpha = list ? list.alpha : targetAlpha;
            fadeTween = ctx.Tween.TweenFloat(
                () => 0f,
                t => {
                    if (list) {
                        list.alpha = Mathf.LerpUnclamped(startAlpha, targetAlpha, t);
                    }
                },
                1f, 0.16f);
        };
    }

    /// <summary>Builds a single-select dropdown with an animated list.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform. Needs a <see cref="UnityEngine.UI.LayoutElement"/> for height animation.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="options">Behaviour. Null uses defaults.</param>
    public static O5Dropdown<T> DropDown<T>(
        O5Context ctx,
        Transform parent,
        string id,
        O5DropdownOptions<T>? options = null
    ) {
        options ??= new O5DropdownOptions<T>();
        GameObject root = new("Dropdown");
        root.transform.SetParent(parent, false);

        RectTransform rootRect = root.AddComponent<RectTransform>();
        rootRect.anchorMin = new Vector2(0f, 0f);
        rootRect.anchorMax = new Vector2(1f, 1f);
        rootRect.pivot = new Vector2(0.5f, 0.5f);
        rootRect.offsetMin = Vector2.zero;
        rootRect.offsetMax = Vector2.zero;

        RectTransform rect = ControlBackground(ctx, root.transform);
        rect.pivot = new Vector2(rect.pivot.x, 1f);
        rect.anchorMin = new Vector2(rect.anchorMin.x, 1f);
        rect.anchorMax = new Vector2(rect.anchorMax.x, 1f);
        float headerH = ctx.Theme.ControlHeightFor(ctx.Theme.FontSizeBody);
        float listGap = 12f;
        rect.sizeDelta = new Vector2(0f, headerH);
        rect.anchoredPosition = Vector2.zero;

        TMPro.TextMeshProUGUI tmp = ControlText(ctx, rect, ctx.Theme.FontSizeBody);
        tmp.text = options.Value != null ? options.Display(options.Value) : "";
        tmp.rectTransform.offsetMax = new Vector2(-48f, 0f);
        tmp.raycastTarget = false;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TMPro.TextOverflowModes.Ellipsis;

        GameObject change = AddSmallChangedCircle(ctx, rect);
        Image changeImg = change.GetComponent<Image>();

        var triangleIcon = O5FactoryIcons.CreateIcon(
            rect,
            "Triangle",
            ctx.Fonts.Icons,
            O5Icons.Triangle,
            ctx.Theme.ObjectInactive,
            fixedFontSize: 26f
        );

        RectTransform triangleRect = triangleIcon.rectTransform;
        triangleRect.anchorMin = new Vector2(1f, 0.5f);
        triangleRect.anchorMax = new Vector2(1f, 0.5f);
        triangleRect.pivot = new Vector2(0.5f, 0.5f);
        triangleRect.anchoredPosition = new Vector2(-23f, 0f);
        triangleRect.sizeDelta = new Vector2(26f, 26f);

        RectTransform? indicatorRect = null;
        if (options.ShowIndexIndicator) {
            GameObject indicator = new("IndexIndicator");
            indicator.transform.SetParent(rect, false);

            indicatorRect = indicator.AddComponent<RectTransform>();
            indicatorRect.anchorMin = new Vector2(0f, 0f);
            indicatorRect.anchorMax = new Vector2(0.5f, 0f);
            indicatorRect.pivot = new Vector2(0f, 0f);
            indicatorRect.offsetMin = new Vector2(O5Dropdown.IndicatorLeftPadding, O5Dropdown.IndicatorBottomPadding);
            indicatorRect.offsetMax = new Vector2(0f, O5Dropdown.IndicatorBottomPadding + O5Dropdown.IndicatorHeight);
        }

        GameObject list = new("List");
        list.transform.SetParent(root.transform, false);

        RectTransform listRect = list.AddComponent<RectTransform>();
        listRect.anchorMin = new Vector2(0f, 1f);
        listRect.anchorMax = new Vector2(1f, 1f);
        listRect.pivot = new Vector2(0.5f, 1f);
        listRect.offsetMin = new Vector2(0f, -(headerH + listGap));
        listRect.offsetMax = new Vector2(0f, -(headerH + listGap));

        Image listBg = list.AddComponent<Image>();
        SetSliced(ctx, listBg, ctx.Sprites.RoundedControl);
        listBg.color = ctx.Theme.ObjectBG;

        VerticalLayoutGroup layout = list.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 0f;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        ContentSizeFitter fitter = list.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        CanvasGroup listCg = list.AddComponent<CanvasGroup>();
        listCg.alpha = 0f;

        list.SetActive(false);

        O5Dropdown<T> dropdown = new(
            ctx,
            id,
            rootRect,
            tmp,
            triangleIcon,
            triangleRect,
            changeImg,
            list,
            listRect,
            listCg,
            options,
            indicatorRect
        );

        Action UpdateHeight = ListHeightUpdater(
            ctx, parent, listCg, headerH, listGap,
            () => dropdown.IsDisposed, () => dropdown.Expanded, () => dropdown.Values.Count,
            tween => {
                dropdown.LayoutSeq?.Kill();
                dropdown.LayoutSeq = tween;
            });
        dropdown.OnLayoutChanged = UpdateHeight;

        var headerTrigger = rect.gameObject.AddComponent<EventTrigger>();
        O5Effects.HoverOutline(ctx, rect.gameObject, headerTrigger);
        UnityUtils.AddEvents(headerTrigger,
            (EventTriggerType.PointerEnter, () => dropdown.SetHovered(true)),
            (EventTriggerType.PointerExit, () => dropdown.SetHovered(false)));

        var ovent = rect.gameObject.AddComponent<OventHandler>();
        ovent.OnClick += btn => {
            switch (btn) {
                case InputButton.Left:
                    dropdown.ToggleExpanded();
                    UpdateHeight();
                    break;

                case InputButton.Middle:
                    if (ctx.Config.MiddleClickToDefault && dropdown.DefaultValue != null &&
                        !EqualityComparer<T>.Default.Equals(dropdown.Value, dropdown.DefaultValue)
                    ) {
                        dropdown.Reset();
                    }

                    break;
            }
        };

        UpdateHeight();
        return dropdown;
    }

    /// <summary>Builds a single-select dropdown with inline configuration.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform. Needs a <see cref="UnityEngine.UI.LayoutElement"/> for height animation.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="configure">Mutates a fresh <see cref="O5DropdownOptions{T}"/>.</param>
    public static O5Dropdown<T> DropDown<T>(
        O5Context ctx,
        Transform parent,
        string id,
        Action<O5DropdownOptions<T>> configure
    ) {
        var options = new O5DropdownOptions<T>();
        configure?.Invoke(options);
        return DropDown(ctx, parent, id, options);
    }

    /// <summary>Builds a flag-style multi-select dropdown with checkmark rows.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform. Needs a <see cref="UnityEngine.UI.LayoutElement"/> for height animation.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="options">Behaviour. Null uses defaults.</param>
    public static O5MultiDropdown<T> MultiDropDown<T>(
        O5Context ctx,
        Transform parent,
        string id,
        O5MultiDropdownOptions<T>? options = null
    ) where T : struct, Enum {
        options ??= new O5MultiDropdownOptions<T>();
        GameObject root = new("MultiDropdown");
        root.transform.SetParent(parent, false);

        RectTransform rootRect = root.AddComponent<RectTransform>();
        rootRect.anchorMin = new Vector2(0f, 0f);
        rootRect.anchorMax = new Vector2(1f, 1f);
        rootRect.pivot = new Vector2(0.5f, 0.5f);
        rootRect.offsetMin = Vector2.zero;
        rootRect.offsetMax = Vector2.zero;

        RectTransform rect = ControlBackground(ctx, root.transform);
        rect.pivot = new Vector2(rect.pivot.x, 1f);
        rect.anchorMin = new Vector2(rect.anchorMin.x, 1f);
        rect.anchorMax = new Vector2(rect.anchorMax.x, 1f);
        float headerH = ctx.Theme.ControlHeightFor(ctx.Theme.FontSizeBody);
        float listGap = 12f;
        rect.sizeDelta = new Vector2(0f, headerH);
        rect.anchoredPosition = Vector2.zero;

        TMPro.TextMeshProUGUI tmp = ControlText(ctx, rect, ctx.Theme.FontSizeBody);
        tmp.text = options.Summary(options.Value);
        tmp.rectTransform.offsetMax = new Vector2(-48f, 0f);
        tmp.raycastTarget = false;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TMPro.TextOverflowModes.Ellipsis;

        GameObject change = AddSmallChangedCircle(ctx, rect);
        Image changeImg = change.GetComponent<Image>();

        var triangleIcon = O5FactoryIcons.CreateIcon(
            rect,
            "Triangle",
            ctx.Fonts.Icons,
            O5Icons.Triangle,
            ctx.Theme.ObjectInactive,
            fixedFontSize: 26f
        );

        RectTransform triangleRect = triangleIcon.rectTransform;
        triangleRect.anchorMin = new Vector2(1f, 0.5f);
        triangleRect.anchorMax = new Vector2(1f, 0.5f);
        triangleRect.pivot = new Vector2(0.5f, 0.5f);
        triangleRect.anchoredPosition = new Vector2(-23f, 0f);
        triangleRect.sizeDelta = new Vector2(26f, 26f);

        GameObject list = new("List");
        list.transform.SetParent(root.transform, false);

        RectTransform listRect = list.AddComponent<RectTransform>();
        listRect.anchorMin = new Vector2(0f, 1f);
        listRect.anchorMax = new Vector2(1f, 1f);
        listRect.pivot = new Vector2(0.5f, 1f);
        listRect.offsetMin = new Vector2(0f, -(headerH + listGap));
        listRect.offsetMax = new Vector2(0f, -(headerH + listGap));

        Image listBg = list.AddComponent<Image>();
        SetSliced(ctx, listBg, ctx.Sprites.RoundedControl);
        listBg.color = ctx.Theme.ObjectBG;

        VerticalLayoutGroup layout = list.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 0f;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        ContentSizeFitter fitter = list.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        CanvasGroup listCg = list.AddComponent<CanvasGroup>();
        listCg.alpha = 0f;
        list.SetActive(false);

        O5MultiDropdown<T> dropdown = new(
            ctx,
            id,
            rootRect,
            tmp,
            triangleIcon,
            triangleRect,
            changeImg,
            list,
            listRect,
            listCg,
            options
        );

        Action UpdateHeight = ListHeightUpdater(
            ctx, parent, listCg, headerH, listGap,
            () => dropdown.IsDisposed, () => dropdown.Expanded, () => dropdown.Values.Count,
            tween => {
                dropdown.LayoutSeq?.Kill();
                dropdown.LayoutSeq = tween;
            });
        dropdown.OnLayoutChanged = UpdateHeight;

        var headerTrigger = rect.gameObject.AddComponent<EventTrigger>();
        O5Effects.HoverOutline(ctx, rect.gameObject, headerTrigger);

        var ovent = rect.gameObject.AddComponent<OventHandler>();
        ovent.OnClick += btn => {
            switch (btn) {
                case InputButton.Left:
                    dropdown.ToggleExpanded();
                    UpdateHeight();
                    break;

                case InputButton.Middle:
                    if (ctx.Config.MiddleClickToDefault && dropdown.HasDefault &&
                        dropdown.DefaultValue is T md &&
                        !EqualityComparer<T>.Default.Equals(dropdown.Value, md)
                    ) {
                        dropdown.Reset();
                    }

                    break;
            }
        };

        UpdateHeight();
        return dropdown;
    }

    /// <summary>Builds a flag-style multi-select dropdown with inline configuration.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform. Needs a <see cref="UnityEngine.UI.LayoutElement"/> for height animation.</param>
    /// <param name="id">Stable identifier.</param>
    /// <param name="configure">Mutates a fresh <see cref="O5MultiDropdownOptions{T}"/>.</param>
    public static O5MultiDropdown<T> MultiDropDown<T>(
        O5Context ctx,
        Transform parent,
        string id,
        Action<O5MultiDropdownOptions<T>> configure
    ) where T : struct, Enum {
        var options = new O5MultiDropdownOptions<T>();
        configure?.Invoke(options);
        return MultiDropDown(ctx, parent, id, options);
    }
}
