// Copyright (c) 2027 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;

namespace FluentFlyout.Classes.Utils;

internal sealed record PlayerProcess(int Id, long StartTime, string Path, string? ApplicationId = null)
{
    public bool IsSameInstance(PlayerProcess? current) => current != null
        && Id == current.Id && StartTime == current.StartTime
        && StringComparer.OrdinalIgnoreCase.Equals(Path, current.Path)
        && StringComparer.OrdinalIgnoreCase.Equals(ApplicationId, current.ApplicationId);
}

internal readonly record struct PlayerRegistration(string? Title, string? TargetPath);
internal readonly record struct PlayerResolution(PlayerRegistration Registration, PlayerProcess? Process);

/// <summary>Keep display metadata separate from the identity used for activation and audio writes.</summary>
internal sealed class PlayerProcessResolver(
    Func<string, PlayerRegistration> registration,
    Func<IEnumerable<PlayerProcess>> enumerate,
    Func<int, PlayerProcess?> read,
    Func<int, bool>? hasWindow = null,
    TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (PlayerResolution Value, long At)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

    public void Forget(string id)
    {
        if (!string.IsNullOrWhiteSpace(id)) _cache.TryRemove(id, out _);
    }

    public bool IsCurrent(PlayerProcess process) => process.IsSameInstance(read(process.Id));

    public PlayerResolution Resolve(string id, bool forAction = false)
    {
        if (string.IsNullOrWhiteSpace(id)) return default;
        bool fresh = _cache.TryGetValue(id, out var cached) && _time.GetElapsedTime(cached.At) < Lifetime;
        // Display updates can reuse a verified result or a short-lived miss. For a
        // write or activation, a second instance may have appeared in the meantime.
        if (fresh && !forAction && (cached.Value.Process is not { } old || IsCurrent(old)))
            return cached.Value;

        var app = fresh ? cached.Value.Registration : registration(id);
        var owner = Select(id, app.TargetPath, enumerate(), hasWindow);
        if (owner != null && !IsCurrent(owner)) owner = null;
        var resolution = new PlayerResolution(app, owner);
        // Rechecking the process must not extend the lifetime of the shell lookup.
        _cache[id] = (resolution, fresh ? cached.At : _time.GetTimestamp());
        return resolution;
    }

    internal static PlayerProcess? Select(string id, string? targetPath, IEnumerable<PlayerProcess> processes,
        Func<int, bool>? hasWindow = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var matches = processes.Select(p => (Process: p, Rank: Rank(id, targetPath, p)))
            .Where(m => m.Rank > 0).ToArray();
        if (matches.Length == 0) return null;

        int best = matches.Max(m => m.Rank);
        var owners = matches.Where(m => m.Rank == best).Select(m => m.Process).ToArray();
        if (owners.Length == 1) return owners[0];

        // A single window can identify the main process of a multi-process player.
        // Never use enumeration order to choose between installations or windows.
        if (owners.Any(p => !StringComparer.OrdinalIgnoreCase.Equals(p.Path, owners[0].Path))) return null;
        var windows = owners.Where(p => hasWindow?.Invoke(p.Id) == true).Take(2).ToArray();
        return windows.Length == 1 ? windows[0] : null;
    }

    private static int Rank(string id, string? targetPath, PlayerProcess process)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (process.Id <= 0 || process.StartTime <= 0 || string.IsNullOrWhiteSpace(process.Path)) return 0;
        if (!string.IsNullOrWhiteSpace(process.ApplicationId))
            return comparer.Equals(process.ApplicationId, id) ? 3 : 0;
        if (!string.IsNullOrWhiteSpace(targetPath))
            return comparer.Equals(process.Path, targetPath) ? 2 : 0;

        // An SMTC ID can be a complete executable name (including embedded dots).
        // Its individual words, directory names and display names are not identities.
        string executable = process.Path[(process.Path.LastIndexOf('\\') + 1)..];
        if (comparer.Equals(id, process.Path) || comparer.Equals(id, executable)) return 1;
        if (!executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return 0;
        string name = executable[..^4];
        if (comparer.Equals(id, name)) return 1;
        if (comparer.Equals(id, "ru.yandex.desktop.music"))
            return comparer.Equals(name, "YandexMusic") || comparer.Equals(name, "Yandex Music") ? 1 : 0;
        if (comparer.Equals(id, "Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge")
            || comparer.Equals(id, "Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MSEdge"))
            return comparer.Equals(name, "msedge") ? 1 : 0;
        return 0;
    }
}