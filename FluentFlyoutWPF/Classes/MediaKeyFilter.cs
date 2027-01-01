// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using static FluentFlyout.Classes.NativeMethods;

namespace FluentFlyoutWPF.Classes;

internal enum MediaKeySource { Keyboard, Shell, ExternalVolume }

/// <summary>One hardware action can reach the keyboard hook, shell hook and endpoint callback.</summary>
internal sealed class MediaKeyFilter
{
    private const int DuplicateWindowMs = 150;
    private (MediaKeySource Source, int Command, long Time)? _last;

    internal static int KeyboardCommand(int virtualKey, bool isKeyDown) => !isKeyDown ? 0 : virtualKey switch
    {
        VK_VOLUME_MUTE => APPCOMMAND_VOLUME_MUTE,
        VK_VOLUME_DOWN => APPCOMMAND_VOLUME_DOWN,
        VK_VOLUME_UP => APPCOMMAND_VOLUME_UP,
        VK_MEDIA_PLAY_PAUSE => APPCOMMAND_MEDIA_PLAY_PAUSE,
        VK_MEDIA_NEXT_TRACK => APPCOMMAND_MEDIA_NEXTTRACK,
        VK_MEDIA_PREV_TRACK => APPCOMMAND_MEDIA_PREVIOUSTRACK,
        VK_MEDIA_STOP => APPCOMMAND_MEDIA_STOP,
        _ => 0
    };

    internal static bool IsVolume(int command) =>
        command is APPCOMMAND_VOLUME_MUTE or APPCOMMAND_VOLUME_DOWN or APPCOMMAND_VOLUME_UP;

    private static bool IsPlayback(int command) =>
        command is APPCOMMAND_MEDIA_PLAY_PAUSE or APPCOMMAND_MEDIA_PLAY or APPCOMMAND_MEDIA_PAUSE;

    internal bool Accept(MediaKeySource source, int command, long now)
    {
        if (source != MediaKeySource.ExternalVolume && !IsVolume(command) && !IsPlayback(command) &&
            command is not (APPCOMMAND_MEDIA_NEXTTRACK or APPCOMMAND_MEDIA_PREVIOUSTRACK or APPCOMMAND_MEDIA_STOP))
            return false;

        // Preserve key repeat and changes of direction. The endpoint event reports
        // a new volume and mute state but cannot identify the hardware command.
        if (_last is { } last && last.Source != source && now - last.Time < DuplicateWindowMs)
        {
            // Headsets can send explicit Play or Pause via the shell and a toggle
            // via the keyboard hook. Pair only one echo so a quick reversal survives.
            if (IsPlayback(command) && IsPlayback(last.Command) &&
                (command == APPCOMMAND_MEDIA_PLAY_PAUSE || last.Command == APPCOMMAND_MEDIA_PLAY_PAUSE))
            {
                _last = null;
                return false;
            }
            if (last.Command == command || (source == MediaKeySource.ExternalVolume && IsVolume(last.Command)) ||
                (last.Source == MediaKeySource.ExternalVolume && IsVolume(command)))
                return false;
        }

        _last = (source, command, now);
        return true;
    }
}