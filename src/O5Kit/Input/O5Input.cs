// SPDX-License-Identifier: LGPL-2.1-or-later
// * This program is free software: you can redistribute it and/or modify
// * it under the terms of the GNU Lesser General Public License as published by
// * the Free Software Foundation, either version 2.1 of the License, or
// * (at your option) any later version.
// *
// * This program is distributed in the hope that it will be useful,
// * but WITHOUT ANY WARRANTY; without even the implied warranty of
// * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// * GNU Lesser General Public License for more details.
// *
// * You should have received a copy of the GNU Lesser General Public License
// * along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using O5Kit.Input.OS;
using O5Kit.Input.OS.Impl;
using UnityEngine;

namespace O5Kit.Input;

/// <summary>
/// Unified keyboard/mouse/OS-cursor access. Prefers the new Input System
/// (via reflection, so O5Kit doesn't hard-depend on the InputSystem package)
/// and falls back to legacy <see cref="UnityEngine.Input"/>.
/// Input stack derived from UniverseLib (LGPL-2.1-or-later, see header above).
/// </summary>
public static class O5Input {
    private const int Held = 0;
    private const int Down = 1;
    private const int Up = 2;
    private const int StateCount = 3;
    private const int CachedButtons = 3;

    // Input System members, bound once. Null when the package or the member is missing.
    private static Type? t_Key;
    private static PropertyInfo? p_kbIndexer;
    private static Func<object?>? _currentKeyboard, _currentMouse;
    private static Func<object, object?>? _kbAnyKey, _kbAllKeys;
    private static Func<object, object?>? _mousePositionControl, _mouseScrollControl, _mouseDeltaControl;
    private static Func<object, Vector2>? _readVector2;
    private static readonly Func<object, bool>?[] _buttonState = new Func<object, bool>?[StateCount];
    private static readonly Func<object, object?>?[] _mouseButton = new Func<object, object?>?[CachedButtons];

    private static OsApi? _osAPI;
    private static bool _initialized;

    private static object? _lastKeyboardInstance;
    private static object[]? _cachedKeyControls;
    private static readonly Dictionary<KeyCode, object?> _keyControls = new();

    // Set once the Input System has reported a press for that state. Until then a "not pressed" answer
    // may only mean the package is present but receives no events, so legacy input is still asked.
    private static readonly bool[] _keyboardConfirmed = new bool[StateCount];
    private static readonly bool[] _mouseConfirmed = new bool[StateCount];

    private static LegacyApi _legacyBroken;

    private static int _keyboardFrame = -1;
    private static object? _frameKeyboard;
    private static int _mouseFrame = -1;
    private static object? _frameMouse;
    private static int _positionFrame = -1;
    private static Vector2 _position;
    private static int _scrollFrame = -1;
    private static Vector2 _scroll;
    private static int _deltaFrame = -1;
    private static Vector2 _delta;
    private static readonly int[] _buttonFrame = CreateFrameStamps(CachedButtons * StateCount);
    private static readonly bool[] _buttonValue = new bool[CachedButtons * StateCount];

    /// <summary>Legacy <see cref="UnityEngine.Input"/> members that can fail independently (IL2CPP strips them one by one).</summary>
    [Flags]
    internal enum LegacyApi {
        None = 0,
        Key = 1,
        MouseButton = 2,
        MousePosition = 4,
        MouseScroll = 8,
        AnyKey = 16,
        AnyKeyDown = 32,
        Composition = 64,
        All = Key | MouseButton | MousePosition | MouseScroll | AnyKey | AnyKeyDown | Composition,
    }

    /// <summary>Which legacy members to stop calling after <paramref name="e"/>. None for failures caused by the call itself.</summary>
    internal static LegacyApi ClassifyLegacyFailure(Exception e, LegacyApi api) {
        if (e is InvalidOperationException) {
            // "You are trying to read Input using the UnityEngine.Input class, but you have switched active Input handling..."
            return LegacyApi.All;
        }

        string type = e.GetType().Name;
        if (type == "Il2CppException") {
            string message = e.Message ?? string.Empty;
            if (message.Contains("InvalidOperationException")) {
                return LegacyApi.All;
            }

            if (message.Contains("ArgumentException") || message.Contains("UnityException")) {
                return LegacyApi.None;
            }
        }

        // UnityException: called off the main thread. ArgumentException: unknown button index.
        return e is ArgumentException || type == "UnityException" ? LegacyApi.None : api;
    }

