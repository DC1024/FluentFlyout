// Copyright (c) 2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FluentFlyout.Lyrics.Layout;

/// <summary>A free taskbar span shared by the widget and spectrum. All distances are physical pixels.</summary>
public readonly record struct TaskbarWidgetSlot(
    int WidgetLimit, int VisualizerWidth, int GapStart, int GapEnd, int TaskbarLength, int Position)
{
    private const int Separation = 4;

    public static TaskbarWidgetSlot? Find(int taskbarLength, int desiredWidth, int visualizerWidth,
        int position, double dpiScale, IReadOnlyList<TaskbarInterval>? occupied)
    {
        if (taskbarLength <= 0 || desiredWidth <= 0 || !double.IsFinite(dpiScale) || dpiScale <= 0 ||
            occupied is null)
            return null;

        int minimum = (int)Math.Min(desiredWidth, Math.Ceiling(TaskbarFreeSpaceLayout.MinimumDisplayLength * dpiScale));
        // A short cover can be narrower than the usual minimum. Drop the
        // optional spectrum if that is the only way to fit the widget.
        return TryFit(visualizerWidth) ?? (visualizerWidth > 0 ? TryFit(0) : null);

        TaskbarWidgetSlot? TryFit(int spectrum)
        {
            int extra = spectrum > 0 ? spectrum + Separation : 0;
            double preferred = position switch
            {
                0 => -1,
                2 => taskbarLength + 1d,
                _ => Math.Max(0, (taskbarLength - desiredWidth - extra) / 2d)
            };
            var budget = TaskbarWidthBudget.Resolve(desiredWidth + extra, 0, taskbarLength,
                preferred, occupied, minimum + extra);
            if (budget.Outcome != WidthBudgetOutcome.Placed)
                return null;

            int start = (int)Math.Ceiling(budget.Gap.Start);
            int end = (int)Math.Floor(budget.Gap.End);
            int limit = Math.Min((int)budget.Width, end - start) - extra;
            return limit < minimum ? null :
                new TaskbarWidgetSlot(limit, spectrum, start, end, taskbarLength, position);
        }
    }

    public (int WidgetStart, int VisualizerStart) Arrange(int measuredWidth, bool visualizerFirst, int manualOffset)
    {
        int extra = VisualizerWidth > 0 ? VisualizerWidth + Separation : 0;
        int total = measuredWidth + extra;
        int preferred = Position switch
        {
            0 => 20,
            2 => TaskbarLength - total - 20,
            _ => (TaskbarLength - total) / 2
        };

        // Offset from the snapped position, not the edge behind a tray or a
        // Start button. A custom offset must still stay in the selected gap.
        int anchor = Math.Clamp(preferred, GapStart, GapEnd - total);
        int start = (int)Math.Clamp((long)anchor + manualOffset, GapStart, GapEnd - total);
        return visualizerFirst ? (start + extra, start) : (start, start + measuredWidth + Separation);
    }
}
