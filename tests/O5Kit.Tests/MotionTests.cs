// SPDX-License-Identifier: LGPL-3.0-or-later

using O5Kit.Behaviour;
using O5Kit.Control;

namespace O5Kit.Tests;

/// <summary>Caret blink steps and scroll damping.</summary>
internal static class MotionTests {
    public static void Run() {
        CaretBlink();
        Damping();
    }

    private static void CaretBlink() {
        T.Eq(O5CaretBlink.Steps, O5CaretBlink.StepAt(0f), "caret starts fully visible");
        T.Eq(0, O5CaretBlink.StepAt(0.55f), "caret is dimmest where the fade out ends");
        T.Eq(O5CaretBlink.Steps, O5CaretBlink.StepAt(O5CaretBlink.Period), "caret is full again after one period");
        T.Approx(1d, O5CaretBlink.AlphaOf(O5CaretBlink.Steps), "top step is opaque", 1e-6);
        T.Approx(0.35d, O5CaretBlink.AlphaOf(0), "bottom step keeps the caret visible", 1e-6);

        int writes = 0;
        int last = O5CaretBlink.Steps;
        bool inRange = true;
        bool fadesDown = true;
        for (float t = 0f; t < O5CaretBlink.Period; t += 1f / 1000f) {
            int step = O5CaretBlink.StepAt(t);
            inRange &= step is >= 0 and <= O5CaretBlink.Steps;
            fadesDown &= t >= 0.55f || step <= last;
            if (step != last) {
                writes++;
                last = step;
            }
        }
        T.Check(inRange, "caret steps stay in range");
        T.Check(fadesDown, "caret only dims during the fade out");
        T.Check(writes <= O5CaretBlink.Steps * 2, "one blink writes at most two passes over the steps", $"writes={writes}");
    }

    private static void Damping() {
        T.Approx(100d, UIScrollController.Damp(100f, 100f, 30f, 0.016f), "damping holds at the target", 1e-6);
        T.Approx(0d, UIScrollController.Damp(0f, 100f, 30f, 0f), "no time means no movement", 1e-6);

        float slow = UIScrollController.Damp(0f, 100f, 30f, 1f / 30f);
        float fast = 0f;
        for (int i = 0; i < 8; i++) {
            fast = UIScrollController.Damp(fast, 100f, 30f, 1f / 240f);
        }
        T.Approx(slow, fast, "damping does not depend on the frame rate", 1e-4);

        float y = 500f;
        bool monotonic = true;
        for (int i = 0; i < 60; i++) {
            float next = UIScrollController.Damp(y, 20f, 30f, 1f / 60f);
            monotonic &= next <= y && next >= 20f;
            y = next;
        }
        T.Check(monotonic, "damping never overshoots");
        T.Approx(20d, y, "damping reaches the target", 1e-3);
        T.Approx(20d, UIScrollController.Damp(500f, 20f, 30f, 10f), "a long hitch lands on the target", 1e-6);
    }
}
