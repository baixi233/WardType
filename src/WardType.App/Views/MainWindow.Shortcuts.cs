using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using WardType.App.Platform;
using WardType.App.Platform.Windows;
using WardType.App.Services;
using WardType.App.UI;
using WardType.Core.AutoType;
using WardType.Core.Configuration;
using WardType.Core.CoreManagement;
using WardType.Core.Localization;
using WardType.Core.Models;
using WardType.Core.Platform;
using WardType.Core.Rules;
using WardType.Core.Security;
using WardType.Core.Vault;

namespace WardType.App.Views;

/// <summary>Shortcut manager workspace: global/quick-access/window hotkey rows and refresh.</summary>
public sealed partial class MainWindow
{

    // =========================================================================
    // Page 3: Centralized Shortcut Manager (Global / Quick Access / Main Window)
    // =========================================================================
    private ScrollViewer BuildShortcutsPage()
    {
        var viewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        PopulateShortcutsPage(viewer);
        return viewer;
    }

    private void PopulateShortcutsPage(ScrollViewer viewer)
    {
        _shortcutRecordButtons.Clear();
        _shortcutResetButtons.Clear();
        _shortcutRowFeedback.Clear();
        _activeShortcutRowFeedback = null;
        _recordingShortcutActionId = null;

        _resetAllShortcutsBtn = UiControls.ActionButton(
            I18n.Get("shortcuts.reset_all_defaults"),
            UiIcons.Refresh,
            padding: new Thickness(12, 6));
        _resetAllShortcutsBtn.Click += (_, _) =>
        {
            _recordingShortcutActionId = null;
            bool ok = _controller.ResetAllShortcuts(out var warning);
            if (ok)
                SetShortcutsFeedback(I18n.Get("shortcuts.all_shortcuts_restored_to_defaults"), isError: false, isRecording: false);
            else
                SetShortcutsFeedback(warning ?? I18n.Get("shortcuts.default_global_shortcut_currently_occupied"), isError: true, isRecording: false);
            RefreshShortcutsPage();
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,Auto"),
            Children =
            {
                new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = I18n.Get("shortcuts.shortcut_manager"), FontSize = 22, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.record_hint"),
                            FontSize = 13,
                            Foreground = UiPalette.InkMuted,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            }
        };
        Grid.SetColumn(_resetAllShortcutsBtn, 2);
        _resetAllShortcutsBtn.VerticalAlignment = VerticalAlignment.Center;
        headerGrid.Children.Add(_resetAllShortcutsBtn);

        _shortcutsFeedbackText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = UiPalette.Accent,
            TextWrapping = TextWrapping.Wrap
        };
        _shortcutsFeedbackBanner = new Border
        {
            Background = UiPalette.AccentSoftBg,
            BorderBrush = UiPalette.AccentSoftBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 9),
            IsVisible = false,
            Child = _shortcutsFeedbackText
        };

        // Card 1: Global System Shortcut
        _globalHotkeyStatusText = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold };
        _globalHotkeyStatusPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _globalHotkeyStatusText
        };

        var globalRows = new StackPanel { Spacing = 8 };
        foreach (var def in ShortcutCatalog.GetByScope(ShortcutScope.Global))
            globalRows.Children.Add(BuildShortcutRow(def, _globalHotkeyStatusPill));

        var globalCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = I18n.Get("shortcuts.global_system_shortcut"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.global.description"),
                            FontSize = 12,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                globalRows
            }
        });

        // Card 2: Quick Access Panel Shortcuts
        var quickRows = new StackPanel { Spacing = 8 };
        foreach (var def in ShortcutCatalog.GetByScope(ShortcutScope.QuickAccess))
            quickRows.Children.Add(BuildShortcutRow(def));

        var fixedKeysStrip = new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Child = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock
                    {
                        Text = I18n.Get("shortcuts.fixed_navigation"),
                        FontSize = 11.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = UiPalette.InkSecondary,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    },
                    BuildFixedShortcutChip("Enter", I18n.Get("shortcuts.run_selected_fill_mode")),
                    BuildFixedShortcutChip("↑ / ↓", I18n.Get("shortcuts.select_item")),
                    BuildFixedShortcutChip("Esc", I18n.Get("shortcuts.close_abort"))
                }
            }
        };

        var quickCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = I18n.Get("shortcuts.quick_access_panel_shortcuts"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.active_while_quick_access_open_click_any_shortcut"),
                            FontSize = 12,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                quickRows,
                fixedKeysStrip
            }
        });

        // Card 3: Main Window Productivity Shortcuts
        var mainRows = new StackPanel { Spacing = 8 };
        foreach (var def in ShortcutCatalog.GetByScope(ShortcutScope.MainWindow))
            mainRows.Children.Add(BuildShortcutRow(def));

        var mainCard = UiControls.Card(new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = I18n.Get("shortcuts.main_window_shortcuts"), FontSize = 15, FontWeight = FontWeight.Bold, Foreground = UiPalette.InkPrimary },
                        new TextBlock
                        {
                            Text = I18n.Get("shortcuts.main_window.description"),
                            FontSize = 12,
                            Foreground = UiPalette.InkMuted
                        }
                    }
                },
                mainRows
            }
        });

        viewer.Content = new StackPanel
        {
            MaxWidth = 840,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(28, 22, 28, 28),
            Spacing = 18,
            Children =
            {
                headerGrid,
                _shortcutsFeedbackBanner,
                globalCard,
                quickCard,
                mainCard
            }
        };

        RefreshShortcutsPage();
    }

    private Border BuildShortcutRow(ShortcutDefinition def, Control? statusBadge = null)
    {
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    Text = def.DisplayTitle,
                    FontSize = 13.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = UiPalette.InkPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        if (statusBadge != null)
            titleRow.Children.Add(statusBadge);

        var infoStack = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                titleRow,
                new TextBlock
                {
                    Text = def.DisplayDescription,
                    FontSize = 11.5,
                    Foreground = UiPalette.InkMuted,
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };

        var recordBtn = UiControls.ActionButton(
            _controller.Preferences.GetShortcutLabel(def.Id),
            padding: new Thickness(12, 6));
        recordBtn.MinWidth = 178;
        ToolTip.SetTip(recordBtn, I18n.Get("shortcuts.click_to_record_shortcut"));
        recordBtn.Click += (_, _) =>
        {
            if (string.Equals(_recordingShortcutActionId, def.Id, StringComparison.OrdinalIgnoreCase))
            {
                _recordingShortcutActionId = null;
                ClearShortcutsFeedback();
            }
            else
            {
                _recordingShortcutActionId = def.Id;
                SetShortcutsFeedback(
                    I18n.Format("shortcuts.recording_hint", OperatingSystem.IsMacOS()
                        ? "⌃ / ⌥ / ⇧ / ⌘"
                        : "Ctrl / Alt / Shift / Win"),
                    isError: false,
                    isRecording: true,
                    actionId: def.Id);
            }
            RefreshShortcutsPage();
        };

        var resetBtn = UiControls.ActionButton(I18n.Get("shortcuts.reset"), padding: new Thickness(10, 6));
        resetBtn.Click += (_, _) =>
        {
            _recordingShortcutActionId = null;
            if (_controller.TryResetShortcut(def.Id, out var err))
            {
                SetShortcutsFeedback(
                    I18n.Format("shortcuts.restored_to_default", def.DisplayTitle, def.DefaultBinding.FormatLabel()),
                    isError: false,
                    isRecording: false,
                    actionId: def.Id);
            }
            else if (!string.IsNullOrEmpty(err))
            {
                SetShortcutsFeedback(err, isError: true, isRecording: false, actionId: def.Id);
            }
            RefreshShortcutsPage();
        };

        _shortcutRecordButtons[def.Id] = recordBtn;
        _shortcutResetButtons[def.Id] = resetBtn;

        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { recordBtn, resetBtn }
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,Auto") };
        Grid.SetColumn(infoStack, 0);
        Grid.SetColumn(actionsPanel, 2);
        grid.Children.Add(infoStack);
        grid.Children.Add(actionsPanel);

        var feedback = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _shortcutRowFeedback[def.Id] = feedback;
        return new Border
        {
            Background = UiPalette.SubtleSurfaceBg,
            BorderBrush = UiPalette.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(13, 10),
            Child = new StackPanel { Spacing = 7, Children = { grid, feedback } }
        };
    }

    private static Control BuildFixedShortcutChip(string keycap, string actionLabel) =>
        new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                UiControls.Pill(keycap, UiPalette.CardBg, UiPalette.BorderStrong, UiPalette.InkPrimary, 11),
                new TextBlock { Text = actionLabel, FontSize = 11.5, Foreground = UiPalette.InkMuted, VerticalAlignment = VerticalAlignment.Center }
            }
        };

    private void ClearShortcutsFeedback()
    {
        if (_shortcutsFeedbackBanner != null)
            _shortcutsFeedbackBanner.IsVisible = false;
        if (_activeShortcutRowFeedback != null)
            _activeShortcutRowFeedback.IsVisible = false;
        _activeShortcutRowFeedback = null;
    }

    private void SetShortcutsFeedback(string message, bool isError, bool isRecording, string? actionId = null)
    {
        ClearShortcutsFeedback();
        if (actionId != null && _shortcutRowFeedback.TryGetValue(actionId, out var feedback))
        {
            feedback.Text = message;
            feedback.Foreground = isError ? UiPalette.DangerText : isRecording ? UiPalette.Accent : UiPalette.EmeraldText;
            feedback.IsVisible = true;
            _activeShortcutRowFeedback = feedback;
            feedback.BringIntoView();
            return;
        }

        if (_shortcutsFeedbackBanner == null || _shortcutsFeedbackText == null) return;
        _shortcutsFeedbackText.Text = message;
        if (isError)
        {
            _shortcutsFeedbackBanner.Background = UiPalette.DangerBg;
            _shortcutsFeedbackBanner.BorderBrush = UiPalette.DangerBorder;
            _shortcutsFeedbackText.Foreground = UiPalette.DangerText;
        }
        else if (isRecording)
        {
            _shortcutsFeedbackBanner.Background = UiPalette.AccentSoftBg;
            _shortcutsFeedbackBanner.BorderBrush = UiPalette.AccentSoftBorder;
            _shortcutsFeedbackText.Foreground = UiPalette.Accent;
        }
        else
        {
            _shortcutsFeedbackBanner.Background = UiPalette.EmeraldBg;
            _shortcutsFeedbackBanner.BorderBrush = UiPalette.EmeraldBorder;
            _shortcutsFeedbackText.Foreground = UiPalette.EmeraldText;
        }
        _shortcutsFeedbackBanner.IsVisible = true;
    }

    private void RefreshShortcutsPage()
    {
        // The page itself is built on demand; nothing to refresh until it exists.
        if (_shortcutsPage == null) return;

        var p = _controller.Preferences;
        if (_globalHotkeyStatusPill != null && _globalHotkeyStatusText != null)
        {
            bool ok = _controller.HotkeyAvailable;
            _globalHotkeyStatusText.Text = ok ? I18n.Get("shortcuts.active") : I18n.Get("shortcuts.conflict");
            _globalHotkeyStatusText.Foreground = ok ? UiPalette.EmeraldText : UiPalette.DangerText;
            _globalHotkeyStatusPill.Background = ok ? UiPalette.EmeraldBg : UiPalette.DangerBg;
            _globalHotkeyStatusPill.BorderBrush = ok ? UiPalette.EmeraldBorder : UiPalette.DangerBorder;
        }

        foreach (var def in ShortcutCatalog.All)
        {
            bool isRecordingThis = string.Equals(_recordingShortcutActionId, def.Id, StringComparison.OrdinalIgnoreCase);
            bool customized = p.IsShortcutCustomized(def.Id);

            if (_shortcutRecordButtons.TryGetValue(def.Id, out var btn))
            {
                string label = p.GetShortcutLabel(def.Id);
                bool conflict = def.Scope == ShortcutScope.Global && !_controller.HotkeyAvailable;
                btn.BorderBrush = isRecordingThis ? UiPalette.Accent : (conflict ? UiPalette.DangerBorder : UiPalette.BorderStrong);
                btn.Content = new TextBlock
                {
                    Text = isRecordingThis
                        ? I18n.Get("shortcuts.press_keys_esc_to_cancel")
                        : label,
                    FontFamily = isRecordingThis ? FontFamily.Default : new FontFamily("Consolas, Cascadia Mono, Menlo, monospace"),
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12.5,
                    Foreground = isRecordingThis ? UiPalette.Accent : (conflict ? UiPalette.DangerText : UiPalette.InkPrimary),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
            }

            if (_shortcutResetButtons.TryGetValue(def.Id, out var resetBtn))
            {
                resetBtn.IsEnabled = customized;
                resetBtn.Opacity = customized ? 1.0 : 0.45;
            }
        }

        if (_resetAllShortcutsBtn != null)
        {
            bool anyCustom = p.HasAnyCustomizedShortcut();
            _resetAllShortcutsBtn.IsEnabled = anyCustom;
        }
    }
}