    private static bool LegacyUsable(LegacyApi api) => (_legacyBroken & api) == 0;

    private static void OnLegacyFailure(Exception e, LegacyApi api) => _legacyBroken |= ClassifyLegacyFailure(e, api);

    private static int[] CreateFrameStamps(int count) {
        var stamps = new int[count];
        for (int i = 0; i < count; i++) {
            stamps[i] = -1;
        }
        return stamps;
    }

    // -1 (never cached) off the main thread, where Unity refuses the call, and in FixedUpdate,
    // which runs before the Input System's per-frame update.
    private static int CurrentFrame() {
        try {
            return Time.inFixedTimeStep ? -1 : Time.frameCount;
        } catch {
            return -1;
        }
    }

    private static Type? FindType(string typeName, string assemblyName) {
        Type? type = Type.GetType($"{typeName}, {assemblyName}");
        if (type != null) {
            return type;
        }

        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < assemblies.Length; i++) {
            var asm = assemblies[i];
            if (string.Equals(asm.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase)) {
                type = asm.GetType(typeName);
                if (type != null) {
                    return type;
                }
            }
        }
        return null;
    }

    private static void EnsureInitialized() {
        if (_initialized) {
            return;
        }

        try {
            BindKeyboard();
        } catch {
            _currentKeyboard = null;
        }

        try {
            BindMouse();
        } catch {
            _currentMouse = null;
        }

        try {
            _osAPI = CreateOsApi();
        } catch {
            _osAPI = null;
        }
        _initialized = true;
    }

    private static OsApi? CreateOsApi() => Application.platform switch {
        RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor => new WinOsApi(),
        RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxEditor => new LinuxOsApi(),
        RuntimePlatform.OSXPlayer or RuntimePlatform.OSXEditor => new MacOsApi(),
        _ => null,
    };

    private static void BindButtonStates() {
        if (_buttonState[Held] != null) {
            return;
        }

        Type? button = FindType("UnityEngine.InputSystem.Controls.ButtonControl", "Unity.InputSystem");
        _buttonState[Held] = InputBinder.Getter<bool>(button?.GetProperty("isPressed"));
        _buttonState[Down] = InputBinder.Getter<bool>(button?.GetProperty("wasPressedThisFrame"));
        _buttonState[Up] = InputBinder.Getter<bool>(button?.GetProperty("wasReleasedThisFrame"));
    }

    private static void BindKeyboard() {
        Type? keyboard = FindType("UnityEngine.InputSystem.Keyboard", "Unity.InputSystem");
        t_Key = FindType("UnityEngine.InputSystem.Key", "Unity.InputSystem");
        if (keyboard == null || t_Key == null) {
            return;
        }

        BindButtonStates();
        p_kbIndexer = keyboard.GetProperty("Item", [t_Key]);
        _kbAnyKey = InputBinder.Getter<object?>(keyboard.GetProperty("anyKey", BindingFlags.Public | BindingFlags.Instance));
        _kbAllKeys = InputBinder.Getter<object?>(keyboard.GetProperty("allKeys", BindingFlags.Public | BindingFlags.Instance));
        _currentKeyboard = InputBinder.StaticGetter(keyboard.GetProperty("current", BindingFlags.Public | BindingFlags.Static));
    }

    private static void BindMouse() {
        Type? mouse = FindType("UnityEngine.InputSystem.Mouse", "Unity.InputSystem");
        Type? pointer = FindType("UnityEngine.InputSystem.Pointer", "Unity.InputSystem");
        if (mouse == null || pointer == null) {
            return;
        }

        BindButtonStates();
        _mouseButton[0] = InputBinder.Getter<object?>(mouse.GetProperty("leftButton"));
        _mouseButton[1] = InputBinder.Getter<object?>(mouse.GetProperty("rightButton"));
        _mouseButton[2] = InputBinder.Getter<object?>(mouse.GetProperty("middleButton"));
        _mouseScrollControl = InputBinder.Getter<object?>(mouse.GetProperty("scroll"));
        _mousePositionControl = InputBinder.Getter<object?>(pointer.GetProperty("position"));
        _mouseDeltaControl = InputBinder.Getter<object?>(pointer.GetProperty("delta"));
        _readVector2 = InputBinder.Method<Vector2>(pointer.Assembly.GetType("UnityEngine.InputSystem.InputControl`1")
            ?.MakeGenericType(typeof(Vector2)).GetMethod("ReadValue", Type.EmptyTypes));
        _currentMouse = InputBinder.StaticGetter(mouse.GetProperty("current", BindingFlags.Public | BindingFlags.Static));
    }

    private static object? GetActiveKeyboard() {
        if (_currentKeyboard == null) {
            return null;
        }

        int frame = CurrentFrame();
        if (frame >= 0 && frame == _keyboardFrame) {
            return _frameKeyboard;
        }

        object? kb;
        try {
            kb = _currentKeyboard();
        } catch {
            return null;
        }

        if (kb != null && !SameInstance(kb, _lastKeyboardInstance)) {
            lock (_keyControls) {
                _keyControls.Clear();
            }
            UpdateKeyControlsCache(kb);
            _lastKeyboardInstance = kb;
        }

        if (frame >= 0) {
            _frameKeyboard = kb;
            _keyboardFrame = frame;
        }
        return kb;
    }

    private static object? GetActiveMouse() {
        if (_currentMouse == null) {
            return null;
        }

        int frame = CurrentFrame();
        if (frame >= 0 && frame == _mouseFrame) {
            return _frameMouse;
        }

        // The Input System assembly can be present even when it has no active
        // mouse device (for example, when the game is using the legacy backend).
        object? mouse;
        try {
            mouse = _currentMouse();
        } catch {
            return null;
        }

        if (frame >= 0) {
            _frameMouse = mouse;
            _mouseFrame = frame;
        }
        return mouse;
    }

    private static bool SameInstance(object a, object? b) {
        if (ReferenceEquals(a, b)) {
            return true;
        }
#if IL2CPP
        // Interop may hand out a new wrapper for the same native object.
        return a is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase x
            && b is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase y
            && x.Pointer == y.Pointer;
#else
        return false;
#endif
    }

    private static void UpdateKeyControlsCache(object kb) {
        _cachedKeyControls = null;
        if (_kbAllKeys == null) {
            return;
        }

        try {
            if (_kbAllKeys(kb) is System.Collections.IEnumerable enumerable) {
                var list = new List<object>();
                foreach (var item in enumerable) {
                    if (item != null) {
                        list.Add(item);
                    }
                }
                _cachedKeyControls = list.ToArray();
            }
        } catch {
        }
    }

    // The one-line readers below are NoInlining so Harmony patches on them reach already compiled callers.

    /// <summary>Whether a keyboard key is held.</summary>
    /// <param name="key">Key to query.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool GetKey(KeyCode key) => ReadKey(key, Held);

    /// <summary>Whether a keyboard key went down this frame.</summary>
    /// <param name="key">Key to query.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool GetKeyDown(KeyCode key) => ReadKey(key, Down);

    /// <summary>Whether a keyboard key went up this frame.</summary>
    /// <param name="key">Key to query.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool GetKeyUp(KeyCode key) => ReadKey(key, Up);

    private static bool ReadKey(KeyCode key, int state) {
        EnsureInitialized();
        if (TryReadKeyboardKey(key, state, out bool active)) {
            if (active) {
                _keyboardConfirmed[state] = true;
                return true;
            }
            if (_keyboardConfirmed[state]) {
                return false;
            }
        }
        return TryReadLegacyKey(key, state);
    }

    /// <summary>Whether a mouse button is held.</summary>
    /// <param name="btn">0 = left, 1 = right, 2 = middle.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool GetMouseButton(int btn) => ReadMouseButton(btn, Held);

    /// <summary>Whether a mouse button went down this frame.</summary>
    /// <param name="btn">0 = left, 1 = right, 2 = middle.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool GetMouseButtonDown(int btn) => ReadMouseButton(btn, Down);

    /// <summary>Whether a mouse button went up this frame.</summary>
    /// <param name="btn">0 = left, 1 = right, 2 = middle.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool GetMouseButtonUp(int btn) => ReadMouseButton(btn, Up);

    private static bool ReadMouseButton(int btn, int state) {
        EnsureInitialized();
        int frame = btn >= 0 && btn < CachedButtons ? CurrentFrame() : -1;
        if (frame < 0) {
            return ReadMouseButtonUncached(btn, state);
        }

        int slot = (btn * StateCount) + state;
        if (_buttonFrame[slot] != frame) {
            _buttonValue[slot] = ReadMouseButtonUncached(btn, state);
            _buttonFrame[slot] = frame;
        }
        return _buttonValue[slot];
    }

    private static bool ReadMouseButtonUncached(int btn, int state) {
        if (TryReadMouseButton(btn, state, out bool active)) {
            if (active) {
                _mouseConfirmed[state] = true;
                return true;
            }
            if (_mouseConfirmed[state]) {
                return false;
            }
        }
        return TryReadLegacyMouseButton(btn, state);
    }

    /// <summary>True if any keyboard key or mouse button is currently held down.</summary>
    public static bool AnyKey {
        get {
            EnsureInitialized();
            return TryReadLegacyAnyKey() || TryReadAnyKey(Held);
        }
    }

    /// <summary>True if any keyboard key or mouse button went down this frame.</summary>
    public static bool AnyKeyDown {
        get {
            EnsureInitialized();
            return TryReadLegacyAnyKeyDown() || TryReadAnyKey(Down);
        }
    }

    /// <summary>True if any keyboard key went down this frame.</summary>
    public static bool AnyKeyboardKeyDown {
        get {
            EnsureInitialized();
            return TryReadLegacyAnyKeyDown() || IsAnyKeyControl(GetActiveKeyboard(), Down);
        }
    }

    /// <summary>Current IME composition string.</summary>
    public static string CompositionString {
        get {
            EnsureInitialized();
            if (!LegacyUsable(LegacyApi.Composition)) {
                return string.Empty;
            }

            try {
                return LegacyCompositionString();
            } catch (Exception e) {
                OnLegacyFailure(e, LegacyApi.Composition);
                return string.Empty;
            }
        }
    }

    /// <summary>
    /// Returns the number of keys that went down this frame.
    /// Prefers Input System's active keyboard controls and falls back to testing legacyCandidateKeys.
    /// </summary>
    public static int GetDownKeyCount(KeyCode[]? legacyCandidateKeys = null) {
        EnsureInitialized();
        if (TryCountNewInputDownKeys(out int count)) {
            return count;
        }

        if (legacyCandidateKeys == null) {
            return 0;
        }

        int legacyCount = 0;
        for (int i = 0; i < legacyCandidateKeys.Length && LegacyUsable(LegacyApi.Key); i++) {
            if (TryReadLegacyKey(legacyCandidateKeys[i], Down)) {
                legacyCount++;
            }
        }
        return legacyCount;
    }

    /// <summary>Cursor position in screen pixels (Unity space, origin bottom-left).</summary>
    public static Vector2 MousePosition {
        get {
            EnsureInitialized();
            int frame = CurrentFrame();
            if (frame >= 0 && frame == _positionFrame) {
                return _position;
            }

            if (!TryReadLegacyVector(LegacyApi.MousePosition, out Vector2 position)) {
                TryReadMouseVector(_mousePositionControl, out position);
            }
            if (frame >= 0) {
                _position = position;
                _positionFrame = frame;
            }
            return position;
        }
    }

    /// <summary>OS-level cursor position (native space, origin top-left). Settable for drag warping.</summary>
    public static Vector2Int OSMousePosition {
        get {
            EnsureInitialized();
            if (_osAPI == null) {
                return Vector2Int.zero;
            }

            Vector2Int nativePos = _osAPI.GetCursorPosition();
            return new Vector2Int(nativePos.x, nativePos.y);
        }
        set {
            EnsureInitialized();
            _osAPI?.SetCursorPosition(value.x, value.y);
            _positionFrame = -1;
        }
    }

    /// <summary>Cursor movement since last frame, in pixels.</summary>
    public static Vector2 MouseDelta {
        get {
            EnsureInitialized();
            int frame = CurrentFrame();
            if (frame >= 0 && frame == _deltaFrame) {
                return _delta;
            }

            TryReadMouseVector(_mouseDeltaControl, out Vector2 delta);
            if (frame >= 0) {
                _delta = delta;
                _deltaFrame = frame;
            }
            return delta;
        }
    }

    /// <summary>Scroll wheel delta this frame.</summary>
    public static Vector2 MouseScrollDelta {
        get {
            EnsureInitialized();
            int frame = CurrentFrame();
            if (frame >= 0 && frame == _scrollFrame) {
                return _scroll;
            }

            if (!TryReadLegacyVector(LegacyApi.MouseScroll, out Vector2 scroll)) {
                TryReadMouseVector(_mouseScrollControl, out scroll);
            }
            if (frame >= 0) {
                _scroll = scroll;
                _scrollFrame = frame;
            }
            return scroll;
        }
    }

    // Null when the KeyCode has no Input System name. Cached per keyboard device.
    private static object? GetKeyControl(object kb, KeyCode key) {
        lock (_keyControls) {
            if (_keyControls.TryGetValue(key, out object? control)) {
                return control;
            }

            object? keyEnum = ParseKeyEnum(key);
            if (keyEnum != null && p_kbIndexer != null) {
                try {
                    control = p_kbIndexer.GetValue(kb, [keyEnum]);
                } catch {
                    control = null;
                }
            }
            _keyControls[key] = control;
            return control;
        }
    }

    private static object? ParseKeyEnum(KeyCode key) {
        if (t_Key == null) {
            return null;
        }

        string s = key.ToString();
        if (s == "BackQuote") {
            s = "Backquote";
        }

        s = s.Replace("Alpha", "Digit").Replace("Control", "Ctrl").Replace("Return", "Enter");
        try {
            return Enum.Parse(t_Key, s);
        } catch {
            return null;
        }
    }

    // False means the Input System could not answer, not that the key is up.
    private static bool TryReadKeyboardKey(KeyCode key, int state, out bool value) {
        value = false;
        object? kb = GetActiveKeyboard();
        return kb != null && TryReadButton(GetKeyControl(kb, key), state, out value);
    }

    private static bool TryReadMouseButton(int btn, int state, out bool value) {
        value = false;
        if (btn < 0 || btn >= CachedButtons) {
            return false;
        }

        object? mouse = GetActiveMouse();
        Func<object, object?>? button = _mouseButton[btn];
        if (mouse == null || button == null) {
            return false;
        }

        try {
            return TryReadButton(button(mouse), state, out value);
        } catch {
            return false;
        }
    }

    private static bool TryReadButton(object? control, int state, out bool value) {
        value = false;
        Func<object, bool>? read = _buttonState[state];
        if (control == null || read == null) {
            return false;
        }

        try {
            value = read(control);
            return true;
        } catch {
            return false;
        }
    }

    private static bool TryReadMouseVector(Func<object, object?>? controlOf, out Vector2 value) {
        value = Vector2.zero;
        object? mouse = GetActiveMouse();
        if (mouse == null || controlOf == null || _readVector2 == null) {
            return false;
        }

        try {
            object? control = controlOf(mouse);
            if (control == null) {
                return false;
            }

            value = _readVector2(control);
            return true;
        } catch {
            value = Vector2.zero;
            return false;
        }
    }

    private static bool IsAnyKeyControl(object? kb, int state) {
        if (kb == null || _kbAnyKey == null) {
            return false;
        }

        try {
            return TryReadButton(_kbAnyKey(kb), state, out bool active) && active;
        } catch {
            return false;
        }
    }

    private static bool TryReadAnyKey(int state) {
        if (IsAnyKeyControl(GetActiveKeyboard(), state)) {
            return true;
        }

        for (int i = 0; i < CachedButtons; i++) {
            if (TryReadMouseButton(i, state, out bool active) && active) {
                return true;
            }
        }
        return false;
    }

    private static bool TryCountNewInputDownKeys(out int count) {
        count = 0;
        object? kb = GetActiveKeyboard();
        if (kb == null) {
            return false;
        }

        try {
            if (_kbAnyKey != null && TryReadButton(_kbAnyKey(kb), Down, out bool any) && !any) {
                return true;
            }
        } catch {
        }

        if (_cachedKeyControls != null) {
            for (int i = 0; i < _cachedKeyControls.Length; i++) {
                if (TryReadButton(_cachedKeyControls[i], Down, out bool down) && down) {
                    count++;
                }
            }
        }

        return true;
    }

    private static bool TryReadLegacyKey(KeyCode key, int state) {
        if (!LegacyUsable(LegacyApi.Key)) {
            return false;
        }

        try {
            return LegacyKey(key, state);
        } catch (Exception e) {
            OnLegacyFailure(e, LegacyApi.Key);
            return false;
        }
    }

    private static bool TryReadLegacyMouseButton(int btn, int state) {
        if (!LegacyUsable(LegacyApi.MouseButton)) {
            return false;
        }

        try {
            return LegacyMouseButton(btn, state);
        } catch (Exception e) {
            OnLegacyFailure(e, LegacyApi.MouseButton);
            return false;
        }
    }

    private static bool TryReadLegacyVector(LegacyApi api, out Vector2 value) {
        value = Vector2.zero;
        if (!LegacyUsable(api)) {
            return false;
        }

        try {
            value = api == LegacyApi.MousePosition ? LegacyMousePosition() : LegacyMouseScroll();
            return true;
        } catch (Exception e) {
            OnLegacyFailure(e, api);
            return false;
        }
    }

    private static bool TryReadLegacyAnyKey() {
#if !IL2CPP
        if (LegacyUsable(LegacyApi.AnyKey)) {
            try {
                return LegacyAnyKey();
            } catch (Exception e) {
                OnLegacyFailure(e, LegacyApi.AnyKey);
            }
        }
#endif
        return false;
    }

    private static bool TryReadLegacyAnyKeyDown() {
#if !IL2CPP
        if (LegacyUsable(LegacyApi.AnyKeyDown)) {
            try {
                return LegacyAnyKeyDown();
            } catch (Exception e) {
                OnLegacyFailure(e, LegacyApi.AnyKeyDown);
            }
        }
#endif
        return false;
    }

    // Raw legacy calls stay out of line: a missing module or stripped member throws while the JIT compiles
    // the method that names it, which has to happen inside the callers' try blocks.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyKey(KeyCode key, int state) => state switch {
        Held => UnityEngine.Input.GetKey(key),
        Down => UnityEngine.Input.GetKeyDown(key),
        Up => UnityEngine.Input.GetKeyUp(key),
        _ => false,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyMouseButton(int btn, int state) => state switch {
        Held => UnityEngine.Input.GetMouseButton(btn),
        Down => UnityEngine.Input.GetMouseButtonDown(btn),
        Up => UnityEngine.Input.GetMouseButtonUp(btn),
        _ => false,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector2 LegacyMousePosition() => UnityEngine.Input.mousePosition;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector2 LegacyMouseScroll() => UnityEngine.Input.mouseScrollDelta;

#if !IL2CPP
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyAnyKey() => UnityEngine.Input.anyKey;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool LegacyAnyKeyDown() => UnityEngine.Input.anyKeyDown;
#endif

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string LegacyCompositionString() => UnityEngine.Input.compositionString;
}

