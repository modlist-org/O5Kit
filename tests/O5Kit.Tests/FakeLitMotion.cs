// SPDX-License-Identifier: LGPL-3.0-or-later

// Same type and member names as LitMotion v2, so ShippedLitMotionRunner binds to it by reflection
// exactly as it does to a copy shipped with a game.
namespace LitMotion;

public enum Ease {
    Linear, InSine, OutSine, InOutSine, InQuad, OutQuad, InOutQuad, InCubic, OutCubic, InOutCubic,
    InQuart, OutQuart, InOutQuart, InQuint, OutQuint, InOutQuint, InExpo, OutExpo, InOutExpo,
    InCirc, OutCirc, InOutCirc, InElastic, OutElastic, InOutElastic, InBack, OutBack, InOutBack,
    InBounce, OutBounce, InOutBounce,
}

public sealed class FakeMotion {
    public static readonly List<FakeMotion> All = new();
    public static int ActiveQueries;

    public Ease Ease;
    public bool Active = true;
    public Action? OnComplete;
    public Action<float>? Step;

    public void Finish() {
        if (!Active) {
            return;
        }
        Step?.Invoke(1f);
        Active = false;
        OnComplete?.Invoke();
    }
}

public struct MotionHandle {
    public int Id;
}

public static class MotionHandleExtensions {
    public static bool IsActive(this MotionHandle handle) {
        FakeMotion.ActiveQueries++;
        return FakeMotion.All[handle.Id].Active;
    }

    public static bool TryCancel(this MotionHandle handle) {
        bool was = FakeMotion.All[handle.Id].Active;
        FakeMotion.All[handle.Id].Active = false;
        return was;
    }

    public static bool TryComplete(this MotionHandle handle) {
        bool was = FakeMotion.All[handle.Id].Active;
        FakeMotion.All[handle.Id].Finish();
        return was;
    }
}

public struct MotionBuilder<TValue> where TValue : unmanaged {
    private TValue _to;
    private FakeMotion? _motion;

    internal MotionBuilder(TValue to) {
        _to = to;
        _motion = new FakeMotion();
    }

    public readonly MotionBuilder<TValue> WithEase(Ease ease) {
        _motion!.Ease = ease;
        return this;
    }

    public readonly MotionBuilder<TValue> WithOnComplete(Action callback) {
        _motion!.OnComplete = callback;
        return this;
    }

    // Like the real builder, binding consumes it.
    public MotionHandle Bind(Action<TValue> action) {
        FakeMotion motion = _motion ?? throw new InvalidOperationException("builder already used");
        _motion = null;
        TValue to = _to;
        motion.Step = _ => action(to);
        FakeMotion.All.Add(motion);
        return new MotionHandle { Id = FakeMotion.All.Count - 1 };
    }
}

public static class LMotion {
    public static MotionBuilder<float> Create(float from, float to, float duration) => new(to);
    public static MotionBuilder<UnityEngine.Color> Create(UnityEngine.Color from, UnityEngine.Color to, float duration) => new(to);
    public static MotionBuilder<UnityEngine.Vector2> Create(UnityEngine.Vector2 from, UnityEngine.Vector2 to, float duration) => new(to);
    public static MotionBuilder<UnityEngine.Vector3> Create(UnityEngine.Vector3 from, UnityEngine.Vector3 to, float duration) => new(to);
}
