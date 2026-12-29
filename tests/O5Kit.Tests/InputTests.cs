// SPDX-License-Identifier: LGPL-3.0-or-later

using O5Kit.Input;
using UnityEngine;

namespace O5Kit.Tests;

/// <summary>Shortcut pump reentrancy, legacy-input failure caching rules and the reflection binder.</summary>
internal static class InputTests {
    private class Device {
        public static Device? current { get; set; }
        public bool isPressed { get; set; }
        public string name => "dev";
        public int count => 7;
        public Vector2 ReadValue() => new(2f, 3f);
    }

    private sealed class DerivedDevice : Device {
    }

    public static void Run() {
        Shortcuts();
        LegacyFailures();
        Binder();

        // No Unity player here: every backend is missing and reads must settle to "not pressed".
        T.Check(!O5Input.GetKey(KeyCode.A) && !O5Input.GetKeyDown(KeyCode.A) && !O5Input.GetMouseButton(0),
            "reads without any backend return false");
        T.Eq(string.Empty, O5Input.CompositionString, "composition without any backend is empty");
    }

    private static void Shortcuts() {
        Func<bool>? previous = O5ShortcutManager.IsSuspended;
        try {
            int polls = 0;
            O5ShortcutManager.Clear();
            for (int i = 0; i < 4; i++) {
                O5ShortcutManager.Register("s" + i, new O5KeyCombo(KeyCode.A));
            }

            O5ShortcutManager.IsSuspended = () => {
                polls++;
                O5ShortcutManager.Unregister("s2");
                O5ShortcutManager.Register("new" + polls, new O5KeyCombo(KeyCode.B));
                return true;
            };
            O5ShortcutManager.HandleUpdate();
            T.Eq(4, polls, "changes during the pump do not affect the current pass");
            T.Check(O5ShortcutManager.Get("s2") == null && O5ShortcutManager.Get("new4") != null, "changes during the pump are kept");

            polls = 0;
            bool nested = false;
            O5ShortcutManager.IsSuspended = () => {
                polls++;
                if (!nested) {
                    nested = true;
                    O5ShortcutManager.HandleUpdate();
                }
                return true;
            };
            O5ShortcutManager.HandleUpdate();
            T.Eq(14, polls, "nested pump visits every shortcut and leaves the outer pass intact");

            O5ShortcutManager.IsSuspended = () => throw new InvalidOperationException();
            try {
                O5ShortcutManager.HandleUpdate();
            } catch (InvalidOperationException) {
            }
            polls = 0;
            O5ShortcutManager.IsSuspended = () => {
                polls++;
                return true;
            };
            O5ShortcutManager.HandleUpdate();
            T.Eq(7, polls, "pump recovers after a throwing callback");

            long start = GC.GetAllocatedBytesForCurrentThread();
            O5ShortcutManager.HandleUpdate();
            T.Eq(0L, GC.GetAllocatedBytesForCurrentThread() - start, "pump does not allocate");
        } finally {
            O5ShortcutManager.Clear();
            O5ShortcutManager.IsSuspended = previous;
        }
    }

    private sealed class UnityException(string message) : Exception(message);

    private sealed class Il2CppException(string message) : Exception(message);

    private static void LegacyFailures() {
        const O5Input.LegacyApi key = O5Input.LegacyApi.Key;
        T.Eq(O5Input.LegacyApi.All, O5Input.ClassifyLegacyFailure(new InvalidOperationException(), key), "Input System only game disables all legacy input");
        T.Eq(O5Input.LegacyApi.All, O5Input.ClassifyLegacyFailure(new Il2CppException("System.InvalidOperationException: You are trying to read Input"), key), "same through IL2CPP");
        T.Eq(key, O5Input.ClassifyLegacyFailure(new MissingMethodException(), key), "stripped member disables only itself");
        T.Eq(O5Input.LegacyApi.None, O5Input.ClassifyLegacyFailure(new ArgumentException(), key), "bad argument is not cached");
        T.Eq(O5Input.LegacyApi.None, O5Input.ClassifyLegacyFailure(new Il2CppException("System.ArgumentException: Invalid mouse button"), key), "bad argument through IL2CPP is not cached");
        T.Eq(O5Input.LegacyApi.None, O5Input.ClassifyLegacyFailure(new UnityException("main thread"), key), "wrong thread is not cached");
    }

    private static void Binder() {
        Type type = typeof(Device);
        var device = new DerivedDevice { isPressed = true };
        var pressed = InputBinder.Getter<bool>(type.GetProperty(nameof(Device.isPressed)))!;
        T.Check(pressed(device), "bool getter on a derived instance");
        T.Eq("dev", InputBinder.Getter<object?>(type.GetProperty(nameof(Device.name)))!(device) as string, "reference getter");
        T.Eq(7, (int)InputBinder.Getter<object?>(type.GetProperty(nameof(Device.count)))!(device)!, "value getter is boxed on request");
        T.Eq(3f, InputBinder.Method<Vector2>(type.GetMethod(nameof(Device.ReadValue)))!(device).y, "struct method");
        T.Check(InputBinder.Getter<bool>(null) == null, "missing member binds to null");

        var current = InputBinder.StaticGetter(type.GetProperty(nameof(Device.current)))!;
        T.Check(current() == null, "static getter null");
        Device.current = device;
        T.Check(ReferenceEquals(device, current()), "static getter follows the property");

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) {
            pressed(device);
        }
        T.Eq(0L, GC.GetAllocatedBytesForCurrentThread() - start, "bool getter does not allocate");
    }
}
