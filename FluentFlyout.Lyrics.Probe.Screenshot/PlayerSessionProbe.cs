// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using FluentFlyout.Classes.Utils;
using FluentFlyout.Lyrics.Adapter;
using FluentFlyout.Lyrics.Models;
using Windows.Media;
using Windows.Media.Playback;
using WindowsMediaController;

namespace FluentFlyout.Lyrics.Probe.Screenshot;

/// <summary>Two Windows players publish synthetic metadata through the OS media broker.
/// The packaged adapter reads both sessions without files, audio or network access.</summary>
internal static class PlayerSessionProbe
{
    private static readonly TimeSpan Duration = TimeSpan.FromMinutes(3);

    internal static void Publish(MediaPlayer player, string marker, string title, int seconds, MediaPlaybackStatus status)
    {
        player.CommandManager.IsEnabled = false;
        var transport = player.SystemMediaTransportControls;
        transport.IsPlayEnabled = true;
        transport.IsPauseEnabled = true;
        transport.IsEnabled = true;
        var display = transport.DisplayUpdater;
        display.Type = MediaPlaybackType.Music;
        display.MusicProperties.Title = title;
        display.MusicProperties.Artist = marker;
        display.Update();
        transport.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            EndTime = Duration,
            MaxSeekTime = Duration,
            Position = TimeSpan.FromSeconds(seconds)
        });
        transport.PlaybackStatus = status;
    }

    internal static void RunPeer(string marker)
    {
        using var player = new MediaPlayer();
        Publish(player, marker, "Fixture B", 21, MediaPlaybackStatus.Playing);
        // EOF also terminates the fixture if the parent exits unexpectedly.
        Console.ReadLine();
    }

    internal static async Task RunAsync(string probeDirectory)
    {
        string marker = $"FluentFlyout-{Guid.NewGuid():N}";
        var manager = new MediaManager();
        await manager.StartAsync();
        using var player = new MediaPlayer();
        MediaManager.MediaSession? selected = null;
        var provider = new FluentFlyoutMusicSessionProvider(() => selected);

        async Task<PlaybackSnapshot> ReadAsync(string title, int seconds, bool playing)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                foreach (var session in manager.CurrentMediaSessions.Values.ToArray())
                {
                    selected = session;
                    var snapshot = await provider.GetCurrentAsync();
                    if (snapshot.Track is { } track && track.Artist == marker && track.Title == title &&
                        track.Duration == Duration && snapshot.RawPosition == TimeSpan.FromSeconds(seconds) &&
                        snapshot.CanSeek && snapshot.IsPlaying == playing)
                        return snapshot;
                }
                await Task.Delay(100);
            } while (timer.Elapsed < TimeSpan.FromSeconds(12));
            throw new InvalidOperationException($"SMTC did not publish {title} at {seconds}s. Sessions={manager.CurrentMediaSessions.Count}.");
        }

        Publish(player, marker, "Fixture A", 3, MediaPlaybackStatus.Paused);
        var first = await ReadAsync("Fixture A", 3, false);
        Publish(player, marker, "Fixture B", 8, MediaPlaybackStatus.Paused);
        var next = await ReadAsync("Fixture B", 8, false);
        // SMTC provides a session-based Id. Official SongId is optional.
        if (first.Track!.Id == next.Track!.Id || first.Track.SourceApp != next.Track.SourceApp)
            throw new InvalidOperationException("Track change on the same player was not recognized.");

        // Launch the built apphost separately from the dotnet-hosted reader so
        // the same title and artist are visible under two application IDs.
        const string executable = "Probe.Screenshot.exe";
        var start = new ProcessStartInfo(Path.Combine(probeDirectory, executable))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            ArgumentList = { "--publish-fixture", marker }
        };
        for (int launch = 0; launch < 2; launch++)
        {
            using var peer = Process.Start(start) ?? throw new InvalidOperationException("Could not start the second player.");
            try
            {
                var other = await ReadAsync("Fixture B", 21, true);
                if (other.Track!.SourceApp == next.Track.SourceApp || other.Track.Id == next.Track.Id)
                    throw new InvalidOperationException("Same-song player handoff did not change identity.");

                // Use the known executable ID to exercise the same PID lookup as the volume wheel.
                int? target = MediaPlayerData.GetAndCacheProcessId(executable);
                if (target != peer.Id)
                    throw new InvalidOperationException($"Launch {launch + 1}: expected player PID {peer.Id}, got {target?.ToString() ?? "none"}.");
                var (name, icon) = MediaPlayerData.GetAndCacheMediaPlayerData(executable);
                var description = FileVersionInfo.GetVersionInfo(start.FileName).FileDescription;
                string expected = string.IsNullOrWhiteSpace(description) ? Path.GetFileNameWithoutExtension(executable) : description;
                if (name != expected || icon == null || !ReferenceEquals(icon, MediaPlayerData.GetAndCacheProcessIcon(peer.Id)))
                    throw new InvalidOperationException("Displayed player name or icon did not match the active executable.");
            }
            finally
            {
                peer.StandardInput.Close();
                if (!peer.WaitForExit(8000))
                {
                    peer.Kill();
                    throw new TimeoutException("Second player did not exit after closing its input.");
                }
            }
            if (peer.ExitCode != 0) throw new InvalidOperationException($"Second player exited with {peer.ExitCode}.");
            if (MediaPlayerData.GetAndCacheProcessId(executable) != null)
                throw new InvalidOperationException($"Closed player PID {peer.Id} is still a volume target.");
            Console.WriteLine($"::notice::Player launch {launch + 1}: PID {peer.Id} matched and released");
        }
        var resumed = await ReadAsync("Fixture B", 8, false);
        if (resumed.Track!.Id != next.Track.Id)
            throw new InvalidOperationException("Did not return to the paused player.");
        selected = null;
        if ((await provider.GetCurrentAsync()).Track != null || provider.LastTrack != null)
            throw new InvalidOperationException("The previous track survived session loss.");
        Console.WriteLine("::notice::Windows SMTC two players, track change, timeline, pause and session loss OK");
    }
}
