// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using O5Kit.Input;
using UnityEngine;
using UnityEngine.EventSystems;

#if IL2CPP
using MelonLoader;
#endif

namespace O5Kit.Behaviour;

#if IL2CPP
[RegisterTypeInIl2Cpp]
#endif
/// <summary>Click/hover probe. Reports mouse presses while hovered, without consuming them.</summary>
public class OventHandler
#if IL2CPP
    (IntPtr ptr) : MonoBehaviour(ptr)
#else
    : MonoBehaviour
#endif
{
    private RectTransform? _rectTransform;
    /// <summary>Fired with the pressed button while hovered.</summary>
    public Action<PointerEventData.InputButton>? OnClick;
    /// <summary>Fired every frame while hovered.</summary>
    public Action? OnHoverUpdate;
    /// <summary>Fired when the component is disabled.</summary>
    public Action? OnDisabled;
    private bool _isHovered;
    private OventHoverPump? _pump;

    private void Awake() => _rectTransform = GetComponent<RectTransform>();

    private void Start() {
        var trigger = GetComponent<EventTrigger>() ?? gameObject.AddComponent<EventTrigger>();

        UnityUtils.AddEvents(trigger,
            (EventTriggerType.PointerEnter, () => SetHovered(true)),
            (EventTriggerType.PointerExit, () => SetHovered(false))
        );
    }

    private void OnDisable() {
        SetHovered(false);
        OnDisabled?.Invoke();
    }

    // Only the hovered handler needs frames. The pump is a separate component because toggling this one would fire OnDisabled.
    private void SetHovered(bool hovered) {
        _isHovered = hovered;
        if (_pump == null) {
            if (!hovered) {
                return;
            }
            _pump = gameObject.AddComponent<OventHoverPump>();
            _pump.Owner = this;
        }
        if (_pump.enabled != hovered) {
            _pump.enabled = hovered;
        }
    }

    internal void HoverTick() {
        if (!_isHovered || !isActiveAndEnabled) {
            return;
        }

        OnHoverUpdate?.Invoke();

        for (int i = 0; i < 3; i++) {
            if (O5Input.GetMouseButtonDown(i)) {
                OnClick?.Invoke((PointerEventData.InputButton)i);
            }
        }
    }
}

/// <summary>Per-frame driver of one hovered <see cref="OventHandler"/>. Added on first hover and disabled while not hovered.</summary>
#if IL2CPP
[RegisterTypeInIl2Cpp]
#endif
internal class OventHoverPump
#if IL2CPP
    (IntPtr ptr) : MonoBehaviour(ptr)
#else
    : MonoBehaviour
#endif
{
    internal OventHandler? Owner;
    private int _tickedFrame = -1;

    private void Update() => TickOnce();

    // A component enabled during Update gets no Update until the next frame: this covers a press in the frame the pointer enters.
    private void LateUpdate() => TickOnce();

    private void TickOnce() {
        int frame = Time.frameCount;
        if (frame == _tickedFrame) {
            return;
        }
        _tickedFrame = frame;
        if (Owner != null) {
            Owner.HoverTick();
        }
    }
}
