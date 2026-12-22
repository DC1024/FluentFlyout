// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FluentFlyoutWPF.Classes.Services;

// The session instance also distinguishes a player that closed and reopened with the same app ID.
internal readonly record struct SeekTarget(object Session, string Title, string Artist, string Album, int TrackNumber);

internal enum SeekOutcome { Ignored, Rejected, TimedOut, Accepted }

// All transitions run on the dispatcher. Each submission owns its cancellation source;
// an old continuation must never clear a newer drag.
internal sealed class SeekbarInteraction
{
    private SeekTarget? _target;
    private CancellationTokenSource? _pending;

    public bool IsBusy => _target.HasValue;
    public bool IsDragging => IsBusy && _pending is null;

    public bool Begin(SeekTarget target)
    {
        if (IsBusy) return false;
        _target = target;
        return true;
    }

    public void Cancel()
    {
        var request = _pending;
        _target = null;
        _pending = null;
        request?.Cancel();
    }

    public async Task<SeekOutcome> SubmitAsync(
        TimeSpan position,
        Func<CancellationToken, Task<SeekTarget?>> readTarget,
        Func<TimeSpan, CancellationToken, Task<bool>> seek,
        TimeSpan? timeout = null)
    {
        if (!IsDragging || _target is not { } original) return SeekOutcome.Ignored;

        using var request = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(3));
        _pending = request;
        var token = request.Token;
        try
        {
            var current = await readTarget(token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (current != original) return SeekOutcome.Rejected;

            // Some players ignore a request for exactly zero.
            var target = position <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : position;
            var accepted = await seek(target, token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return accepted ? SeekOutcome.Accepted : SeekOutcome.Rejected;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return _pending == request ? SeekOutcome.TimedOut : SeekOutcome.Ignored;
        }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                _target = null;
            }
        }
    }
}