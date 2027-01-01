// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FluentFlyoutWPF.Classes;

public class AudioDeviceMonitor : IDisposable
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private static readonly Lazy<AudioDeviceMonitor> Shared = new(() => new AudioDeviceMonitor());

    private MMDeviceEnumerator? _deviceEnumerator;
    private readonly AudioDeviceNotificationClient _notificationClient;
    private DefaultDeviceChangedEventArgs? _pending;
    private volatile bool _disposed;

    internal Dispatcher Dispatcher { get; }
    internal Func<IAudioOutput?> OpenOutput { get; }

    public event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;

    public static AudioDeviceMonitor Instance => Shared.Value;

    internal static void Shutdown()
    {
        if (Shared.IsValueCreated) Shared.Value.Dispose();
    }

    internal AudioDeviceMonitor(Dispatcher dispatcher, AudioDeviceNotificationClient client,
        Func<IAudioOutput?>? openOutput = null)
    {
        Dispatcher = dispatcher;
        OpenOutput = openOutput ?? (() => GetDefaultRenderDevice() is { } device ? new AudioOutput(device) : null);
        _notificationClient = client;
        _notificationClient.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    private AudioDeviceMonitor() : this(System.Windows.Application.Current.Dispatcher, new AudioDeviceNotificationClient())
    {
        try
        {
            _deviceEnumerator = new MMDeviceEnumerator();
            _deviceEnumerator.RegisterEndpointNotificationCallback(_notificationClient);

            Logger.Info("Audio device monitoring initialized");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to initialize audio device monitoring");
        }
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        // Match GetDefaultRenderDevice so other roles cannot redirect audio controls.
        if (e.DataFlow != DataFlow.Render || e.Role != Role.Multimedia)
            return;

        // COM can report removal, a null ID and a replacement in quick succession.
        // Reopen the current default on the UI thread after the callback returns.
        if (_disposed || Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _pending, e) != null)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            var change = Interlocked.Exchange(ref _pending, null);
            if (_disposed || change == null) return;
            Logger.Info("Default audio output device changed");
            DefaultDeviceChanged?.Invoke(this, change);
        });
    }

    public MMDevice? GetDefaultRenderDevice()
    {
        try
        {
            var device = _deviceEnumerator?.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            Logger.Debug("New device: {0}", device);
            return device;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
        {
            // E_NOTFOUND is expected while all outputs are disconnected.
            return null;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to get default render device");
            return null;
        }
    }

    private static readonly PropertyKey PKEY_AudioEndpoint_FormFactor = new(
        new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);

    public static AudioEndpointType GetEndpointType(MMDevice? device)
    {
        if (device == null)
            return AudioEndpointType.Speakers;

        try
        {
            var prop = device.Properties[PKEY_AudioEndpoint_FormFactor];
            if (prop.Value is uint formFactor)
            {
                return formFactor switch
                {
                    3 or 5 => AudioEndpointType.Headphones,  // Headphones or Headset
                    9 => AudioEndpointType.DigitalDisplay,     // HDMI / DisplayPort
                    1 => AudioEndpointType.Speakers,
                    _ => AudioEndpointType.Other
                };
            }
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to read audio endpoint form factor");
        }

        return AudioEndpointType.Speakers;
    }

    public MMDevice? GetDeviceById(string deviceId)
    {
        try
        {
            var device = _deviceEnumerator?.GetDevice(deviceId);
            Logger.Debug("Got device by id {0}: {1}", deviceId, device);
            return device;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to get device by id {0}", deviceId);
            // TODO: we could investigate if returning GetDefaultRenderDevice() works as a fallback for returning null
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notificationClient.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        DefaultDeviceChanged = null;

        if (_deviceEnumerator != null)
        {
            try
            {
                _deviceEnumerator.UnregisterEndpointNotificationCallback(_notificationClient);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to unregister device notification callback");
            }
        }

        if (_deviceEnumerator != null)
        {
            try
            {
                _deviceEnumerator.Dispose();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to dispose device enumerator");
            }
            finally
            {
                _deviceEnumerator = null;
            }
        }

        GC.SuppressFinalize(this);
    }
}

// classes to handle audio device notifications
public class AudioDeviceNotificationClient : IMMNotificationClient
{
    public event EventHandler<DefaultDeviceChangedEventArgs>? DefaultDeviceChanged;

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string? defaultDeviceId)
    {
        DefaultDeviceChanged?.Invoke(this, new DefaultDeviceChangedEventArgs(flow, role, defaultDeviceId));
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
    public void OnDeviceAdded(string pwstrDeviceId) { }
    public void OnDeviceRemoved(string deviceId) { }
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
}

public class DefaultDeviceChangedEventArgs(DataFlow dataFlow, Role role, string? deviceId) : EventArgs
{
    public DataFlow DataFlow { get; } = dataFlow;
    public Role Role { get; } = role;
    public string? DeviceId { get; } = deviceId;
}