// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyout.Lyrics.Adapter;
using FluentFlyout.Lyrics.Models;
using Windows.Media;
using Windows.Media.Playback;
using WindowsMediaController;

namespace FluentFlyout.Lyrics.Probe.Screenshot;

/// <summary>Publish synthetic metadata through the OS media broker. No files, audio or network.</summary>
internal static class PlayerSessionProbe
{
    internal static async Task RunAsync()
    {
        string marker = $"FluentFlyout-{Guid.NewGuid():N}";
        var manager = new MediaManager();
        await manager.StartAsync();
        using var player = new MediaPlayer();
        player.CommandManager.IsEnabled = false;
        var transport = player.SystemMediaTransportControls;
        transport.IsPlayEnabled = true;
        transport.IsPauseEnabled = true;
        transport.IsEnabled = true;
        try
        {
            MediaManager.MediaSession? selected = null;
            var provider = new FluentFlyoutMusicSessionProvider(() => selected);

            async Task<PlaybackSnapshot> ReadAsync(string title, int seconds)
            {
                var display = transport.DisplayUpdater;
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = title;
                display.MusicProperties.Artist = marker;
                display.Update();
                transport.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
                {
                    EndTime = TimeSpan.FromMinutes(3),
                    MaxSeekTime = TimeSpan.FromMinutes(3),
                    Position = TimeSpan.FromSeconds(seconds)
                });
                transport.PlaybackStatus = MediaPlaybackStatus.Paused;

                var deadline = DateTime.UtcNow.AddSeconds(12);
                do
                {
                    foreach (var session in manager.CurrentMediaSessions.Values.ToArray())
                    {
                        selected = session;
                        var snapshot = await provider.GetCurrentAsync();
                        if (snapshot.Track is { } track && track.Artist == marker && track.Title == title &&
                            track.Duration == TimeSpan.FromMinutes(3) && snapshot.RawPosition == TimeSpan.FromSeconds(seconds))
                            return snapshot;
                    }
                    await Task.Delay(100);
                } while (DateTime.UtcNow < deadline);
                throw new InvalidOperationException($"SMTC did not publish {title}. Sessions={manager.CurrentMediaSessions.Count}.");
            }

            var first = await ReadAsync("Fixture A", 3);
            var next = await ReadAsync("Fixture B", 8);
            if (first.Track!.SongId == next.Track!.SongId || !next.CanSeek || next.IsPlaying)
                throw new InvalidOperationException("The new SMTC track did not update identity, seek range or pause state.");
            selected = null;
            if ((await provider.GetCurrentAsync()).Track != null || provider.LastTrack != null)
                throw new InvalidOperationException("The previous track survived session loss.");
            Console.WriteLine("::notice::Windows SMTC track change, timeline, pause and session loss OK");
        }
        finally
        {
            transport.IsEnabled = false;
        }
    }
}
