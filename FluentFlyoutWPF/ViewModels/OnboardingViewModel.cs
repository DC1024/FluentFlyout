// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentFlyout.Classes;
using FluentFlyout.Classes.Settings;

namespace FluentFlyoutWPF.ViewModels;

public sealed class OnboardingStep
{
    public required string Title { get; init; }

    public required string Description { get; init; }

    public required string ImageSource { get; init; }
}

public class OnboardingViewModel : ObservableObject
{
    private int _currentStepIndex;
    private bool _isLoading = true;
    private bool _isTransitioning;

    public UserSettings Settings => SettingsManager.Current;

    public bool IsLoading
    {
        get => _isLoading;
        set => SetProperty(ref _isLoading, value);
    }

    public bool IsTransitioning
    {
        get => _isTransitioning;
        set
        {
            if (SetProperty(ref _isTransitioning, value))
            {
                GoBackCommand.NotifyCanExecuteChanged();
                GoNextCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public IReadOnlyList<OnboardingStep> Steps { get; } =
    [
        new OnboardingStep
        {
            Title = LocalizationManager.GetText("MediaFlyoutTitle", "Media Flyout"),
            Description = LocalizationManager.GetText("MediaFlyoutDescription", "Use a media key to see and control playback."),
            ImageSource = "/Resources/Onboarding/MediaFlyout.png"
        },
        new OnboardingStep
        {
            Title = LocalizationManager.GetText("VolumeFlyoutTitle", "Volume Flyout"),
            Description = LocalizationManager.GetText("VolumeFlyoutDescription", "Adjust the volume or open the volume mixer."),
            ImageSource = "/Resources/FluentFlyoutVolumeDemo.png"
        },
        new OnboardingStep
        {
            Title = LocalizationManager.GetText("LockKeysCustomizationTitle", "Lock Keys Flyout"),
            Description = LocalizationManager.GetText("LockKeysDescription", "See the status of Caps Lock, Num Lock and Scroll Lock."),
            ImageSource = "/Resources/Onboarding/LockKeysFlyout.png"
        },
        new OnboardingStep
        {
            Title = LocalizationManager.GetText("UnlockFullExperienceText", "Unlock the full FluentFlyout Lyrics experience"),
            Description = "",
            ImageSource = "/Resources/Onboarding/Taskbar.png"
        }
    ];

    public int CurrentStepIndex
    {
        get => _currentStepIndex;
        set
        {
            if (SetProperty(ref _currentStepIndex, value))
            {
                OnPropertyChanged(nameof(CurrentStep));
                OnPropertyChanged(nameof(StepProgressText));
                OnPropertyChanged(nameof(NextButtonText));
                OnPropertyChanged(nameof(IsLastStep));
                OnPropertyChanged(nameof(IsMediaStep));
                OnPropertyChanged(nameof(IsVolumeStep));
                OnPropertyChanged(nameof(IsLockKeysStep));
                OnPropertyChanged(nameof(IsPremiumStep));
                OnPropertyChanged(nameof(CanGoBack));
                GoBackCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public OnboardingStep CurrentStep => Steps[CurrentStepIndex];

    public string StepProgressText => LocalizationManager.FormatText("OnboardingStepsCounter", "Step {0} of {1}", CurrentStepIndex + 1, Steps.Count);

    public string NextButtonText => IsLastStep
        ? LocalizationManager.GetText("Finish", "Finish")
        : LocalizationManager.GetText("Next", "Next");

    public bool IsLastStep => CurrentStepIndex >= Steps.Count - 1;

    public bool IsMediaStep => CurrentStepIndex == 0;

    public bool IsVolumeStep => CurrentStepIndex == 1;

    public bool IsLockKeysStep => CurrentStepIndex == 2;

    public bool IsPremiumStep => CurrentStepIndex == 3;

    public bool CanGoBack => CurrentStepIndex > 0;

    public event EventHandler? Completed;

    public IRelayCommand GoBackCommand { get; }

    public IRelayCommand GoNextCommand { get; }

    public IRelayCommand SkipCommand { get; }

    public OnboardingViewModel()
    {
        GoBackCommand = new RelayCommand(GoBack, () => CanGoBack && !IsTransitioning);
        GoNextCommand = new RelayCommand(GoNext, () => !IsTransitioning);
        SkipCommand = new RelayCommand(Skip);
    }

    private void GoBack()
    {
        if (!CanGoBack)
        {
            return;
        }

        CurrentStepIndex--;
    }

    private void GoNext()
    {
        if (IsLastStep)
        {
            SettingsManager.SaveSettings();
            Completed?.Invoke(this, EventArgs.Empty);
            return;
        }

        CurrentStepIndex++;
    }

    private void Skip()
    {
        SettingsManager.SaveSettings();
        Completed?.Invoke(this, EventArgs.Empty);
    }
}