// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using UnityEngine;
using UnityEngine.UI;

namespace O5Kit.Core;

/// <summary>Screen-space overlay root. Structure and scaling only; visibility belongs to the consumer.</summary>
public sealed class O5Canvas : IDisposable {
    /// <summary>Canvas root object.</summary>
    public GameObject Root { get; }

    /// <summary>Overlay canvas (sort order 32767).</summary>
    public Canvas Canvas { get; }

    /// <summary>Resolution scaler driven by <see cref="ApplyScale"/>.</summary>
    public CanvasScaler Scaler { get; }

    private bool _disposed;

    private O5Canvas(GameObject root, Canvas canvas, CanvasScaler scaler) {
        Root = root;
        Canvas = canvas;
        Scaler = scaler;
    }

    /// <summary>Creates an overlay canvas under <paramref name="parent"/>. Visibility is untouched.</summary>
    /// <param name="ctx">Owning kit context (drives initial UI scale).</param>
    /// <param name="parent">Scene or mod root to parent under.</param>
    /// <param name="name">GameObject name.</param>
    public static O5Canvas Create(O5Context ctx, Transform parent, string name = "O5Canvas") {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);

        var canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32767;
        O5ColorSpace.Track(canvas);

        var scaler = root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;

        root.AddComponent<GraphicRaycaster>();

        ctx.Shapes.Track(root.transform);
        var created = new O5Canvas(root, canvas, scaler);
        created.ApplyScale(ctx.Config.UIScale);
        return created;
    }

    /// <summary>
    /// Gives an already parented <paramref name="root"/> its own nested canvas and raycaster, so changes below it
    /// rebatch only itself. Draw order still follows the sibling order: never enable <c>overrideSorting</c> on it,
    /// which would also escape an outer <see cref="RectMask2D"/>. Pair with <see cref="RemoveNested"/>.
    /// Returns null when no parent canvas exists: a canvas there would become a root and take over the rect.
    /// </summary>
    internal static Canvas? AddNested(GameObject root) {
        // GetComponentInParent skips inactive parents.
        bool hasParentCanvas = false;
        for (Transform? t = root.transform.parent; t != null && !hasParentCanvas; t = t.parent) {
            hasParentCanvas = t.GetComponent<Canvas>() != null;
        }
        if (!hasParentCanvas) {
            return null;
        }

        var canvas = root.AddComponent<Canvas>();
        // TMP needs these and would otherwise add them from its first mesh build.
        canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1
            | AdditionalCanvasShaderChannels.Normal
            | AdditionalCanvasShaderChannels.Tangent;
        root.AddComponent<GraphicRaycaster>();
        O5ColorSpace.Track(canvas);
        return canvas;
    }

    /// <summary>Unregisters a canvas from <see cref="AddNested"/>. The caller destroys the object.</summary>
    internal static void RemoveNested(Canvas? canvas) {
        if (canvas != null) {
            O5ColorSpace.Untrack(canvas);
        }
    }

    /// <summary>Recomputes the reference resolution from a UI scale multiplier.</summary>
    /// <param name="scale">Scale multiplier (1 = 1920x1080 reference).</param>
    public void ApplyScale(float scale) {
        Scaler.referenceResolution = new Vector2(1920f, 1080f) / Math.Max(scale, 0.01f);
    }

    /// <summary>Destroys the canvas root. Idempotent.</summary>
    public void Dispose() {
        if (_disposed) {
            return;
        }

        _disposed = true;
        O5ColorSpace.Untrack(Canvas);
        UnityEngine.Object.Destroy(Root);
    }
}
