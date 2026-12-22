// Copyright (C) 2026 Rana GmbH — GPLv3. See LICENSE at the repository root.

using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FileFluss.App.Services;

/// <summary>
/// The few brushes the Fluent theme doesn't provide: Explorer's translucent accent selection,
/// readable accent text on both light and dark backgrounds. Rebuilt whenever Windows changes
/// its theme or accent colour.
/// </summary>
public static class ThemeBrushes
{
    public static bool IsDark { get; private set; }

    public static void Install(Application application)
    {
        Apply(application);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            {
                application.Dispatcher.BeginInvoke(() => Apply(application));
            }
        };
    }

    public static void Apply(Application application)
    {
        IsDark = ReadIsDark();
        var accent = SystemColors.AccentColor;
        var resources = application.Resources;
        var selection=SelectionColors(IsDark);
        bool highContrast=SystemParameters.HighContrast;
        resources["RowSelectedBrush"]=Frozen(highContrast?SystemColors.HighlightColor:selection.Active);
        resources["RowSelectedInactiveBrush"]=Frozen(highContrast?SystemColors.HighlightColor:selection.Inactive);
        resources["RowSelectedBorderBrush"]=Frozen(highContrast?SystemColors.HighlightTextColor:selection.ActiveBorder);
        resources["RowSelectedInactiveBorderBrush"]=Frozen(highContrast?SystemColors.HighlightTextColor:selection.InactiveBorder);
        resources["RowSelectedTextBrush"]=Frozen(highContrast?SystemColors.HighlightTextColor:selection.Text);
        resources["SelectedTabBrush"]=Frozen(highContrast?SystemColors.HighlightColor:selection.Active);
        resources["SelectedInactiveTabBrush"]=Frozen(highContrast?SystemColors.HighlightColor:selection.Inactive);
        resources["RowFocusBrush"]=Frozen(highContrast?SystemColors.HighlightTextColor:selection.ActiveBorder);
        resources["AccentTextBrush"] = Frozen(IsDark ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark1);
        // The pane remains distinguishable even with Windows' grey accent.
        var focus=SystemParameters.HighContrast?SystemColors.HighlightColor:StorageCapacityColors(IsDark).Fill;
        resources["ActivePanelBrush"] = Frozen(focus);
        resources["ActivePanelHeaderBrush"] = Frozen(Color.FromArgb(IsDark?(byte)0x45:(byte)0x24,focus.R,focus.G,focus.B));
        resources["ActivePanelTextBrush"] = Frozen(SystemParameters.HighContrast?SystemColors.WindowTextColor:
            IsDark?Color.FromRgb(0x9B,0xDC,0xFF):Color.FromRgb(0x00,0x58,0x90));
        resources["ConnectedBrush"] = Frozen(Color.FromRgb(0x2E, 0xB8, 0x4F));
        resources["DisconnectedBrush"] = Frozen(Color.FromRgb(0x9A, 0x9A, 0x9A));
        resources["DangerBrush"] = Frozen(IsDark ? Color.FromRgb(0xFF, 0x99, 0xA4) : Color.FromRgb(0xC4, 0x2B, 0x1C));
        var capacity = StorageCapacityColors(IsDark);
        resources["StorageCapacityFillBrush"] = Frozen(capacity.Fill);
        resources["StorageCapacityTrackBrush"] = Frozen(capacity.Track);
        resources["StorageCapacityLowBrush"] = Frozen(capacity.Low);
    }

    /// <summary>Explorer-like blue usage, distinct from even a grey/black Windows accent.
    /// Both palettes keep the occupied and remaining parts distinguishable.</summary>
    internal static (Color Fill, Color Track, Color Low) StorageCapacityColors(bool dark)
        => dark
            ? (Color.FromRgb(0x36,0xB3,0xEC), Color.FromRgb(0x49,0x48,0x50), Color.FromRgb(0xFF,0x78,0x85))
            : (Color.FromRgb(0x00,0x6C,0xA8), Color.FromRgb(0xDC,0xDF,0xE4), Color.FromRgb(0xB8,0x20,0x30));

    // A readable selection is independent of the Windows accent and of
    // transient keyboard focus (menus, address field, toolbar).
    internal static (Color Active,Color Inactive,Color ActiveBorder,Color InactiveBorder,Color Text) SelectionColors(bool dark)
        =>dark
            ?(Color.FromRgb(0x20,0x52,0x75),Color.FromRgb(0x36,0x45,0x55),
                Color.FromRgb(0x36,0xB3,0xEC),Color.FromRgb(0x7B,0x97,0xB2),Colors.White)
            :(Color.FromRgb(0xBF,0xE2,0xF9),Color.FromRgb(0xDF,0xE8,0xF0),
                Color.FromRgb(0x00,0x6C,0xA8),Color.FromRgb(0x77,0x8B,0xA0),Color.FromRgb(0x10,0x20,0x30));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static bool ReadIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
    }
}
