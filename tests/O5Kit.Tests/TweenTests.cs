// SPDX-License-Identifier: LGPL-3.0-or-later

using GTweens.Contexts;
using GTweens.Extensions;
using GTweens.Tweens;
using LitMotion;
using O5Kit.Core;

namespace O5Kit.Tests;

/// <summary>GTweens fault isolation and compaction, and the shipped-LitMotion binding against a stand-in.</summary>
internal static class TweenTests {
    public static void Run() {
        FaultIsolation();
        FaultInCompletion();
        FaultOnStart();
        Compaction();
        Reentrancy();
        ShippedLitMotion();
    }

    private static GTween Float(Action<float> set, float to = 10f, float duration = 1f)
        => GTweenExtensions.Tween(() => 0f, v => set(v), to, duration);

    private static void FaultIsolation() {
        var ctx = new GTweensContext();
        var faults = new List<Exception>();
        ctx.TweenFaulted = faults.Add;
        float before = 0f, after = 0f;
        bool completed = false;
        int calls = 0;
        ctx.Play(Float(v => before = v));
        GTween bad = Float(_ => {
            calls++;
            throw new InvalidOperationException("dead target");
        });
        bad.OnComplete(() => completed = true);
        ctx.Play(bad);
        ctx.Play(Float(v => after = v));

        ctx.Tick(0.25f);
        ctx.Tick(0.25f);
        T.Check(before > 0f && before == after, "throwing tween does not stop the others", $"{before} {after}");
        T.Eq(1, calls, "throwing tween runs once");
        T.Eq(1, faults.Count, "throwing tween reported once");
        T.Check(bad.IsKilled && !bad.IsAlive, "throwing tween is killed and dropped");
        ctx.Tick(1f);
        T.Check(!completed, "throwing tween never completes");
        T.Eq(10f, after, "later tween reaches its target");
    }

    private static void FaultInCompletion() {
        var ctx = new GTweensContext();
        float other = 0f;
        GTween bad = Float(_ => { });
        bad.OnComplete(() => throw new InvalidOperationException("callback"));
        ctx.Play(bad);
        ctx.Play(Float(v => other = v));
        ctx.Tick(1f);
        T.Check(bad.IsCompleted, "tween with throwing callback stays completed");
        T.Eq(10f, other, "throwing completion does not stop the others");
    }

    private static void FaultOnStart() {
        var ctx = new GTweensContext();
        GTween bad = GTweenExtensions.Tween(() => throw new InvalidOperationException("getter"), _ => { }, 1f, 1f);
        bool threw = false;
        try {
            ctx.Play(bad);
        } catch (InvalidOperationException) {
            threw = true;
        }
        T.Check(threw && !bad.IsPlaying, "failed start reaches the caller and leaves nothing running");
    }

    private static void Compaction() {
        var ctx = new GTweensContext();
        var tweens = new GTween[50];
        var values = new float[50];
        for (int i = 0; i < tweens.Length; i++) {
            int n = i;
            tweens[i] = Float(v => values[n] = v, 1f, i % 3 == 0 ? 0.1f : 1f);
            ctx.Play(tweens[i]);
        }
        ctx.Tick(0.2f);
        ctx.Tick(0.2f);
        bool ok = true;
        for (int i = 0; i < tweens.Length; i++) {
            ok &= tweens[i].IsAlive == (i % 3 != 0);
        }
        T.Check(ok, "finished tweens are dropped, running ones kept");
        ctx.Tick(1f);
        ctx.Tick(0f);
        T.Check(Array.TrueForAll(tweens, t => t.IsCompleted && !t.IsAlive), "remaining tweens finish after compaction");
        T.Check(Array.TrueForAll(values, v => v == 1f), "every tween reached its target");

        ctx.Play(tweens[0].Reset(kill: false));
        ctx.Tick(0.05f);
        T.Check(tweens[0].IsPlaying && tweens[0].IsAlive, "dropped tween can be played again");
    }

    private static void Reentrancy() {
        var ctx = new GTweensContext();
        float chained = 0f;
        GTween first = Float(_ => { }, 1f, 0.1f);
        first.OnComplete(() => {
            ctx.Play(Float(v => chained = v, 5f, 0.1f));
            ctx.Tick(1f);
        });
        ctx.Play(first);
        ctx.Tick(0.2f);
        T.Eq(0f, chained, "nested tick is ignored");
        ctx.Tick(0.2f);
        T.Eq(5f, chained, "tween played from a callback runs next tick");

        ctx.Play(Float(_ => ctx.Clear()));
        ctx.Play(Float(_ => { }));
        ctx.Tick(0.1f);
        ctx.Tick(0.1f);
        T.Check(true, "clearing from a callback is safe");
    }

    private static void ShippedLitMotion() {
        ShippedLitMotionRunner runner = ShippedLitMotionRunner.Instance;
        T.Check(runner.IsAvailable, "shipped LitMotion binds");
        if (!runner.IsAvailable) {
            return;
        }

        float value = 0f;
        int done = 0;
        ITweenHandle handle = runner.TweenFloat(() => 0f, v => value = v, 3f, 1f, () => done++, O5Ease.OutBack);
        FakeMotion motion = FakeMotion.All[^1];
        T.Eq(Ease.OutBack, motion.Ease, "ease is mapped by name");
        T.Check(handle.IsAlive, "running motion is alive");
        motion.Finish();
        T.Eq(3f, value, "setter is bound");
        T.Eq(1, done, "completion fires once");
        int queries = FakeMotion.ActiveQueries;
        T.Check(!handle.IsAlive, "finished motion is dead");
        T.Eq(queries, FakeMotion.ActiveQueries, "finished motion is not queried again");

        handle = runner.TweenFloat(() => 0f, _ => { }, 1f, 1f, () => done++);
        handle.Kill();
        T.Check(!handle.IsAlive && done == 1, "kill does not complete");
        handle = runner.TweenFloat(() => 0f, _ => { }, 1f, 1f, () => done++);
        handle.Kill(complete: true);
        handle.Kill(complete: true);
        T.Check(!handle.IsAlive && done == 2, "kill with complete fires once");

        handle = runner.TweenFloat(() => 0f, _ => { }, 1f, 1f);
        FakeMotion.All[^1].Active = false;
        T.Check(!handle.IsAlive, "externally cancelled motion is dead");

        for (int i = 0; i < 100; i++) {
            _ = handle.IsAlive;
        }
        handle = runner.TweenFloat(() => 0f, _ => { }, 1f, 1f);
        _ = handle.IsAlive;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) {
            _ = handle.IsAlive;
        }
        T.Eq(0L, GC.GetAllocatedBytesForCurrentThread() - start, "IsAlive does not allocate");
    }
}
