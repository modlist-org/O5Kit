// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using System.Collections.Generic;
using O5Kit.Behaviour;
using O5Kit.Core;
using O5Kit.Resource;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static UnityEngine.EventSystems.PointerEventData;

namespace O5Kit.Factory;

public static partial class O5Factory {
    /// <summary>Builds a collapsible card with active-toggle, title foldout and delete button.</summary>
    /// <param name="ctx">Owning kit context.</param>
    /// <param name="parent">Parent transform.</param>
    /// <param name="title">Header title.</param>
    /// <param name="activeValue">Initial active state.</param>
    /// <param name="onActiveChanged">Active toggle callback.</param>
    /// <param name="onDeleteClick">Delete button callback.</param>
    /// <param name="showDeleteButton">Show the delete button.</param>
    /// <param name="showActiveToggle">Show the active checkbox.</param>
    /// <returns>Card and content rects. Fill the content rect with controls.</returns>
    public static (RectTransform cardRect, RectTransform contentRect) Card(
        O5Context ctx,
        Transform parent,
        string title,
        bool activeValue,
        Action<bool>? onActiveChanged,
        Action? onDeleteClick,
        bool showDeleteButton = true,
        bool showActiveToggle = true
    ) {
        var theme = ctx.Theme;

        GameObject cardGo = new("ComponentCard_" + title);
        cardGo.transform.SetParent(parent, false);

        RectTransform cardRect = cardGo.AddComponent<RectTransform>();
        cardRect.anchorMin = new Vector2(0f, 1f);
        cardRect.anchorMax = new Vector2(1f, 1f);
        cardRect.pivot = new Vector2(0.5f, 1f);
        cardRect.sizeDelta = new Vector2(0f, 0f);

        var cardLayout = cardGo.AddComponent<VerticalLayoutGroup>();
        cardLayout.spacing = 0f;
        cardLayout.childControlWidth = true;
        cardLayout.childControlHeight = true;
        cardLayout.childForceExpandWidth = true;
        cardLayout.childForceExpandHeight = false;

        GameObject headerGo = new("Header");
        headerGo.transform.SetParent(cardGo.transform, false);
        RectTransform headerRect = headerGo.AddComponent<RectTransform>();

        var headerLayout = headerGo.AddComponent<LayoutElement>();
        headerLayout.preferredHeight = 38f;
        headerLayout.minHeight = 38f;

        var headerImg = headerGo.AddComponent<Image>();
        SetSliced(ctx, headerImg, ctx.Sprites.RoundedControl);
        headerImg.color = theme.CardHeader;

        var headerHLayout = headerGo.AddComponent<HorizontalLayoutGroup>();
        headerHLayout.padding = new RectOffset {
            left = 10,
            right = 10,
            top = 0,
            bottom = 0
        };
        headerHLayout.spacing = 8f;
        headerHLayout.childControlWidth = true;
        headerHLayout.childControlHeight = true;
        headerHLayout.childForceExpandWidth = false;
        headerHLayout.childForceExpandHeight = false;
        headerHLayout.childAlignment = TextAnchor.MiddleLeft;

        GameObject checkboxGo = new("Checkbox");
        checkboxGo.transform.SetParent(headerGo.transform, false);
        RectTransform checkboxRect = checkboxGo.AddComponent<RectTransform>();
        checkboxRect.sizeDelta = new Vector2(30f, 30f);
        var checkboxLE = checkboxGo.AddComponent<LayoutElement>();
        checkboxLE.preferredWidth = 30f;
        checkboxLE.preferredHeight = 30f;

        checkboxGo.AddComponent<EmptyGraphic>().raycastTarget = true;
        checkboxGo.SetActive(showActiveToggle);

        var toggleVisualIcon = O5FactoryIcons.CreateIcon(
            checkboxGo.transform,
            "ToggleCircle",
            ctx.Fonts.Icons,
            O5Icons.ToggleCircle,
            theme.ObjectInactive,
            fixedFontSize: 26f
        );
        RectTransform toggleVisualRect = toggleVisualIcon.rectTransform;
        toggleVisualRect.anchorMin = new Vector2(0.5f, 0.5f);
        toggleVisualRect.anchorMax = new Vector2(0.5f, 0.5f);
        toggleVisualRect.pivot = new Vector2(0.5f, 0.5f);
        toggleVisualRect.sizeDelta = new Vector2(26f, 26f);
        ITweenHandle? toggleTween = null;

        bool isCurrentActive = activeValue;
        CanvasGroup? contentCanvasGroup = null;
        void UpdateComponentToggle(bool animate) {
            var curTheme = ctx.Theme;
            O5FactoryIcons.ApplyGlyph(
                toggleVisualIcon,
                ctx.Fonts.Icons,
                isCurrentActive ? O5Icons.Circle : O5Icons.ToggleCircle
            );

            toggleTween?.Kill();
            if (!animate) {
                toggleVisualRect.localScale = Vector3.one;
                toggleVisualIcon.color = isCurrentActive ? curTheme.ObjectActive : curTheme.ObjectInactive;
                return;
            }

            // Scale, not font size: the latter regenerates the glyph mesh every frame.
            const float popScale = 30f / 26f;
            toggleVisualRect.localScale = new Vector3(popScale, popScale, 1f);
            var tvi = toggleVisualIcon;
            var target = isCurrentActive ? curTheme.ObjectActive : curTheme.ObjectInactive;
            Color startColor = tvi.color;
            toggleTween = ctx.Tween.TweenFloat(
                () => 0f,
                t => {
                    if (tvi) {
                        float s = Mathf.LerpUnclamped(popScale, 1f, t);
                        toggleVisualRect.localScale = new Vector3(s, s, 1f);
                        tvi.color = Color.LerpUnclamped(startColor, target, t);
                    }
                },
                1f, 0.3f, ease: O5Ease.OutQuad);
        }

        UpdateComponentToggle(false);

        var checkboxOvent = checkboxGo.AddComponent<OventHandler>();
        checkboxOvent.OnClick += btn => {
            if (btn == InputButton.Left) {
                isCurrentActive = !isCurrentActive;
                UpdateComponentToggle(true);
                if (contentCanvasGroup != null) {
                    contentCanvasGroup.alpha = isCurrentActive ? 1f : theme.DisabledContentAlpha;
                    contentCanvasGroup.interactable = isCurrentActive;
                    contentCanvasGroup.blocksRaycasts = isCurrentActive;
                }

                onActiveChanged?.Invoke(isCurrentActive);
                Control.O5UiEvents.OnToggleChanged?.Invoke(isCurrentActive);
            }
        };

        GameObject titleTriggerGo = new("TitleTrigger");
        titleTriggerGo.transform.SetParent(headerGo.transform, false);
        RectTransform titleTriggerRect = titleTriggerGo.AddComponent<RectTransform>();
        titleTriggerGo.AddComponent<EmptyGraphic>().raycastTarget = true;
        var titleTriggerLE = titleTriggerGo.AddComponent<LayoutElement>();
        titleTriggerLE.flexibleWidth = 1f;

        var triggerHLayout = titleTriggerGo.AddComponent<HorizontalLayoutGroup>();
        triggerHLayout.padding = new RectOffset { right = 38 };
        triggerHLayout.childControlWidth = true;
        triggerHLayout.childControlHeight = true;
        triggerHLayout.childForceExpandWidth = false;
        triggerHLayout.childForceExpandHeight = true;
        triggerHLayout.childAlignment = TextAnchor.MiddleLeft;

        var foldoutIcon = O5FactoryIcons.CreateIcon(
            titleTriggerGo.transform,
            "Triangle",
            ctx.Fonts.Icons,
            O5Icons.Triangle,
            theme.ObjectActive,
            fixedFontSize: 26f
        );
        var foldoutRect = foldoutIcon.rectTransform;
        foldoutRect.anchorMin = new Vector2(1f, 0.5f);
        foldoutRect.anchorMax = new Vector2(1f, 0.5f);
        foldoutRect.pivot = new Vector2(0.5f, 0.5f);
        foldoutRect.anchoredPosition = new Vector2(-23f, 0f);
        foldoutRect.sizeDelta = new Vector2(26f, 26f);
        foldoutRect.localRotation = Quaternion.Euler(0f, 0f, 180f);
        foldoutIcon.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        List<ITweenHandle> foldoutTweens = new();

        GameObject titleGo = new("TitleText");
        titleGo.transform.SetParent(titleTriggerGo.transform, false);
        var titleText = titleGo.AddComponent<TMPro.TextMeshProUGUI>();
        titleText.font = ctx.Fonts.Medium;
        titleText.fontSize = 18f;
        titleText.text = title;
        titleText.color = ctx.Theme.Text;
        titleText.alignment = TMPro.TextAlignmentOptions.Left;
        titleText.verticalAlignment = TMPro.VerticalAlignmentOptions.Middle;
        titleText.raycastTarget = false;
        var titleLayout = titleGo.AddComponent<LayoutElement>();
        titleLayout.flexibleWidth = 1f;

        if (showDeleteButton) {
            var deleteIcon = O5FactoryIcons.CreateIcon(
                headerGo.transform,
                "DeleteBtn",
                ctx.Fonts.Icons,
                O5Icons.X,
                theme.SoftRed,
                fixedFontSize: 22f
            );
            deleteIcon.raycastTarget = true;
            GameObject deleteGo = deleteIcon.gameObject;
            RectTransform deleteRect = deleteIcon.rectTransform;
            deleteRect.sizeDelta = new Vector2(22f, 22f);
            var deleteLE = deleteGo.AddComponent<LayoutElement>();
            deleteLE.preferredWidth = 22f;
            deleteLE.preferredHeight = 22f;

            var deleteTrigger = deleteGo.AddComponent<EventTrigger>();
            O5Effects.HoverOutline(ctx, deleteGo, deleteTrigger);
            var deleteOvent = deleteGo.AddComponent<OventHandler>();
            deleteOvent.OnClick += btn => {
                if (btn == InputButton.Left) {
                    onDeleteClick?.Invoke();
                }
            };
        }

        GameObject contentGo = new("Content");
        contentGo.transform.SetParent(cardGo.transform, false);
        RectTransform contentRect = contentGo.AddComponent<RectTransform>();
        var contentElement = contentGo.AddComponent<LayoutElement>();
        contentElement.minHeight = 0f;
        contentElement.flexibleHeight = 0f;
        contentElement.enabled = false;

        var contentLayout = contentGo.AddComponent<VerticalLayoutGroup>();
        contentLayout.padding = new RectOffset {
            left = 10,
            right = 10,
            top = 8,
            bottom = 8
        };
        contentLayout.spacing = 8f;
        contentLayout.childControlWidth = true;
        contentLayout.childControlHeight = true;
        contentLayout.childForceExpandWidth = true;
        contentLayout.childForceExpandHeight = false;

        var contentImg = contentGo.AddComponent<Image>();
        SetSliced(ctx, contentImg, ctx.Sprites.RoundedControl);
        contentImg.color = theme.CardPanel;
        contentGo.AddComponent<RectMask2D>();

        contentCanvasGroup = contentGo.AddComponent<CanvasGroup>();
        contentCanvasGroup.alpha = activeValue ? 1f : theme.DisabledContentAlpha;
        contentCanvasGroup.interactable = activeValue;
        contentCanvasGroup.blocksRaycasts = activeValue;

        bool isExpanded = true;
        float expandedContentHeight = -1f;

        void RebuildCardLayout() {
            if (cardGo) {
                RebuildLayoutRoot(cardRect);
            }
        }

        void KillFoldTweens() {
            foreach (var h in foldoutTweens) {
                h.Kill();
            }

            foldoutTweens.Clear();
        }

        var titleOvent = titleTriggerGo.AddComponent<OventHandler>();
        titleOvent.OnClick += btn => {
            if (btn != InputButton.Left) {
                return;
            }

            // An enabled element means a fold is still running and the rect holds a partial height.
            if (isExpanded && !contentElement.enabled) {
                RebuildCardLayout();
                expandedContentHeight = Math.Max(0f, contentRect.rect.height);
            }

            isExpanded = !isExpanded;
            float currentHeight = contentElement.enabled
                ? contentElement.preferredHeight
                : (isExpanded ? 0f : expandedContentHeight);
            float targetHeight = isExpanded ? expandedContentHeight : 0f;
            contentElement.enabled = true;
            contentElement.preferredHeight = currentHeight;
            if (isExpanded) {
                contentGo.SetActive(true);
            }

            if (contentCanvasGroup != null) {
                contentCanvasGroup.alpha = isCurrentActive ? 1f : theme.DisabledContentAlpha;
            }

            if (isExpanded) {
                LayoutRebuilder.ForceRebuildLayoutImmediate(contentRect);
                // Rows may have changed while folded. The group's own value ignores the height override.
                targetHeight = expandedContentHeight = Math.Max(0f, contentLayout.preferredHeight);
            }

            var ce = contentElement;
            var cg = contentGo;
            var cr = contentRect;
            var fr = foldoutRect;
            var fi = foldoutIcon;
            bool expanding = isExpanded;
            float foldStart = fr.localRotation.eulerAngles.z;
            if (foldStart > 180f) {
                foldStart -= 360f;
            }

            float foldTarget = expanding ? 180f : 0f;
            var curTheme = ctx.Theme;
            Color foldColorTarget = expanding ? curTheme.ObjectActive : curTheme.ObjectInactive;
            Color foldStartColor = fi.color;
            KillFoldTweens();
            foldoutTweens.Add(ctx.Tween.TweenFloat(
                () => 0f,
                t => {
                    if (!ce) {
                        // The card was destroyed mid-fold.
                        KillFoldTweens();
                        return;
                    }

                    // Dirties the layout, which uGUI rebuilds once before rendering.
                    ce.preferredHeight = Math.Max(0f, Mathf.LerpUnclamped(currentHeight, targetHeight, t));
                },
                1f, 0.18f,
                onComplete: () => {
                    if (!cardGo) {
                        return;
                    }

                    if (expanding && ce) {
                        ce.enabled = false;
                    } else if (!expanding && cg) {
                        cg.SetActive(false);
                    }

                    RebuildCardLayout();
                },
                ease: O5Ease.OutCubic));
            foldoutTweens.Add(ctx.Tween.TweenFloat(
                () => 0f,
                t => {
                    if (fr) {
                        fr.localRotation = Quaternion.Euler(0f, 0f, Mathf.LerpUnclamped(foldStart, foldTarget, t));
                    }

                    if (fi) {
                        fi.color = Color.LerpUnclamped(foldStartColor, foldColorTarget, t);
                    }
                },
                1f, 0.4f, ease: O5Ease.OutBack));
        };

        return (cardRect, contentRect);
    }
}
