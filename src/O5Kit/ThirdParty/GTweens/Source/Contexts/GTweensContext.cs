using GTweens.Tweens;
using System.Diagnostics;

using System;
using System.Collections.Generic;
namespace GTweens.Contexts;

/// <summary>
/// Manages and updates a collection of GTweens.
/// </summary>
// O5Kit local patch (not upstream): a throwing tween is killed without stopping the others,
// and finished tweens are compacted in place instead of List.Remove per tween.
public sealed class GTweensContext {
    /// <summary>
    /// Gets or sets the time scale at which the tweens should play.
    /// </summary>
    public float TimeScale { get; set; } = 1f;

    /// <summary>
    /// Gets the duration of the last tweens tick in milliseconds.
    /// </summary>
    public float TickDurationMs { get; private set; }

    readonly List<GTween> _aliveTweens = [];
    readonly List<GTween> _tweensToAdd = [];

    readonly Stopwatch _updateStopwatch = new();
    bool _ticking;

    /// <summary>
    /// Receives the exception of a tween that threw and was killed. Called at most once per playback.
    /// </summary>
    public Action<Exception> TweenFaulted { get; set; } = default!;

    /// <summary>
    /// Plays a GTween within the context.
    /// </summary>
    /// <param name="gTween">The GTween to play.</param>
    public void Play(GTween gTween) {
        if(gTween.IsNested) {
            return;
        }

        if(gTween.IsAlive) {
            TryStartTween(gTween);
            return;
        }

        gTween.IsAlive = true;

        _tweensToAdd.Add(gTween);

        TryStartTween(gTween);
    }

    /// <summary>
    /// Updates the context and all managed tweens.
    /// </summary>
    /// <param name="deltaTime">The elapsed time since the last update in seconds.</param>
    public void Tick(float deltaTime) {
        // A callback ticking the context again would advance every tween twice.
        if(_ticking) {
            return;
        }

        _ticking = true;

        float scaledDeltaTime = deltaTime * TimeScale;

        _updateStopwatch.Restart();

        _aliveTweens.AddRange(_tweensToAdd);
        _tweensToAdd.Clear();

        int kept = 0;

        // Count is re-read: a callback may Clear() the context.
        for(int i = 0; i < _aliveTweens.Count; ++i) {
            GTween tween = _aliveTweens[i];

            if(!tween.IsPlaying) {
                tween.IsAlive = false;
                continue;
            }

            _aliveTweens[kept++] = tween;

            try {
                tween.Tick(scaledDeltaTime);
            } catch(Exception exception) {
                Abort(tween, exception);
            }
        }

        if(kept < _aliveTweens.Count) {
            _aliveTweens.RemoveRange(kept, _aliveTweens.Count - kept);
        }

        _ticking = false;

        _updateStopwatch.Stop();

        TickDurationMs = _updateStopwatch.ElapsedMilliseconds;
    }

    /// <summary>
    /// Clears all tweens from the context.
    /// </summary>
    public void Clear() {
        _aliveTweens.Clear();
        _tweensToAdd.Clear();
    }

    void Abort(GTween tween, Exception exception) {
        // Kill never raises OnComplete, and stops the tween before running its own callbacks.
        try {
            tween.Kill();
        } catch {
        }

        try {
            TweenFaulted?.Invoke(exception);
        } catch {
        }
    }

    void TryStartTween(GTween gTween) {
        if(gTween.IsPlaying) {
            return;
        }

        try {
            gTween.Start();
        } catch {
            // The caller gets the exception; do not leave a half-started tween running.
            try {
                gTween.Kill();
            } catch {
            }

            throw;
        }
    }
}