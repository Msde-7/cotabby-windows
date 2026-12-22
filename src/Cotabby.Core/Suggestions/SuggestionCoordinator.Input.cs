using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    private void OnFocusChanged(object? sender, FocusedField? field)
    {
        Post(() =>
        {
            RecordHistory(field);
            int pid = field?.ProcessId ?? 0;
            string previousIdentity = _focusIdentity;
            _focusIdentity = field is null ? "" : FocusIdentity(field);
            _identityReadAt = _clock.GetTimestamp();
            _closedField = null;
            if (previousIdentity != _focusIdentity)
            {
                _ime.Reset();
                _compositionStart = null;
                PrewarmField(field);
            }
            _ime.Observe(field?.ImeLanguageId ?? 0);
            TrackScreen(field);
            bool sameHost = pid != 0 && (_focusedPid == 0 || pid == _focusedPid);
            _focusedPid = pid;
            // A host that names no field, or names the same one again, is the same place. Another
            // named field in the same app is a different place, so work for the old one stops.
            string fieldId = field?.FieldId ?? "";
            bool sameField = fieldId.Length == 0 || previousIdentity.Length == 0 || previousIdentity == _focusIdentity;
            if (sameHost && sameField && (_sessionField is null || _sessionField.FieldId == fieldId)) return;
            SetPublishBaseline(null);
            CancelSession("focus moved");
            CancelPrefetch();
            _anchors.Clear();
        });
    }

    private void OnKeyEvent(object? sender, KeyEventArgs args)
    {
        var ev = args.Event;
        if (!ev.IsKeyDown || args.Suppress) return;
        Volatile.Write(ref _lastKeyAt, _clock.GetTimestamp());

        if (InlineCaptureActive?.Invoke() == true)
        {
            Post(() => CancelSession("inline capture active"));
            return;
        }

        if (_offer is { } offer)
        {
            bool word = offer.AcceptWord.Matches(ev);
            bool all = !word && offer.AcceptAll.Matches(ev);
            if (word || all)
            {
                // Suppressing here is the only way to eat the key before the host sees it.
                args.Suppress = true;
                // Upstream inserts inside its event tap, so the next key always lands after the
                // accepted text. Here the hook holds every key typed from now on until it has.
                var hold = _hook.BeginHold();
                // The accept is queued before the work is cancelled. Cancelling can end a streamed
                // request at once, and its cleanup must not reach the UI context ahead of the accept.
                PostAccept(all, ev.IsRepeat, hold);
                _work.Cancel();
                return;
            }
        }
        else if (_ownership is { } ownership
                 && ownership.AcceptWord.Matches(ev)
                 && _clock.GetTimestamp() < ownership.ExpiresAt)
        {
            args.Suppress = true;
            Post(() =>
            {
                if (_ownership is not null) _heldPostExhaustionPress = true;
            });
            return;
        }

        if (SynchronizationContext.Current == _ui) HandleEvent(ev);
        else _ui.Post(_handleEvent, ev);
    }

    // Kept out of OnKeyEvent so its locals are not captured, which would allocate on every hook callback.
    private void PostAccept(bool all, bool isRepeat, IKeyHold hold) => Post(() =>
    {
        try
        {
            Accept(all, isRepeat, hold);
        }
        finally
        {
            // Accept chains its edit synchronously, so the keys typed since go to the host once
            // that edit has been sent.
            Chain(() =>
            {
                hold.Release();
                return Task.CompletedTask;
            });
        }
    });

    private void HandleEvent(KeyboardEvent ev)
    {
        if (ev.Kind == KeyKind.Other)
        {
            // Any key between two accept presses breaks the pair. Modifiers alone do not.
            if (!KeyClassifier.IsModifier(ev.VirtualKey)) _doubleTap.Reset();
            // Switching the input method's mode commits what it was composing.
            if (ImeCompositionTracker.IsModeKey(ev.VirtualKey) && PausedReason() is null) HoldsForComposition(ev);
            return;
        }

        ResetAcceptKeyState();

        if (PausedReason() is { } reason)
        {
            _logger.LogDebug("Key ignored: {Reason}", reason);
            CancelSession(reason);
            return;
        }

        TrackForHostPublish(ev);
        if (HoldsForComposition(ev))
        {
            _logger.LogDebug("Key held for the input method (language {Language}, composing {Composing}).", _ime.LanguageId, _ime.IsComposing);
            return;
        }
        _cadence.Record(_focusIdentity, ev.Kind == KeyKind.Character ? ev.Character.ToString() : "", Now());

        if (_session is { } session)
        {
            // Like upstream, Enter and shortcuts that do not edit turn the suggestion down as Escape does.
            if (SuggestionAvailability.Dismisses(ev) && _sessionField is { } dismissedIn)
            {
                _dismissals.Record(
                    DismissalScope(dismissedIn), dismissedIn.PrecedingText, dismissedIn.TrailingText,
                    session.VisibleText, Now());
            }

            var result = SuggestionSessionReconciler.Apply(session, ev);
            switch (result.Outcome)
            {
                case SuggestionSessionReconciler.Outcome.Ignore:
                    return;
                case SuggestionSessionReconciler.Outcome.Advance when result.Next is { VisibleText.Length: > 0 } next:
                    // Typing freezes a streamed suggestion, so the rest of its answer could only be
                    // dropped. Its generation would hold the engine for nothing.
                    if (IsStreaming(session.RequestId)) _work.Cancel();
                    _session = next;
                    _streamingRequestId = null;
                    _expectedPreceding += ev.Character;
                    _overlay.Update(next.VisibleText);
                    LogFailure(ReanchorAsync(next.RequestId, HostPublishPollMs), "Moving the suggestion to the caret");
                    PrefetchContinuation(next);
                    return;
                case SuggestionSessionReconciler.Outcome.Advance:
                    // Typed through to the end, so a prefetched continuation may be about to answer.
                    ClearSession();
                    _work.Cancel();
                    break;
                default:
                    // A turned-down suggestion is not worth bringing back.
                    CancelSession("typing invalidated the suggestion", remember: !SuggestionAvailability.Dismisses(ev));
                    CancelPrefetch();
                    break;
            }
        }
        else if (KeepsPrediction(ev))
        {
            _logger.LogDebug("Key kept by the running prediction.");
            return;
        }
        else if (SuggestionAvailability.ClearsSuggestion(ev))
        {
            _work.Cancel();
        }

        if (SuggestionAvailability.SchedulesPrediction(ev))
        {
            // Reading the field again could not change the answer until focus or settings change.
            if (FocusStaysClosed()) _logger.LogDebug("Key asks for no suggestion: the field is closed whatever is typed.");
            else SchedulePrediction(ev.Kind == KeyKind.Character ? ev.Character : null);
        }
        else
        {
            _logger.LogDebug("Key {Kind} asks for no suggestion.", ev.Kind);
        }
    }

    private void TrackForHostPublish(KeyboardEvent ev)
    {
        // Read off the UI context before an automatic typo fix.
        Interlocked.Increment(ref _keySequence);
        if (ev.HasNonShiftModifier || ev.Kind is not (KeyKind.Character or KeyKind.Backspace))
        {
            // Enter, navigation and shortcuts change the text in ways a count cannot predict, so the
            // read waits for the field to move on from how it looked at the key.
            SetPublishBaseline(_focus.Current, awaitsChange: true);
        }
        else if (ev.Kind == KeyKind.Character)
        {
            _expectedDelta++;
        }
        else if (ev.Kind == KeyKind.Backspace)
        {
            _expectedDelta--;
        }
    }

    /// <summary>
    /// Holds Cotabby back while an input method composes text the app has not received yet. A
    /// suggestion would continue text that is about to change, and accepting one would land in
    /// the middle of the composition. Committing the composition asks for a suggestion again.
    /// </summary>
    private bool HoldsForComposition(KeyboardEvent ev)
    {
        bool wasComposing = _ime.IsComposing;
        bool committed = _ime.Key(ev);
        if (_ime.IsComposing)
        {
            // The field as it was before the composition. Reads while composing bring the composed
            // text into the tracker's snapshot, and a commit that leaves the text as it is would
            // then look like no change at all.
            if (!wasComposing) _compositionStart = _focus.Current;
            if (_session is not null) CancelSession("the input method is composing");
            _prediction = null;
            _work.Cancel();
            ReobserveIme();
            return true;
        }
        var start = _compositionStart;
        _compositionStart = null;
        if (!committed) return false;
        // The commit replaces the composition in the field, which a key count cannot follow.
        SetPublishBaseline(start ?? _focus.Current, awaitsChange: true);
        SchedulePrediction(typed: null);
        return true;
    }

    /// <summary>
    /// Reads the input method's mode again while keys are held for it. No request runs then, and
    /// a request is what normally reads it, so the hold would last until Enter or Escape after the
    /// user turned the input method off with the mouse or the language bar.
    /// </summary>
    /// <remarks>
    /// The focus tracker only reads the whole field, so a burst of composing keys shares one read
    /// per <see cref="ImeReobserveInterval"/>. A key inside the interval reads at its end.
    /// </remarks>
    private void ReobserveIme()
    {
        if (_imeReobserving) return;
        _imeReobserving = true;
        var wait = ImeReobserveInterval - _clock.GetElapsedTime(_imeObservedAt);
        _ = Task.Run(async () =>
        {
            FocusedField? field = null;
            try
            {
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _clock).ConfigureAwait(false);
                field = _focus.Refresh();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Reading the input method state failed.");
            }
            Post(() =>
            {
                _imeReobserving = false;
                _imeObservedAt = _clock.GetTimestamp();
                if (field is not null && FocusIdentity(field) == _focusIdentity) _ime.Observe(field.ImeLanguageId);
            });
        });
    }

    /// <summary>
    /// A typed letter the running generation agrees with keeps it going instead of starting over,
    /// so the suggestion is ready when the user pauses.
    /// </summary>
    private bool KeepsPrediction(KeyboardEvent ev) =>
        ev.Kind == KeyKind.Character && !ev.HasNonShiftModifier
        && _prediction is { } prediction && prediction.Append(ev.Character.ToString(), Now(), _keySequence);

    /// <summary>Keeps screen capture running for a field suggestions may appear in, and stops it everywhere else.</summary>
    private void TrackScreen(FocusedField? field, SuggestionSettings? settings = null)
    {
        if (_screen is not { } screen) return;
        settings ??= _settings;
        if (field is null || !settings.CompletionsEnabled || !settings.ScreenContext || field.IsSecure || !IsAvailableIn(field))
        {
            screen.Stop();
            return;
        }
        screen.Track(field, settings.UsesEndpoint);
    }

    /// <summary>
    /// A field focused with text already in it gets its first suggestion once the screen has been
    /// read, so that suggestion can use it. Like upstream, a later change of the screen text asks
    /// again too: a chat app can show another conversation with the same title and field, and a
    /// suggestion or an answer built on the old screen must not outlive it.
    /// </summary>
    private void OnScreenExcerptChanged(FocusedField field) => Post(() =>
    {
        if (_disposed || FocusIdentity(field) != _focusIdentity) return;
        // Upstream asks again on every change of the screen text. A window whose text keeps changing
        // on its own, such as a clock, a feed or a game beside the field, then generates every few
        // seconds while nobody types, and each answer replaces the last. So after the first read
        // of a field, changed screen text asks again at most once until the next key.
        if (_screenReadIdentity != _focusIdentity)
        {
            _screenReadIdentity = _focusIdentity;
        }
        else if (Volatile.Read(ref _keySequence) == _screenRegeneratedAt)
        {
            _logger.LogDebug("The screen text changed again with no key since the last change; the suggestion stays.");
            return;
        }
        else
        {
            _screenRegeneratedAt = Volatile.Read(ref _keySequence);
        }
        // Keep the post-exhaustion Tab window alive across a screen refresh so a rapid press
        // stays swallowed instead of moving focus out of the field.
        var ownership = _ownership;
        bool heldPress = _heldPostExhaustionPress;
        CancelSession("the screen text changed", remember: false);
        if (ownership is { } owned && _clock.GetTimestamp() < owned.ExpiresAt)
        {
            _ownership = owned;
            _heldPostExhaustionPress = heldPress;
        }
        CancelPrefetch();
        _anchors.Clear();
        // The read waits for keys the app has not shown yet, as the request they started would
        // have, so it does not continue text the user has already typed past.
        SchedulePrediction(typed: null);
    });
}
