using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Spelling;
using Cotabby.Core.Support;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    /// <param name="hold">The hook's hold on keys typed after the accept key, which can give the key back.</param>
    private void Accept(bool all, bool isRepeat, IKeyHold? hold = null)
    {
        if (_session is not { } session || _sessionField is not { } field)
        {
            // Swallow a rapid Tab during post-exhaustion regeneration so focus stays in the field,
            // without ever replaying it to accept a continuation the user has not seen yet (#919).
            bool held = !all && _ownership is not null;
            if (held) _heldPostExhaustionPress = true;
            // Like upstream, a key with no suggestion left to accept is the host's.
            if (!held && hold is not null)
            {
                Chain(() =>
                {
                    GiveBackAcceptKey(hold, "no suggestion was left to accept");
                    return Task.CompletedTask;
                });
            }
            return;
        }

        var settings = _settings;
        _streamingRequestId = null;
        if (session.Correction is { } correction)
        {
            ClearSession();
            // Keep the key for a moment so a quick second press accepts the next suggestion
            // instead of reaching the host as a Tab.
            OwnAcceptKeyBriefly(field);
            string offeredFor = _expectedPreceding;
            Chain(() => ApplyCorrectionAsync(correction, requiresTrailingSpace: false, (field, offeredFor), hold: hold));
            return;
        }

        bool doubleTapApplies = settings.DoubleTapAcceptsAll
            && !isRepeat
            && !ShortcutResolver.OverridesAcceptAll(field.ProcessName, settings.ShortcutOverrides);
        double now = Now();
        if (!all && doubleTapApplies && _doubleTap.ConsumeDoubleTap(session.RequestId, now))
        {
            all = true;
        }
        _doubleTap.Reset();

        string visible = session.VisibleText;
        string chunk = all
            ? visible
            : settings.Granularity == AcceptanceGranularity.Phrase
                ? AcceptanceChunker.NextPhrase(visible, settings.AcceptPunctuationWithWord)
                : AcceptanceChunker.NextChunk(visible, settings.AcceptPunctuationWithWord);
        if (chunk.Length == 0) chunk = visible;
        // One press never inserts past the head of the suggestion the overlay actually painted (#919).
        string? shownHead = SuggestionSessionReconciler.ShownHead(visible, _overlay.TruncatedDisplayText);
        chunk = SuggestionSessionReconciler.LimitChunkToShownHead(chunk, shownHead);
        if (chunk.Length == 0)
        {
            _logger.LogDebug("Accept key held because none of the remaining suggestion is painted yet.");
            return;
        }
        // The space after a word may sit in the part of the prediction not shown yet (only when not truncated).
        if (settings.AddSpaceAfterAccept && shownHead is null)
        {
            chunk = AcceptanceChunker.ConsumingTrailingSpace(chunk, session.PredictedText);
        }

        var next = session.Advancing(chunk.Length);
        bool exhausted = next.IsExhausted;
        bool firstChunk = !_sessionAcceptedAny;

        string expected = _expectedPreceding;
        string insertion = AcceptanceChunker.InsertionChunk(chunk, expected);
        if (exhausted && settings.AddSpaceAfterAccept) insertion = AcceptanceChunker.AppendingTrailingSpace(insertion);
        var accepted = new AcceptedChunk(
            session.RequestId, field, expected, chunk, insertion, exhausted, firstChunk, _pendingInsertChars, _keySequence, hold);
        _expectedPreceding = expected + insertion;
        _pendingInsertChars += insertion.Length;
        // The next key is counted against a read taken before this insertion.
        if (_publishBaseline is not null) _expectedDelta += insertion.Length;

        if (exhausted)
        {
            ClearSession();
            // Keep owning the accept key so a fast follow-up press is queued for the
            // continuation instead of leaking into the host. Only when a continuation will be asked for.
            if (SuggestionRequestFactory.ShouldGenerate(_expectedPreceding, settings.SuggestWithinWords))
            {
                OwnAcceptKeyBriefly(field);
            }
            PrefetchAfterAccept(field, _expectedPreceding, session.RequestId);
        }
        else
        {
            _session = next;
            _sessionAcceptedAny = true;
            _overlay.Update(next.VisibleText);
            if (!all && doubleTapApplies) _doubleTap.RecordWordAccept(session.RequestId, now);
        }

        Chain(() => InsertAcceptedAsync(accepted));
    }

    /// <summary>Runs edits of the field one after another on the thread pool.</summary>
    private void Chain(Func<Task> edit) =>
        _insertChain = _insertChain.ContinueWith(_ => edit(), TaskScheduler.Default).Unwrap();

    private void OwnAcceptKeyBriefly(FocusedField field) =>
        _ownership = new AcceptKeyOwnership(
            AcceptWordKeyFor(field.ProcessName),
            _clock.GetTimestamp() + (long)(PostExhaustionWindow.TotalSeconds * _clock.TimestampFrequency));

    /// <summary>One accept, decided on the UI context and carried out on the thread pool.</summary>
    private sealed record AcceptedChunk(
        string RequestId, FocusedField OfferedIn, string ExpectedPreceding, string Chunk, string Insertion,
        bool Exhausted, bool FirstChunk, int PendingBefore, long KeySequence, IKeyHold? Hold);

    private async Task InsertAcceptedAsync(AcceptedChunk accepted)
    {
        try
        {
            // Each word was checked against the ones before it landing, so once one fails the rest
            // of the same suggestion would land with a gap.
            if (Volatile.Read(ref _abandonedAccept) == accepted.RequestId)
            {
                GiveBackAcceptKey(accepted.Hold, "an earlier word of the suggestion was not accepted");
                return;
            }

            // The text goes where the caret is, so it is only sent if the caret is still where the
            // suggestion was shown.
            var field = _focus.Refresh();
            // Chunks accepted just before this one may not have reached the field yet.
            if (field is null || !field.IsSameField(accepted.OfferedIn)
                || !SuggestionSessionReconciler.FollowsExpected(
                    accepted.ExpectedPreceding, field.PrecedingText, PublishLagChars + accepted.PendingBefore))
            {
                AbandonAccept(accepted, "the caret left the suggestion before the accept");
                GiveBackAcceptKey(accepted.Hold, "the caret left the suggestion before the accept");
                return;
            }

            if (accepted.Insertion.Length > 0
                && !await _inserter.InsertAsync(field, accepted.Insertion, CancellationToken.None).ConfigureAwait(false))
            {
                AbandonAccept(accepted, "insertion failed");
                return;
            }
            Metrics.RecordAccepted(accepted.Chunk, accepted.FirstChunk);
            _logger.LogInformation(
                "Accepted req={ReqId} chars={Chars} exhausted={Exhausted}",
                accepted.RequestId, accepted.Insertion.Length, accepted.Exhausted);
            _logger.LogDebug(
                "Accepted text req={ReqId} \"{Inserted}\"", accepted.RequestId, LogText.Escape(accepted.Insertion));

            if (accepted.Exhausted)
            {
                Post(() =>
                {
                    _lastAcceptedTail = new AcceptedTail(accepted.Chunk, field.PrecedingText);
                    // A key typed since then already counted this insertion and asked for its own prediction.
                    if (_keySequence != accepted.KeySequence) return;
                    SetPublishBaseline(field, accepted.Insertion.Length);
                    SchedulePrediction(typed: null);
                });
                return;
            }

            await ReanchorAsync(accepted.RequestId, PostInsertSettleMs).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Accept failed for {ReqId}.", accepted.RequestId);
            AbandonAccept(accepted, "accept failed");
        }
        finally
        {
            Post(() => _pendingInsertChars -= accepted.Insertion.Length);
        }
    }

    private void AbandonAccept(AcceptedChunk accepted, string reason)
    {
        Volatile.Write(ref _abandonedAccept, accepted.RequestId);
        Post(() =>
        {
            // A newer suggestion may already show, and this failure says nothing about it.
            if (_session is { } current && current.RequestId != accepted.RequestId) return;
            CancelSession(reason);
        });
    }

    /// <summary>
    /// Hands the accept key to the host after all, when the accept inserted nothing. Upstream
    /// passes the key through then, so a Tab the suggestion did not use still moves focus or
    /// indents. Keys typed after it are still held, so it reaches the host ahead of them.
    /// </summary>
    /// <remarks>
    /// A failed insertion keeps the key: it may have typed part of the text before it failed.
    /// </remarks>
    private void GiveBackAcceptKey(IKeyHold? hold, string reason)
    {
        if (hold is null) return;
        _logger.LogDebug("Accept key given back to the host: {Reason}.", reason);
        hold.GiveBackKey();
    }

    /// <summary>
    /// Swaps the typo for its fix. The edit is planned against the live text, and once it starts
    /// it is not cancelled, because a cancelled edit would leave the word deleted. An offered fix is
    /// only applied in the field it was offered in, still holding the text it was offered for.
    /// </summary>
    /// <param name="keySequence">For an automatic fix, the key it was decided after. A later key skips it.</param>
    /// <param name="hold">For an offered fix, the hook's hold behind its accept key, which gets the key back when nothing is fixed.</param>
    private async Task ApplyCorrectionAsync(
        TypoCorrection correction, bool requiresTrailingSpace, (FocusedField Field, string Preceding)? offered = null,
        long? keySequence = null, IKeyHold? hold = null, string? switchToLayout = null,
        TypoCorrectionReplacement? plannedReplacement = null)
    {
        try
        {
            if (_focus.Refresh() is not { } field || field.HasSelection)
            {
                GiveBackAcceptKey(hold, "the word to correct is no longer before the caret");
                return;
            }
            if (offered is { } at && (!field.IsSameField(at.Field)
                || !SuggestionSessionReconciler.FollowsExpected(at.Preceding, field.PrecedingText, PublishLagChars)))
            {
                GiveBackAcceptKey(hold, "the caret left the word to correct");
                return;
            }

            TypoCorrectionReplacement? plan;
            if (plannedReplacement is { } explicitPlan)
            {
                // Multi-word / layout replacements verify the exact target span still precedes the caret.
                string livePreceding = SuggestionSessionReconciler.SpaceNormalized(field.PrecedingText);
                string expectedSpan = SuggestionSessionReconciler.SpaceNormalized(correction.Word);
                bool matchesSpan = livePreceding.Length >= explicitPlan.DeletingUtf16Count
                    && livePreceding[..^1].EndsWith(expectedSpan, StringComparison.Ordinal)
                    && (!requiresTrailingSpace || livePreceding[^1] == ' ');
                plan = matchesSpan ? explicitPlan : null;
            }
            else
            {
                plan = TypoCorrectionReplacementPlanner.Plan(
                    field.PrecedingText, correction.Word, correction.CorrectedWord, requiresTrailingSpace);
            }

            if (plan is not { } fix)
            {
                GiveBackAcceptKey(hold, "the word to correct changed");
                return;
            }
            // The user kept typing after the word: deleting it now would take their new keys with it.
            if (keySequence is { } decidedAt && Interlocked.Read(ref _keySequence) != decidedAt) return;

            if (switchToLayout is { Length: > 0 })
            {
                _keyboardLayout?.SwitchLayout(switchToLayout);
            }
            if (!await _inserter.ReplaceAsync(field, fix.DeletingUtf16Count, fix.ReplacementText, CancellationToken.None)
                    .ConfigureAwait(false))
            {
                _logger.LogInformation("The typo fix could not be applied.");
                return;
            }
            // Only suppress retries once an automatic edit actually succeeded, never on cancel or rejection.
            if (keySequence is not null) _lastAutoFixedText = field.PrecedingText;
            // The edit publishes asynchronously. Predicting before it lands could offer the same fix again.
            Post(() =>
            {
                SetPublishBaseline(field);
                SchedulePrediction(typed: null, requiresTextChange: true);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Applying a correction failed.");
        }
    }

    /// <summary>Moves the ghost to the caret once the host has published an insert or a typed key.</summary>
    private async Task ReanchorAsync(string requestId, int settleMs)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(settleMs), _clock).ConfigureAwait(false);
        var after = _focus.Refresh(readHostText: true);
        RecordHistory(after);
        if (after is null || after.CaretRect.IsEmpty) return;
        Post(() =>
        {
            if (_session is not { } live || live.RequestId != requestId) return;
            // A changed title is left for the watch to see, which drops the suggestion.
            if (_sessionField is { } offeredIn && FocusIdentity(after) != FocusIdentity(offeredIn)) return;
            _sessionField = after;
            _overlay.Show(live.VisibleText, after.CaretRect, StyleFor(after, live.Correction), after);
        });
    }
}