/// <summary>Turns reflected members into delegates, so hot reads skip reflection and boxing. Falls back to reflection when a delegate cannot be bound.</summary>
internal static class InputBinder {
    /// <summary>Instance property getter, or null when <paramref name="property"/> has none.</summary>
    public static Func<object, TResult>? Getter<TResult>(PropertyInfo? property) => Method<TResult>(property?.GetGetMethod());

    /// <summary>Parameterless instance method, or null when <paramref name="method"/> is null.</summary>
    public static Func<object, TResult>? Method<TResult>(MethodInfo? method) {
        if (method == null) {
            return null;
        }

        try {
            return (Func<object, TResult>)typeof(InputBinder)
                .GetMethod(nameof(BindInstance), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(method.DeclaringType!, method.ReturnType, typeof(TResult))
                .Invoke(null, [method])!;
        } catch {
            return target => (TResult)method.Invoke(target, null)!;
        }
    }

    /// <summary>Static property getter, or null when <paramref name="property"/> has none.</summary>
    public static Func<object?>? StaticGetter(PropertyInfo? property) {
        MethodInfo? method = property?.GetGetMethod();
        if (method == null) {
            return null;
        }

        try {
            return (Func<object?>)Delegate.CreateDelegate(typeof(Func<object>), method);
        } catch {
            return () => method.Invoke(null, null);
        }
    }

    private static Func<object, TResult> BindInstance<TTarget, TValue, TResult>(MethodInfo method) where TTarget : class {
        var call = (Func<TTarget, TValue>)Delegate.CreateDelegate(typeof(Func<TTarget, TValue>), method);
        if (call is Func<TTarget, TResult> typed) {
            return target => typed((TTarget)target);
        }

        return target => (TResult)(object)call((TTarget)target)!;
    }
}
