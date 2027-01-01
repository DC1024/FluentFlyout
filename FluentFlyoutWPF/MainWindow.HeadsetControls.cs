// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using FluentFlyoutWPF.Classes;

namespace FluentFlyoutWPF;

public partial class MainWindow
{
    // Play and Pause arrive through WM_SHELLHOOK. Playback state transitions
    // alone cannot distinguish a headset button from an automatic track change.
    private const int LocalInputGracePeriodMs = 500;

    private ExternalVolumeMonitor? _externalVolumeMonitor;

    private void InitializeHeadsetControls()
    {
        _externalVolumeMonitor = new ExternalVolumeMonitor(LocalInputGracePeriodMs);
        _externalVolumeMonitor.ExternalVolumeChanged += HeadsetControls_OnExternalVolumeChanged;
    }

    private void DisposeHeadsetControls()
    {
        if (_externalVolumeMonitor != null)
        {
            _externalVolumeMonitor.ExternalVolumeChanged -= HeadsetControls_OnExternalVolumeChanged;
            _externalVolumeMonitor.Dispose();
            _externalVolumeMonitor = null;
        }
    }

    private void HeadsetControls_OnExternalVolumeChanged(object? sender, EventArgs e)
    {
        if (sender == _externalVolumeMonitor)
            ShowKeyFlyouts(MediaKeySource.ExternalVolume, 0);
    }
}
