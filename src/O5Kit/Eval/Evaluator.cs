// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using O5Kit.Native;

namespace O5Kit.Eval;

/// <summary>Parse result states for <see cref="Evaluator{T}"/>.</summary>
public enum EvalState {
    /// <summary>Valid new value.</summary>
    Ok,
    /// <summary>Unparsable expression.</summary>
    Error,
    /// <summary>Value equals the current one.</summary>
    Same,
    /// <summary>Clamped down to <c>max</c>.</summary>
    OverRange,
    /// <summary>Clamped up to <c>min</c>.</summary>
    UnderRange
}

/// <summary>Shared constants and culture for expression parsing.</summary>
public static class EvaluatorConstants {
    /// <summary>Named constants available in expressions (<c>PI</c>, <c>E</c>).</summary>
    public static readonly Dictionary<string, double> Constants = new() {
        { "PI", System.Math.PI },
        { "E", System.Math.E }
    };

    public const NumberStyles NumStyle = NumberStyles.Float | NumberStyles.AllowThousands;
    public static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
}
/// <summary>Parses plain numbers and math expressions with optional range clamping.</summary>
/// <typeparam name="T">Numeric result type.</typeparam>
public static class Evaluator<T> where T : struct, IComparable<T>, IConvertible {

    /// <summary>Evaluates an expression, falling back to the current value on failure.</summary>
    /// <param name="exprStr">Number or expression, e.g. <c>"1+2*3"</c>.</param>
    /// <param name="currentVal">Fallback and same-check baseline.</param>
    /// <param name="min">Optional lower clamp.</param>
    /// <param name="max">Optional upper clamp.</param>
    public static (T result, EvalState state) Evaluate(string exprStr, T currentVal, T? min = null, T? max = null) {
        TryEvaluate(exprStr, currentVal, out T result, out EvalState state, min, max);
        return (result, state);
    }

    /// <summary>Evaluates an expression without raising exceptions, so partial input is safe to pass on every keystroke.</summary>
    /// <param name="exprStr">Number or expression, e.g. <c>"1+2*3"</c>.</param>
    /// <param name="currentVal">Fallback and same-check baseline.</param>
    /// <param name="result">Clamped value, or <paramref name="currentVal"/> on failure.</param>
    /// <param name="state">Parse state. <see cref="EvalState.Error"/> on failure.</param>
    /// <param name="min">Optional lower clamp.</param>
    /// <param name="max">Optional upper clamp.</param>
    /// <returns>False when the expression is invalid or does not fit <typeparamref name="T"/>.</returns>
    public static bool TryEvaluate(string? exprStr, T currentVal, out T result, out EvalState state, T? min = null, T? max = null) {
        if (!TryParse(exprStr, out T parsed)) {
            result = currentVal;
            state = EvalState.Error;
            return false;
        }

        (result, state) = ValidateAndReturn(parsed, currentVal, min, max);
        return true;
    }

    /// <summary>Parses a number or expression without clamping and without raising exceptions.</summary>
    /// <param name="exprStr">Number or expression, e.g. <c>"1+2*3"</c>.</param>
    /// <param name="value">Parsed value, or default on failure.</param>
    /// <returns>False when the expression is invalid or does not fit <typeparamref name="T"/>.</returns>
    public static bool TryParse(string? exprStr, out T value) {
        value = default;
        return !string.IsNullOrWhiteSpace(exprStr)
            && TryCompute(exprStr!, out double number)
            && TryConvert(number, out value);
    }

    private static bool TryCompute(string expr, out double value) {
        if (double.TryParse(expr, EvaluatorConstants.NumStyle, EvaluatorConstants.Culture, out value)) {
            return true;
        }

        if (O5Expr.IsSupported) {
            long handle = O5Expr.Compile(expr);
            if (handle != 0) {
                try {
                    if (O5Expr.TryEval(handle, out value) && !double.IsNaN(value) && !double.IsInfinity(value)) {
                        return true;
                    }
                } finally {
                    O5Expr.Free(handle);
                }
            }
        }

        return FallbackParser.TryEval(expr, out value);
    }

    private static bool TryConvert(double number, out T value) {
        value = default;
        if (!Fits(number, value.GetTypeCode())) {
            return false;
        }

        try {
            value = (T)Convert.ChangeType(number, typeof(T), EvaluatorConstants.Culture);
            return true;
        } catch {
            // Types Convert cannot produce from a double at all.
            return false;
        }
    }

    // Range check ahead of Convert.ChangeType, which throws on overflow. Integers round to even first.
    private static bool Fits(double v, TypeCode code) {
        switch (code) {
            case TypeCode.SByte: return InRange(v, sbyte.MinValue, sbyte.MaxValue);
            case TypeCode.Byte: return InRange(v, byte.MinValue, byte.MaxValue);
            case TypeCode.Int16: return InRange(v, short.MinValue, short.MaxValue);
            case TypeCode.UInt16: return InRange(v, ushort.MinValue, ushort.MaxValue);
            case TypeCode.Int32: return InRange(v, int.MinValue, int.MaxValue);
            case TypeCode.UInt32: return InRange(v, uint.MinValue, uint.MaxValue);
            // The 64-bit and decimal limits are not representable as double: exclude the rounded-up bound.
            case TypeCode.Int64: return v >= long.MinValue && v < 9223372036854775808d;
            case TypeCode.UInt64: return v >= -0.5d && v < 18446744073709551616d;
            case TypeCode.Decimal: return Math.Abs(v) < 7.9228162514264e28d;
            default: return true;
        }
    }

    private static bool InRange(double v, double min, double max) {
        double rounded = Math.Round(v);
        return rounded >= min && rounded <= max;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (T result, EvalState state) ValidateAndReturn(T result, T currentVal, T? min, T? max) {
        if (min.HasValue && result.CompareTo(min.Value) < 0) {
            return (min.Value, EvalState.UnderRange);
        }

        if (max.HasValue && result.CompareTo(max.Value) > 0) {
            return (max.Value, EvalState.OverRange);
        }

        if (EqualityComparer<T>.Default.Equals(result, currentVal)) {
            return (result, EvalState.Same);
        }

        return (result, EvalState.Ok);
    }
}

/// <summary>Managed parser for <c>+ - * / %</c>, parentheses, unary signs, numbers, <c>PI</c> and <c>E</c>. Reports errors by return value.</summary>
internal struct FallbackParser {
    // Unbalanced input such as a long run of '(' must fail instead of overflowing the stack.
    private const int MaxDepth = 256;

    private readonly string _s;
    private int _pos;
    private int _depth;

    private FallbackParser(string s) {
        _s = s;
        _pos = 0;
        _depth = 0;
    }

    public static bool TryEval(string expr, out double result) {
        var parser = new FallbackParser(expr);
        return parser.Expr(out result)
            && parser.AtEnd()
            && !double.IsNaN(result)
            && !double.IsInfinity(result);
    }

    private bool Expr(out double value) {
        if (!Term(out value)) {
            return false;
        }

        while (!AtEnd()) {
            char op = _s[_pos];
            if (op != '+' && op != '-') {
                break;
            }

            _pos++;
            if (!Term(out double right)) {
                return false;
            }

            value = op == '+' ? value + right : value - right;
        }

        return true;
    }

    private bool Term(out double value) {
        if (!Factor(out value)) {
            return false;
        }

        while (!AtEnd()) {
            char op = _s[_pos];
            if (op != '*' && op != '/' && op != '%') {
                break;
            }

            _pos++;
            if (!Factor(out double right)) {
                return false;
            }

            value = op == '*' ? value * right : op == '/' ? value / right : value % right;
        }

        return true;
    }

    private bool Factor(out double value) {
        value = 0d;
        if (AtEnd() || _depth >= MaxDepth) {
            return false;
        }

        _depth++;
        bool ok = FactorCore(out value);
        _depth--;
        return ok;
    }

    private bool FactorCore(out double value) {
        value = 0d;
        char c = _s[_pos];
        if (c == '+') {
            _pos++;
            return Factor(out value);
        }

        if (c == '-') {
            _pos++;
            bool ok = Factor(out value);
            value = -value;
            return ok;
        }

        if (c == '(') {
            _pos++;
            if (!Expr(out value) || AtEnd() || _s[_pos] != ')') {
                return false;
            }

            _pos++;
            return true;
        }

        int start = _pos;
        if (char.IsLetter(c)) {
            while (_pos < _s.Length && char.IsLetterOrDigit(_s[_pos])) {
                _pos++;
            }

            int length = _pos - start;
            if (length == 2 && string.Compare(_s, start, "PI", 0, 2, StringComparison.OrdinalIgnoreCase) == 0) {
                value = Math.PI;
                return true;
            }

            if (length == 1 && (c == 'E' || c == 'e')) {
                value = Math.E;
                return true;
            }

            return false;
        }

        while (_pos < _s.Length && (char.IsDigit(_s[_pos]) || _s[_pos] == '.')) {
            _pos++;
        }

        return _pos > start
            && double.TryParse(_s.Substring(start, _pos - start), NumberStyles.Float, EvaluatorConstants.Culture, out value);
    }

    // Skips whitespace first, so callers can read _s[_pos] when this returns false.
    private bool AtEnd() {
        while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) {
            _pos++;
        }

        return _pos >= _s.Length;
    }
}
