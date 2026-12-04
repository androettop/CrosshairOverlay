using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CrosshairOverlay.Platform;

namespace CrosshairOverlay;

public partial class ConfigWindow : Window
{
    private const double PresetPreviewHeight = 154;
    private static readonly TimeSpan DebugUnlockWindow = TimeSpan.FromSeconds(5);
    private const int DebugUnlockClickCount = 10;

    private readonly OverlaySettingsStore _settingsStore;
    private readonly IReadOnlyList<PixelRect> _monitorBounds;
    private readonly IScreenCaptureAccess? _screenCaptureAccess;
    private readonly AimInputMonitor? _aimInput;
    private bool _aimTestDetected;
    private bool _aimSetupExpanded;
    private bool _aimCopyFeedbackActive;
    private AimButton _aimTestButton = Platform.AimButton.Right;
    private readonly List<CheckBox> _monitorCheckBoxes = [];
    private readonly List<SearchSection> _searchSections = [];
    private readonly List<(TextBlock Label, OverlayPreset Preset)> _presetLabels = [];
    private readonly Queue<DateTime> _debugUnlockClicks = [];
    private IImage? _presetBackground;
    private bool _isUpdatingUi;
    private bool _isInitialized;

    public ConfigWindow()
        : this(new OverlaySettingsStore(new SettingsService()), [new PixelRect(0, 0, 1920, 1080)], null, null)
    {
    }

    public ConfigWindow(OverlaySettingsStore settingsStore, IReadOnlyList<PixelRect> monitorBounds,
        IScreenCaptureAccess? screenCaptureAccess, AimInputMonitor? aimInput)
    {
        _settingsStore = settingsStore;
        _aimInput = aimInput;
        _monitorBounds = monitorBounds;
        _screenCaptureAccess = screenCaptureAccess?.RequiresPermission == true ? screenCaptureAccess : null;
        _isUpdatingUi = true;
        InitializeComponent();
        Icon = App.TryCreateTrayIcon();
        HeaderLogo.PointerReleased += OnHeaderLogoPointerReleased;
        InitializeSearchSections();
        BuildMonitorSelectors();
        BuildPresets();

        ScreenCaptureAccessCard.IsVisible = _screenCaptureAccess is not null;
        if (_screenCaptureAccess is not null)
        {
            _screenCaptureAccess.StateChanged += OnScreenCaptureStateChanged;
        }

        AimInputAccessCard.IsVisible = _aimInput?.ShowsAccessCard == true;
        if (_aimInput is not null)
        {
            _aimInput.ButtonsChanged += OnAimInputChanged;
            _aimInput.AccessChanged += OnAimInputChanged;
        }

        _settingsStore.SettingsChanged += OnStoreSettingsChanged;
        Closed += OnClosed;

        PopulateFromSettings(_settingsStore.Current);
        _isUpdatingUi = false;
        _isInitialized = true;
    }

    private void OnStoreSettingsChanged(object? sender, OverlaySettings settings)
    {
        PopulateFromSettings(settings);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _settingsStore.SettingsChanged -= OnStoreSettingsChanged;

        if (_screenCaptureAccess is not null)
        {
            _screenCaptureAccess.StateChanged -= OnScreenCaptureStateChanged;
        }

        if (_aimInput is not null)
        {
            _aimInput.ButtonsChanged -= OnAimInputChanged;
            _aimInput.AccessChanged -= OnAimInputChanged;
        }
    }

    private void OnAimInputChanged(object? sender, EventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateAimCards);
    }

    private void UpdateAimCards()
    {
        UpdateAimTestPanel();
        UpdateAimInputAccessCard();
    }

    private AimButton SelectedAimButton => AimButton.SelectedIndex switch
    {
        1 => Platform.AimButton.Middle,
        2 => Platform.AimButton.Back,
        3 => Platform.AimButton.Forward,
        _ => Platform.AimButton.Right,
    };

    /// <summary>
    /// The live test is what makes the feature trustworthy on every system: whatever the platform
    /// or the permissions, the user presses the button and sees whether it is detected.
    /// </summary>
    private void UpdateAimTestPanel()
    {
        var button = SelectedAimButton;
        if (button != _aimTestButton)
        {
            _aimTestButton = button;
            _aimTestDetected = false;
        }

        AimTestTitle.Text = string.Format(L("AimTestTitle"), L($"AimButtonInline_{button}"));

        if (_aimInput is null)
        {
            AimTestStatus.Text = L("AimTestUnavailable");
            AimTestDot.Background = new SolidColorBrush(Color.Parse("#6B7280"));
            return;
        }

        var isDown = (_aimInput.Buttons & button.ToMask()) != 0;
        _aimTestDetected |= isDown;

        var (statusKey, colour) = isDown
            ? (HideWhileAiming.IsChecked == true ? "AimTestPressedHiding" : "AimTestPressed", "#4ADE80")
            : _aimTestDetected
                ? ("AimTestDetected", "#22C55E")
                : ("AimTestWaiting", "#6B7280");

        AimTestStatus.Text = L(statusKey);
        AimTestDot.Background = new SolidColorBrush(Color.Parse(colour));
    }

    private void UpdateAimInputAccessCard()
    {
        if (_aimInput is null || !_aimInput.ShowsAccessCard)
        {
            return;
        }

        var access = _aimInput.Access;
        var isMac = OperatingSystem.IsMacOS();

        var (statusKey, descriptionKey, colour) = access switch
        {
            AimInputAccess.FullDirect => ("AimAccessFullDirect", "AimAccessFullDirectDescription", "#22C55E"),
            AimInputAccess.XWaylandOnly => ("AimAccessXWayland", "AimAccessXWaylandDescription", "#EAB308"),
            AimInputAccess.PendingRelogin => ("AimAccessRelogin", "AimAccessReloginDescription", "#EAB308"),
            AimInputAccess.NeedsPermission => ("AimAccessMacPermission", "AimAccessMacPermissionDescription", "#EAB308"),
            AimInputAccess.Unavailable => ("AimAccessUnavailable", "AimAccessUnavailableDescription", "#EF4444"),
            _ => isMac
                ? ("AimAccessMacGranted", "AimAccessMacGrantedDescription", "#22C55E")
                : ("AimAccessFullDirect", "AimAccessFullDirectDescription", "#22C55E"),
        };

        AimInputAccessTitle.Text = L("AimAccessTitle");
        AimInputStatusText.Text = L(statusKey);
        AimInputAccessDescription.Text = L(descriptionKey);
        AimInputStatusDot.Background = new SolidColorBrush(Color.Parse(colour));

        // The input group steps only make sense while direct access is what is missing.
        var canSetUpDirectAccess = access == AimInputAccess.XWaylandOnly;
        AimInputSetupPanel.IsVisible = canSetUpDirectAccess && _aimSetupExpanded;
        AimInputSetupStep1.Text = L("AimSetupStep1");
        AimInputSetupStep2.Text = L("AimSetupStep2");
        AimInputSetupNote.Text = L("AimSetupNote");
        if (!_aimCopyFeedbackActive)
        {
            AimInputCopyButton.Content = L("Copy");
        }

        AimInputPrimaryButton.IsVisible = canSetUpDirectAccess || access == AimInputAccess.NeedsPermission;
        AimInputPrimaryButton.Content = access == AimInputAccess.NeedsPermission
            ? L("AimOpenSystemSettings")
            : _aimSetupExpanded ? L("AimHideSteps") : L("AimEnableAllGames");

        AimInputRecheckButton.IsVisible = access is AimInputAccess.NeedsPermission or AimInputAccess.PendingRelogin
            || (canSetUpDirectAccess && _aimSetupExpanded);
        AimInputRecheckButton.Content = L("AimCheckAgain");
    }

    private void OnAimInputPrimary(object? sender, RoutedEventArgs e)
    {
        if (_aimInput is null)
        {
            return;
        }

        if (_aimInput.Access == AimInputAccess.NeedsPermission)
        {
            _aimInput.RequestAccess();
            return;
        }

        _aimSetupExpanded = !_aimSetupExpanded;
        UpdateAimInputAccessCard();
    }

    private void OnAimInputRecheck(object? sender, RoutedEventArgs e)
    {
        _aimInput?.RefreshAccess();
    }

    private async void OnCopyAimInputCommand(object? sender, RoutedEventArgs e)
    {
        var clipboard = Clipboard;
        if (clipboard is null)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(AimInputSetupCommand.Text ?? string.Empty);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"Copy to clipboard failed: {ex.Message}");
            return;
        }

        _aimCopyFeedbackActive = true;
        AimInputCopyButton.Content = L("Copied");
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2));
        _aimCopyFeedbackActive = false;
        AimInputCopyButton.Content = L("Copy");
    }

    private void OnScreenCaptureStateChanged(object? sender, EventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateScreenCaptureAccessCard);
    }

    private void OnRequestScreenCaptureAccess(object? sender, RoutedEventArgs e)
    {
        if (_screenCaptureAccess is null)
        {
            return;
        }

        // Asking for access is only meaningful while motion detection is on, since that is what
        // owns the session; turn it on for the user rather than opening a session nothing consumes.
        if (!_settingsStore.Current.EnableMotionDetection)
        {
            EnableMotionDetection.IsChecked = true;
            return;
        }

        _screenCaptureAccess.RequestAccess();
    }

    private void UpdateScreenCaptureAccessCard()
    {
        if (_screenCaptureAccess is null)
        {
            return;
        }

        var state = _screenCaptureAccess.State;
        ScreenCaptureAccessTitle.Text = L("ScreenCaptureAccess");
        ScreenCaptureAccessDescription.Text = L("ScreenCaptureAccessDescription");

        var (statusKey, colour) = state switch
        {
            ScreenCaptureAccessState.Active => ("ScreenCaptureActive", "#22C55E"),
            ScreenCaptureAccessState.Requesting => ("ScreenCaptureRequesting", "#EAB308"),
            ScreenCaptureAccessState.Denied => ("ScreenCaptureDenied", "#EF4444"),
            ScreenCaptureAccessState.Failed => ("ScreenCaptureFailed", "#EF4444"),
            _ => ("ScreenCaptureInactive", "#6B7280"),
        };

        var status = L(statusKey);
        if (state == ScreenCaptureAccessState.Failed && _screenCaptureAccess.StateDetail is { Length: > 0 } detail)
        {
            status = $"{status} — {detail}";
        }

        ScreenCaptureStatusText.Text = status;
        ScreenCaptureStatusDot.Background = new SolidColorBrush(Color.Parse(colour));
        ScreenCaptureRequestButton.Content = state == ScreenCaptureAccessState.Active
            ? L("ScreenCaptureReconnect")
            : L("ScreenCaptureGrant");
    }

    private void PopulateFromSettings(OverlaySettings settings)
    {
        _isUpdatingUi = true;

        Language.SelectedIndex = string.Equals(settings.Language, "es", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

        EnableCenterDot.IsChecked = settings.EnableCenterDot;
        CenterDotShape.SelectedIndex = ToShapeIndex(settings.CenterDotShape);
        CenterDotSize.Value = settings.CenterDotSize;
        CenterDotOpacity.Value = settings.CenterDotOpacity;
        CenterDotColor.Text = settings.CenterDotColor;

        EnableDotGrid.IsChecked = settings.EnableDotGrid;
        DotGridPointShape.SelectedIndex = ToShapeIndex(settings.DotGridPointShape);
        DotGridAreaShape.SelectedIndex = ToAreaShapeIndex(settings.DotGridAreaShape);
        DotGridPointSize.Value = settings.DotGridPointSize;
        DotGridSpacing.Value = settings.DotGridSpacing;
        DotGridRows.Value = settings.DotGridRows;
        DotGridColumns.Value = settings.DotGridColumns;
        DotGridRadiusPoints.Value = settings.DotGridRadiusPoints;
        DotGridOpacity.Value = settings.DotGridOpacity;
        DotGridColor.Text = settings.DotGridColor;

        EnableCrosshair.IsChecked = settings.EnableCrosshair;
        CrosshairHorizontalLength.Value = settings.CrosshairHorizontalLength;
        CrosshairVerticalLength.Value = settings.CrosshairVerticalLength;
        CrosshairGap.Value = settings.CrosshairGap;
        CrosshairThickness.Value = settings.CrosshairThickness;
        CrosshairOpacity.Value = settings.CrosshairOpacity;
        CrosshairColor.Text = settings.CrosshairColor;

        EnableMotionDetection.IsChecked = settings.EnableMotionDetection;
        MotionRegionPreview.IsChecked = settings.MotionRegionPreview;
        MotionRegionSize.Value = settings.MotionRegionSize;
        MotionSmoothingFrames.Value = settings.MotionSmoothingFrames;
        MotionCancellationIntensity.Value = settings.MotionCancellationIntensity;
        MotionCaptureFps.Value = settings.MotionCaptureFps;
        MotionDeadZonePixels.Value = settings.MotionDeadZonePixels;
        HideWhileAiming.IsChecked = settings.HideWhileAiming;
        AimButton.SelectedIndex = (int)AimButtonExtensions.Parse(settings.AimButton);
        AimMode.SelectedIndex = string.Equals(settings.AimMode, "Toggle", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        DebugShowMotionCapturePreview.IsChecked = settings.DebugShowMotionCapturePreview;
        DebugAllowConfigWindowCapture.IsChecked = settings.DebugAllowConfigWindowCapture;
        DebugAllowOverlayCapture.IsChecked = settings.DebugAllowOverlayCapture;
        UpdateDebugTabVisibility(settings.DebugTabUnlocked);
        var enabledMonitors = new HashSet<int>(settings.EnabledMonitorIndices ?? []);
        for (var i = 0; i < _monitorCheckBoxes.Count; i++)
        {
            _monitorCheckBoxes[i].IsChecked = enabledMonitors.Contains(i);
        }

        ApplyLocalization();
        UpdateLabels();
        UpdateDotGridAreaEditors();
        ApplySearch();

        _isUpdatingUi = false;
    }

    private void OnDotGridAreaShapeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized)
        {
            return;
        }

        UpdateDotGridAreaEditors();
        OnAnySettingChanged(sender, e);
    }

    private void OnHeaderLogoPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || _settingsStore.Current.DebugTabUnlocked)
        {
            return;
        }

        var now = DateTime.UtcNow;
        _debugUnlockClicks.Enqueue(now);
        while (_debugUnlockClicks.Count > 0 && now - _debugUnlockClicks.Peek() > DebugUnlockWindow)
        {
            _debugUnlockClicks.Dequeue();
        }

        if (_debugUnlockClicks.Count < DebugUnlockClickCount)
        {
            return;
        }

        _debugUnlockClicks.Clear();
        _settingsStore.Update(settings => settings.DebugTabUnlocked = true);
    }

    private void OnHideDebugTab(object? sender, RoutedEventArgs e)
    {
        SettingsTabs.SelectedItem = GeneralTab;
        _settingsStore.Update(settings => settings.DebugTabUnlocked = false);
    }

    private void UpdateDebugTabVisibility(bool isUnlocked)
    {
        if (!isUnlocked && ReferenceEquals(SettingsTabs.SelectedItem, DebugTab))
        {
            SettingsTabs.SelectedItem = GeneralTab;
        }

        DebugTab.IsVisible = isUnlocked;
        DebugTabHeader.IsVisible = isUnlocked;
    }

    private void OnAnySettingChanged(object? sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi || !_isInitialized)
        {
            return;
        }

        ApplyLocalization();
        UpdateLabels();

        _settingsStore.Update(settings =>
        {
            settings.Language = Language.SelectedIndex == 0 ? "es" : "en";
            settings.EnableCenterDot = EnableCenterDot.IsChecked ?? false;
            settings.CenterDotShape = FromShapeIndex(CenterDotShape.SelectedIndex);
            settings.CenterDotSize = CenterDotSize.Value;
            settings.CenterDotOpacity = CenterDotOpacity.Value;
            settings.CenterDotColor = CenterDotColor.Text?.Trim() ?? "#FFFFFF";

            settings.EnableDotGrid = EnableDotGrid.IsChecked ?? false;
            settings.DotGridPointShape = FromShapeIndex(DotGridPointShape.SelectedIndex);
            settings.DotGridAreaShape = FromAreaShapeIndex(DotGridAreaShape.SelectedIndex);
            settings.DotGridPointSize = DotGridPointSize.Value;
            settings.DotGridSpacing = DotGridSpacing.Value;
            settings.DotGridRows = (int)Math.Round(DotGridRows.Value);
            settings.DotGridColumns = (int)Math.Round(DotGridColumns.Value);
            settings.DotGridRadiusPoints = (int)Math.Round(DotGridRadiusPoints.Value);
            settings.DotGridOpacity = DotGridOpacity.Value;
            settings.DotGridColor = DotGridColor.Text?.Trim() ?? "#00FF00";

            settings.EnableCrosshair = EnableCrosshair.IsChecked ?? false;
            settings.CrosshairHorizontalLength = CrosshairHorizontalLength.Value;
            settings.CrosshairVerticalLength = CrosshairVerticalLength.Value;
            settings.CrosshairGap = CrosshairGap.Value;
            settings.CrosshairThickness = CrosshairThickness.Value;
            settings.CrosshairOpacity = CrosshairOpacity.Value;
            settings.CrosshairColor = CrosshairColor.Text?.Trim() ?? "#FF0000";

            settings.EnableMotionDetection = EnableMotionDetection.IsChecked ?? false;
            settings.MotionRegionPreview = MotionRegionPreview.IsChecked ?? false;
            settings.MotionRegionSize = (int)Math.Round(MotionRegionSize.Value);
            settings.MotionSmoothingFrames = (int)Math.Round(MotionSmoothingFrames.Value);
            settings.MotionCancellationIntensity = MotionCancellationIntensity.Value;
            settings.MotionCaptureFps = (int)Math.Round(MotionCaptureFps.Value);
            settings.MotionDeadZonePixels = MotionDeadZonePixels.Value;
            settings.HideWhileAiming = HideWhileAiming.IsChecked ?? false;
            settings.AimButton = SelectedAimButton.ToString();
            settings.AimMode = AimMode.SelectedIndex == 1 ? "Toggle" : "Hold";
            settings.DebugShowMotionCapturePreview = DebugShowMotionCapturePreview.IsChecked ?? false;
            settings.DebugAllowConfigWindowCapture = DebugAllowConfigWindowCapture.IsChecked ?? false;
            settings.DebugAllowOverlayCapture = DebugAllowOverlayCapture.IsChecked ?? false;

            settings.EnabledMonitorIndices = GetSelectedMonitorIndices();
        });
    }

    private void BuildMonitorSelectors()
    {
        MonitorSelectorPanel.Children.Clear();
        _monitorCheckBoxes.Clear();

        for (var i = 0; i < _monitorBounds.Count; i++)
        {
            var checkBox = new CheckBox();
            checkBox.IsCheckedChanged += OnAnySettingChanged;
            _monitorCheckBoxes.Add(checkBox);
            MonitorSelectorPanel.Children.Add(checkBox);
        }

        ApplyLocalization();
    }

    private void BuildPresets()
    {
        _presetBackground = TryLoadPresetBackground();
        PresetsPanel.Children.Clear();
        _presetLabels.Clear();

        foreach (var preset in OverlayPresets.All)
        {
            PresetsPanel.Children.Add(CreatePresetCard(preset));
        }

        foreach (var userPreset in _settingsStore.Current.UserPresets)
        {
            PresetsPanel.Children.Add(CreateUserPresetCard(userPreset));
        }

        PresetsPanel.Children.Add(CreateNewPresetCard());
    }

    private Control CreatePresetCard(OverlayPreset preset)
    {
        // Build a settings snapshot for the preview by starting from defaults and applying the preset.
        var previewSettings = new OverlaySettings();
        preset.Apply(previewSettings);

        var crosshair = new CrosshairControl
        {
            Width = OverlayPresets.BasePreviewWidth,
            Height = OverlayPresets.BasePreviewHeight,
        };
        crosshair.ApplySettings(previewSettings);

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = crosshair,
            RenderTransform = new ScaleTransform(0.68, 0.68),
            RenderTransformOrigin = new RelativePoint(new Point(0.5, 0.5), RelativeUnit.Relative),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var previewLayer = new Grid();
        if (_presetBackground is not null)
        {
            previewLayer.Children.Add(new Image
            {
                Source = _presetBackground,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            });
        }

        previewLayer.Children.Add(viewbox);

        var previewContainer = new Border
        {
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Height = PresetPreviewHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = previewLayer,
        };

        var nameLabel = new TextBlock
        {
            Text = L(preset.NameKey),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            FontWeight = FontWeight.SemiBold,
        };
        _presetLabels.Add((nameLabel, preset));

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(previewContainer);
        stack.Children.Add(nameLabel);

        var normalBg = new SolidColorBrush(new Color(255, 25, 28, 36));
        var hoverBg = new SolidColorBrush(new Color(255, 38, 43, 55));

        var card = new Border
        {
            Background = normalBg,
            BorderBrush = new SolidColorBrush(new Color(255, 52, 58, 68)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Margin = new Thickness(3),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = stack,
        };

        card.PointerEntered += (_, _) => card.Background = hoverBg;
        card.PointerExited += (_, _) => card.Background = normalBg;
        card.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                _settingsStore.Update(preset.Apply);
            }
        };

        return card;
    }

    private static IImage? TryLoadPresetBackground()
    {
        try
        {
            var uri = new Uri("avares://CrosshairOverlay/assets/presets/preset-bg.png");
            using var stream = AssetLoader.Open(uri);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private Control CreateUserPresetCard(UserPreset userPreset)
    {
        var id = userPreset.Id;

        var previewSettings = OverlayPresets.ToPreviewSettings(userPreset.Values);
        var crosshair = new CrosshairControl
        {
            Width = OverlayPresets.BasePreviewWidth,
            Height = OverlayPresets.BasePreviewHeight,
        };
        crosshair.ApplySettings(previewSettings);

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = crosshair,
            RenderTransform = new ScaleTransform(0.68, 0.68),
            RenderTransformOrigin = new RelativePoint(new Point(0.5, 0.5), RelativeUnit.Relative),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var previewLayer = new Grid();
        if (_presetBackground is not null)
        {
            previewLayer.Children.Add(new Image
            {
                Source = _presetBackground,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            });
        }
        previewLayer.Children.Add(viewbox);

        var previewContainer = new Border
        {
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Height = PresetPreviewHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = previewLayer,
        };
        previewContainer.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                _settingsStore.ApplyUserPreset(id);
            }
        };

        // --- Flyout with menu / rename / delete-confirm states ---
        var flyoutContent = new StackPanel { Spacing = 4, MinWidth = 180, Margin = new Thickness(2) };
        var flyout = new Flyout { Content = flyoutContent };

        void ShowMenu()
        {
            flyoutContent.Children.Clear();
            var overwriteBtn = new Button
            {
                Content = L("Preset_Action_Overwrite"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 2),
            };
            var renameBtn = new Button
            {
                Content = L("Preset_Action_Rename"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 2),
            };
            var deleteBtn = new Button
            {
                Content = L("Preset_Action_Delete"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            overwriteBtn.Click += (_, _) =>
            {
                flyout.Hide();
                _settingsStore.OverwriteUserPreset(id);
                BuildPresets();
            };
            renameBtn.Click += (_, _) => ShowRename();
            deleteBtn.Click += (_, _) => ShowDeleteConfirm();
            flyoutContent.Children.Add(overwriteBtn);
            flyoutContent.Children.Add(renameBtn);
            flyoutContent.Children.Add(deleteBtn);
        }

        void ShowRename()
        {
            flyoutContent.Children.Clear();
            var nameBox = new TextBox
            {
                Text = userPreset.Name,
                MaxLength = 40,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var confirmBtn = new Button { Content = "✓", Padding = new Thickness(8, 4) };
            var cancelBtn = new Button { Content = "✗", Padding = new Thickness(8, 4) };
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 4,
                Margin = new Thickness(0, 4, 0, 0),
            };
            btnRow.Children.Add(confirmBtn);
            btnRow.Children.Add(cancelBtn);
            void Confirm()
            {
                var newName = nameBox.Text?.Trim() ?? "";
                if (string.IsNullOrEmpty(newName)) return;
                flyout.Hide();
                _settingsStore.RenameUserPreset(id, newName);
                BuildPresets();
            }
            nameBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) Confirm();
                else if (e.Key == Key.Escape) ShowMenu();
            };
            confirmBtn.Click += (_, _) => Confirm();
            cancelBtn.Click += (_, _) => ShowMenu();
            flyoutContent.Children.Add(nameBox);
            flyoutContent.Children.Add(btnRow);
            nameBox.AttachedToVisualTree += (_, _) => { nameBox.Focus(); nameBox.SelectAll(); };
        }

        void ShowDeleteConfirm()
        {
            flyoutContent.Children.Clear();
            var confirmText = new TextBlock
            {
                Text = L("Preset_Delete_Confirm"),
                Foreground = new SolidColorBrush(new Color(255, 220, 80, 80)),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 200,
                Margin = new Thickness(0, 0, 0, 6),
            };
            var confirmBtn = new Button { Content = "✓", Padding = new Thickness(8, 4) };
            var cancelBtn = new Button { Content = "✗", Padding = new Thickness(8, 4) };
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 4,
            };
            btnRow.Children.Add(confirmBtn);
            btnRow.Children.Add(cancelBtn);
            confirmBtn.Click += (_, _) =>
            {
                flyout.Hide();
                _settingsStore.DeleteUserPreset(id);
                BuildPresets();
            };
            cancelBtn.Click += (_, _) => ShowMenu();
            flyoutContent.Children.Add(confirmText);
            flyoutContent.Children.Add(btnRow);
        }

        ShowMenu();

        // Options button (•••) that opens the flyout
        var optionsBtn = new Button
        {
            Content = "•••",
            Padding = new Thickness(6, 2),
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        FlyoutBase.SetAttachedFlyout(optionsBtn, flyout);
        optionsBtn.Click += (_, _) =>
        {
            ShowMenu();
            FlyoutBase.ShowAttachedFlyout(optionsBtn);
        };

        // Bottom row: name left, options button right
        var nameLabel = new TextBlock
        {
            Text = userPreset.Name,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 4, 0),
        };
        var bottomRow = new Grid();
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        Grid.SetColumn(nameLabel, 0);
        Grid.SetColumn(optionsBtn, 1);
        bottomRow.Children.Add(nameLabel);
        bottomRow.Children.Add(optionsBtn);

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(previewContainer);
        stack.Children.Add(bottomRow);

        var normalBg = new SolidColorBrush(new Color(255, 25, 28, 36));
        var hoverBg = new SolidColorBrush(new Color(255, 38, 43, 55));

        var card = new Border
        {
            Background = normalBg,
            BorderBrush = new SolidColorBrush(new Color(255, 52, 58, 68)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Margin = new Thickness(3),
            Child = stack,
        };
        card.PointerEntered += (_, _) => card.Background = hoverBg;
        card.PointerExited += (_, _) => card.Background = normalBg;

        return card;
    }

    private Control CreateNewPresetCard()
    {
        var plusText = new TextBlock
        {
            Text = "+",
            FontSize = 36,
            FontWeight = FontWeight.Light,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var plusContainer = new Border
        {
            Height = PresetPreviewHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = plusText,
        };
        var label = new TextBlock
        {
            Text = L("Preset_NewCard_Placeholder"),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 4, 0, 0),
        };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(plusContainer);
        stack.Children.Add(label);

        // Flyout with name input
        var nameBox = new TextBox
        {
            PlaceholderText = L("Preset_NewCard_NameHint"),
            MaxLength = 40,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var confirmBtn = new Button { Content = "✓", Padding = new Thickness(8, 4) };
        var cancelBtn = new Button { Content = "✗", Padding = new Thickness(8, 4) };
        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 4,
            Margin = new Thickness(0, 4, 0, 0),
        };
        btnRow.Children.Add(confirmBtn);
        btnRow.Children.Add(cancelBtn);
        var flyoutContent = new StackPanel { Spacing = 4, MinWidth = 180, Margin = new Thickness(2) };
        flyoutContent.Children.Add(nameBox);
        flyoutContent.Children.Add(btnRow);
        var flyout = new Flyout { Content = flyoutContent };

        void Confirm()
        {
            var name = nameBox.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(name)) return;
            nameBox.Text = "";
            flyout.Hide();
            _settingsStore.CreateUserPreset(name);
            BuildPresets();
        }
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Confirm();
            else if (e.Key == Key.Escape) { nameBox.Text = ""; flyout.Hide(); }
        };
        confirmBtn.Click += (_, _) => Confirm();
        cancelBtn.Click += (_, _) => { nameBox.Text = ""; flyout.Hide(); };

        var normalBg = new SolidColorBrush(new Color(255, 18, 22, 30));
        var hoverBg = new SolidColorBrush(new Color(255, 30, 35, 46));

        var card = new Border
        {
            Background = normalBg,
            BorderBrush = new SolidColorBrush(new Color(255, 52, 58, 68)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Margin = new Thickness(3),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = stack,
        };
        FlyoutBase.SetAttachedFlyout(card, flyout);
        card.PointerEntered += (_, _) => card.Background = hoverBg;
        card.PointerExited += (_, _) => card.Background = normalBg;
        card.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
            {
                nameBox.Text = "";
                FlyoutBase.ShowAttachedFlyout(card);
            }
        };
        flyout.Opened += (_, _) => nameBox.Focus();

        return card;
    }

    private void InitializeSearchSections()
    {
        _searchSections.Clear();
        _searchSections.Add(new SearchSection(GeneralTab, GeneralCard, ["general", "language", "idioma", "monitor", "monitors", "monitores", "display", "pantalla"]));
        _searchSections.Add(new SearchSection(GeneralTab, PresetsCard, ["preset", "presets", "preestablecido", "preestablecidos", "plantilla", "plantillas", "ajustes"]));
        _searchSections.Add(new SearchSection(AppearanceTab, CenterDotCard, ["center", "dot", "punto", "center dot", "punto central", "shape", "forma", "size", "tamano", "opacity", "opacidad", "color"]));
        _searchSections.Add(new SearchSection(AppearanceTab, DotGridCard, ["grid", "dot grid", "grilla", "puntos", "spacing", "espaciado", "rows", "filas", "columns", "columnas", "radius", "radio", "color"]));
        _searchSections.Add(new SearchSection(AppearanceTab, CrosshairCard, ["crosshair", "mira", "gap", "separacion", "thickness", "grosor", "length", "largo", "color", "opacity"]));
        _searchSections.Add(new SearchSection(MotionTab, MotionDetectionCard, ["motion", "movement", "movimiento", "detection", "deteccion", "capture", "captura", "fps", "smoothing", "suavizado", "dead zone", "zona muerta"]));
        _searchSections.Add(new SearchSection(MotionTab, ScreenCaptureAccessCard, ["capture", "captura", "permission", "permiso", "wayland", "portal", "screen", "pantalla", "access", "acceso", "reconnect", "reconectar"],
            () => _screenCaptureAccess is not null));
        _searchSections.Add(new SearchSection(AimingTab, HideWhileAimingCard, ["aim", "ads", "apuntar", "apuntando", "sights", "mira", "right click", "clic derecho", "mouse", "raton", "hide", "ocultar", "toggle", "alternar", "button", "boton"]));
        _searchSections.Add(new SearchSection(AimingTab, AimInputAccessCard, ["aim", "apuntar", "mouse", "raton", "wayland", "input", "permission", "permiso", "access", "acceso", "monitoring", "monitoreo"],
            () => _aimInput?.ShowsAccessCard == true));
        _searchSections.Add(new SearchSection(DebugTab, DebugToolsCard, ["debug", "preview", "herramientas", "depuracion", "captured", "imagen", "overlay", "overlays", "config", "capture", "captura"]));
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        ApplySearch();
    }

    private void ApplySearch()
    {
        var query = NormalizeSearch(SearchBox.Text);
        var debugUnlocked = _settingsStore.Current.DebugTabUnlocked;
        if (string.IsNullOrEmpty(query))
        {
            foreach (var section in _searchSections)
            {
                section.Card.IsVisible = section.IsAvailable();
                section.Tab.IsVisible = !ReferenceEquals(section.Tab, DebugTab) || debugUnlocked;
            }

            SearchHintText.IsVisible = false;
            return;
        }

        var matchesByTab = new Dictionary<TabItem, int>();
        SearchSection? firstMatch = null;
        var totalMatches = 0;

        foreach (var section in _searchSections)
        {
            var matches = section.IsAvailable() && MatchesSearch(section.Keywords, query);
            section.Card.IsVisible = matches;
            if (!matches)
            {
                continue;
            }

            if (!matchesByTab.TryAdd(section.Tab, 1))
            {
                matchesByTab[section.Tab]++;
            }

            firstMatch ??= section;
            totalMatches++;
        }

        if (firstMatch is null)
        {
            foreach (var section in _searchSections)
            {
                section.Tab.IsVisible = !ReferenceEquals(section.Tab, DebugTab) || debugUnlocked;
            }

            SearchHintText.Text = L("SearchNoResults");
            SearchHintText.IsVisible = true;
            return;
        }

        foreach (var section in _searchSections)
        {
            var tabVisible = matchesByTab.ContainsKey(section.Tab);
            if (ReferenceEquals(section.Tab, DebugTab) && !debugUnlocked)
            {
                tabVisible = false;
            }

            section.Tab.IsVisible = tabVisible;
        }

        SettingsTabs.SelectedItem = firstMatch.Tab;
        SearchHintText.Text = string.Format(L("SearchResultsFormat"), totalMatches);
        SearchHintText.IsVisible = true;
    }

    private static string NormalizeSearch(string? value)
    {
        return value?.Trim().ToLowerInvariant() ?? string.Empty;
    }

    private static bool MatchesSearch(IEnumerable<string> keywords, string query)
    {
        foreach (var keyword in keywords)
        {
            var normalizedKeyword = keyword.ToLowerInvariant();
            if (normalizedKeyword.Contains(query, StringComparison.Ordinal) || query.Contains(normalizedKeyword, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private List<int> GetSelectedMonitorIndices()
    {
        var selected = new List<int>();
        for (var i = 0; i < _monitorCheckBoxes.Count; i++)
        {
            if (_monitorCheckBoxes[i].IsChecked == true)
            {
                selected.Add(i);
            }
        }

        return selected;
    }

    private void UpdateLabels()
    {
        CenterDotSizeLabel.Text = $"{L("Size")}: {CenterDotSize.Value:0}";
        CenterDotOpacityLabel.Text = $"{L("Opacity")}: {CenterDotOpacity.Value:0.00}";

        DotGridPointSizeLabel.Text = $"{L("PointSize")}: {DotGridPointSize.Value:0}";
        DotGridSpacingLabel.Text = $"{L("PointSpacing")}: {DotGridSpacing.Value:0}";
        DotGridRowsLabel.Text = $"{L("Rows")}: {DotGridRows.Value:0}";
        DotGridColumnsLabel.Text = $"{L("Columns")}: {DotGridColumns.Value:0}";
        DotGridRadiusPointsLabel.Text = $"{L("RadiusPoints")}: {DotGridRadiusPoints.Value:0}";
        DotGridOpacityLabel.Text = $"{L("Opacity")}: {DotGridOpacity.Value:0.00}";

        CrosshairHorizontalLengthLabel.Text = $"{L("HorizontalLength")}: {CrosshairHorizontalLength.Value:0}";
        CrosshairVerticalLengthLabel.Text = $"{L("VerticalLength")}: {CrosshairVerticalLength.Value:0}";
        CrosshairGapLabel.Text = $"{L("Gap")}: {CrosshairGap.Value:0}";
        CrosshairThicknessLabel.Text = $"{L("Thickness")}: {CrosshairThickness.Value:0}";
        CrosshairOpacityLabel.Text = $"{L("Opacity")}: {CrosshairOpacity.Value:0.00}";

        MotionRegionSizeLabel.Text = $"{L("MotionRegionSize")}: {MotionRegionSize.Value:0}";
        MotionSmoothingFramesLabel.Text = $"{L("MotionSmoothingFrames")}: {MotionSmoothingFrames.Value:0}";
        MotionCancellationIntensityLabel.Text = $"{L("MotionCancellationIntensity")}: {MotionCancellationIntensity.Value:0.00}";
        MotionCaptureFpsLabel.Text = $"{L("MotionCaptureFps")}: {MotionCaptureFps.Value:0}";
        MotionDeadZonePixelsLabel.Text = $"{L("MotionDeadZonePixels")}: {MotionDeadZonePixels.Value:0.0}";
    }

    private void ApplyLocalization()
    {
        Title = L("WindowTitle");
        HeaderTitle.Text = L("HeaderTitle");
        HeaderSubtitle.Text = L("HeaderSubtitle");
        SearchLabel.Text = L("SearchLabel");
        SearchBox.PlaceholderText = L("SearchWatermark");
        GeneralTabHeader.Text = L("GeneralTab");
        AppearanceTabHeader.Text = L("AppearanceTab");
        MotionTabHeader.Text = L("MotionTab");
        AimingTabHeader.Text = L("AimingTab");
        DebugTabHeader.Text = L("DebugTab");
        GeneralTitle.Text = L("General");
        LanguageLabel.Text = L("Language");
        MonitorsLabel.Text = L("Monitors");
        LanguageSpanishItem.Content = "Español";
        LanguageEnglishItem.Content = "English";

        CenterDotTitle.Text = L("CenterDot");
        EnableCenterDot.Content = L("EnableCenterDot");
        CenterDotShapeLabel.Text = L("Shape");
        CenterDotShapeCircleItem.Content = L("Circle");
        CenterDotShapeSquareItem.Content = L("Square");
        CenterDotColorLabel.Text = L("ColorFormat");

        DotGridTitle.Text = L("DotGrid");
        EnableDotGrid.Content = L("EnableDotGrid");
        DotGridPointShapeLabel.Text = L("PointShape");
        DotGridPointShapeCircleItem.Content = L("Circle");
        DotGridPointShapeSquareItem.Content = L("Square");
        DotGridAreaShapeLabel.Text = L("GridAreaShape");
        DotGridAreaSquareItem.Content = L("Square");
        DotGridAreaCircleItem.Content = L("Circle");
        DotGridColorLabel.Text = L("ColorFormat");

        CrosshairTitle.Text = L("Crosshair");
        EnableCrosshair.Content = L("EnableCrosshair");
        CrosshairColorLabel.Text = L("ColorFormat");

        MotionDetectionTitle.Text = L("MotionDetection");
        MotionDetectionExperimentalLabel.Text = L("Experimental");
        EnableMotionDetection.Content = L("EnableMotionDetection");
        MotionRegionPreview.Content = L("MotionRegionPreview");
        UpdateScreenCaptureAccessCard();

        HideWhileAimingTitle.Text = L("HideWhileAiming");
        HideWhileAimingDescription.Text = L("HideWhileAimingDescription");
        HideWhileAiming.Content = L("EnableHideWhileAiming");
        AimButtonLabel.Text = L("AimButton");
        AimButtonRightItem.Content = L("AimButton_Right");
        AimButtonMiddleItem.Content = L("AimButton_Middle");
        AimButtonBackItem.Content = L("AimButton_Back");
        AimButtonForwardItem.Content = L("AimButton_Forward");
        AimModeLabel.Text = L("AimMode");
        AimModeHoldItem.Content = L("AimMode_Hold");
        AimModeToggleItem.Content = L("AimMode_Toggle");
        UpdateAimCards();

        DebugToolsTitle.Text = L("DebugTools");
        DebugShowMotionCapturePreview.Content = L("DebugShowMotionCapturePreview");
        DebugAllowConfigWindowCapture.Content = L("DebugAllowConfigWindowCapture");
        DebugAllowOverlayCapture.Content = L("DebugAllowOverlayCapture");
        HideDebugTabButton.Content = L("HideDebugTab");

        PresetsTitle.Text = L("Presets");
        foreach (var (label, preset) in _presetLabels)
        {
            label.Text = L(preset.NameKey);
        }

        ApplySearch();

        var resetTooltip = L("Reset");
        ToolTip.SetTip(ResetCenterDotButton, resetTooltip);
        ToolTip.SetTip(ResetDotGridButton, resetTooltip);
        ToolTip.SetTip(ResetCrosshairButton, resetTooltip);
        ToolTip.SetTip(ResetMotionDetectionButton, resetTooltip);

        for (var i = 0; i < _monitorCheckBoxes.Count; i++)
        {
            var bounds = _monitorBounds[i];
            _monitorCheckBoxes[i].Content = $"{L("Monitor")} {i + 1} ({bounds.Width}x{bounds.Height})";
        }
    }

    private string L(string key)
    {
        return (IsSpanish, key) switch
        {
            (true, "WindowTitle") => "Ajustes de Crosshair Overlay",
            (true, "HeaderTitle") => "Ajustes de Overlay",
            (true, "HeaderSubtitle") => "Organiza el overlay por áreas y salta directo a lo que necesitas.",
            (true, "SearchLabel") => "Búsqueda rápida",
            (true, "SearchWatermark") => "Buscar ajustes, por ejemplo: movimiento, color o monitor",
            (true, "GeneralTab") => "General",
            (true, "AppearanceTab") => "Apariencia",
            (true, "MotionTab") => "Movimiento",
            (true, "DebugTab") => "Depuración",
            (true, "General") => "General",
            (true, "Language") => "Idioma",
            (true, "Monitors") => "Monitores",
            (true, "CenterDot") => "Punto central",
            (true, "EnableCenterDot") => "Activar punto central",
            (true, "Shape") => "Forma",
            (true, "Circle") => "Circulo",
            (true, "Square") => "Cuadrado",
            (true, "ColorFormat") => "Color (#RRGGBB o #AARRGGBB)",
            (true, "DotGrid") => "Grilla de puntos",
            (true, "EnableDotGrid") => "Activar grilla de puntos",
            (true, "PointShape") => "Forma del punto",
            (true, "GridAreaShape") => "Forma del area de la grilla",
            (true, "Crosshair") => "Mira",
            (true, "EnableCrosshair") => "Activar mira",
            (true, "Size") => "Tamano",
            (true, "Opacity") => "Opacidad",
            (true, "PointSize") => "Tamano del punto",
            (true, "PointSpacing") => "Espaciado entre puntos",
            (true, "Rows") => "Filas",
            (true, "Columns") => "Columnas",
            (true, "RadiusPoints") => "Puntos de radio",
            (true, "HorizontalLength") => "Largo horizontal",
            (true, "VerticalLength") => "Largo vertical",
            (true, "Gap") => "Separacion",
            (true, "Thickness") => "Grosor",
            (true, "Monitor") => "Monitor",
            (true, "MotionDetection") => "Detección de movimiento",
            (true, "Experimental") => "(Experimental)",
            (true, "EnableMotionDetection") => "Activar detección de movimiento",
            (true, "MotionRegionPreview") => "Mostrar región de captura",
            (true, "MotionRegionSize") => "Tamaño de región de captura",
            (true, "MotionSmoothingFrames") => "Suavizado de frames",
            (true, "MotionCancellationIntensity") => "Intensidad de cancelación",
            (true, "MotionCaptureFps") => "FPS de captura",
            (true, "MotionDeadZonePixels") => "Zona muerta (px)",
            (true, "ScreenCaptureAccess") => "Acceso a la captura de pantalla",
            (true, "ScreenCaptureAccessDescription") =>
                "En Wayland el compositor decide qué puede grabar cada aplicación. La detección de movimiento pide permiso al activarse; si lo rechazás o la sesión se corta, volvé a pedirlo desde acá.",
            (true, "ScreenCaptureInactive") => "Sin sesión: activá la detección de movimiento para pedir permiso.",
            (true, "ScreenCaptureRequesting") => "Esperando que aceptes el permiso de compartir pantalla…",
            (true, "ScreenCaptureActive") => "Conectado: llegando cuadros del compositor.",
            (true, "ScreenCaptureDenied") => "Permiso rechazado. La detección de movimiento no puede funcionar sin él.",
            (true, "ScreenCaptureFailed") => "La captura falló",
            (true, "ScreenCaptureGrant") => "Dar acceso",
            (true, "ScreenCaptureReconnect") => "Reconectar",
            (true, "AimingTab") => "Apuntar",
            (true, "HideWhileAiming") => "Ocultar al apuntar",
            (true, "HideWhileAimingDescription") => "Oculta el overlay mientras apuntás con la mira del juego, para que no la tape.",
            (true, "EnableHideWhileAiming") => "Ocultar el overlay al apuntar",
            (true, "AimButton") => "Botón",
            (true, "AimButton_Right") => "Clic derecho",
            (true, "AimButton_Middle") => "Clic de la rueda",
            (true, "AimButton_Back") => "Botón lateral atrás",
            (true, "AimButton_Forward") => "Botón lateral adelante",
            (true, "AimButtonInline_Right") => "clic derecho",
            (true, "AimButtonInline_Middle") => "clic de la rueda",
            (true, "AimButtonInline_Back") => "el botón lateral atrás",
            (true, "AimButtonInline_Forward") => "el botón lateral adelante",
            (true, "AimMode") => "Modo",
            (true, "AimMode_Hold") => "Mientras lo mantengo apretado",
            (true, "AimMode_Toggle") => "Alternar con cada clic",
            (true, "AimTestTitle") => "Probalo: hacé {0} en cualquier lado",
            (true, "AimTestWaiting") => "Todavía no se detectó.",
            (true, "AimTestPressed") => "Detectado: botón apretado.",
            (true, "AimTestPressedHiding") => "Detectado: el overlay se oculta mientras lo mantengas.",
            (true, "AimTestDetected") => "Funciona ✓",
            (true, "AimTestUnavailable") => "No disponible.",
            (true, "AimAccessTitle") => "Acceso al mouse",
            (true, "AimAccessXWayland") => "Funciona con juegos que corren por XWayland",
            (true, "AimAccessXWaylandDescription") =>
                "La mayoría de los juegos de Steam/Proton corren por XWayland y funcionan sin hacer nada. Con juegos nativos de Wayland no se detecta el botón: para esos, la app necesita leer el mouse directamente, y eso requiere un permiso extra.",
            (true, "AimAccessRelogin") => "Falta cerrar sesión",
            (true, "AimAccessReloginDescription") =>
                "Ya estás en el grupo input, pero el cambio se aplica a sesiones nuevas. Cerrá sesión y volvé a entrar.",
            (true, "AimAccessFullDirect") => "Funciona con todos los juegos",
            (true, "AimAccessFullDirectDescription") =>
                "La app lee el mouse directamente del sistema. El juego sigue recibiendo todos los clics.",
            (true, "AimAccessMacPermission") => "macOS puede pedir el permiso de Monitoreo de entrada",
            (true, "AimAccessMacPermissionDescription") =>
                "Si la prueba de arriba ya detecta el botón, no hace falta nada más. Si no, habilitá Crosshair Overlay en Ajustes del Sistema → Privacidad y seguridad → Monitoreo de entrada.",
            (true, "AimAccessMacGranted") => "Permiso concedido",
            (true, "AimAccessMacGrantedDescription") => "macOS le permite a la app leer el mouse mientras jugás.",
            (true, "AimAccessUnavailable") => "No se puede leer el mouse",
            (true, "AimAccessUnavailableDescription") => "Este sistema no le deja a la app ver los botones del mouse.",
            (true, "AimEnableAllGames") => "Habilitar para todos los juegos",
            (true, "AimHideSteps") => "Ocultar pasos",
            (true, "AimOpenSystemSettings") => "Abrir Ajustes del Sistema",
            (true, "AimCheckAgain") => "Volver a comprobar",
            (true, "AimSetupStep1") => "1. Ejecutá este comando en una terminal:",
            (true, "AimSetupStep2") => "2. Cerrá sesión y volvé a entrar.",
            (true, "AimSetupNote") =>
                "Esto suma tu usuario al grupo input, que da acceso de lectura al teclado y al mouse a las aplicaciones que corrés. La app solo mira los botones del mouse y nunca bloquea los clics.",
            (true, "Copy") => "Copiar",
            (true, "Copied") => "Copiado ✓",
            (true, "DebugTools") => "Herramientas de depuración",
            (true, "DebugShowMotionCapturePreview") => "Mostrar preview de la imagen capturada",
            (true, "DebugAllowConfigWindowCapture") => "Permitir capturar la ventana de configuración",
            (true, "DebugAllowOverlayCapture") => "Permitir capturar los overlays",
            (true, "HideDebugTab") => "Ocultar tab de depuración",
            (true, "Presets") => "Preestablecidos",
            (true, "Preset_default-crosshair") => "Mira",
            (true, "Preset_default-dotgrid") => "Grilla de puntos",
            (true, "Preset_default-centerdot") => "Punto central",
            (true, "Preset_grid-sniper") => "Francotirador",
            (true, "Preset_Action_Overwrite") => "Actualizar con config actual",
            (true, "Preset_Action_Rename") => "Renombrar",
            (true, "Preset_Action_Delete") => "Eliminar",
            (true, "Preset_Delete_Confirm") => "¿Eliminar este preset?",
            (true, "Preset_NewCard_Placeholder") => "Nuevo preset",
            (true, "Preset_NewCard_NameHint") => "Nombre del preset",
            (true, "SearchNoResults") => "No se encontraron ajustes con esa búsqueda",
            (true, "SearchResultsFormat") => "{0} secciones coinciden",
            (true, "Reset") => "Reiniciar",

            (false, "WindowTitle") => "Crosshair Overlay Settings",
            (false, "HeaderTitle") => "Overlay Settings",
            (false, "HeaderSubtitle") => "Organize the overlay by area and jump directly to what you need.",
            (false, "SearchLabel") => "Quick search",
            (false, "SearchWatermark") => "Search settings, for example: motion, color or monitor",
            (false, "GeneralTab") => "General",
            (false, "AppearanceTab") => "Appearance",
            (false, "MotionTab") => "Motion",
            (false, "DebugTab") => "Debug",
            (false, "General") => "General",
            (false, "Language") => "Language",
            (false, "Monitors") => "Monitors",
            (false, "CenterDot") => "Center Dot",
            (false, "EnableCenterDot") => "Enable center dot",
            (false, "Shape") => "Shape",
            (false, "Circle") => "Circle",
            (false, "Square") => "Square",
            (false, "ColorFormat") => "Color (#RRGGBB or #AARRGGBB)",
            (false, "DotGrid") => "Dot Grid",
            (false, "EnableDotGrid") => "Enable dot grid",
            (false, "PointShape") => "Point shape",
            (false, "GridAreaShape") => "Grid area shape",
            (false, "Crosshair") => "Crosshair",
            (false, "EnableCrosshair") => "Enable crosshair",
            (false, "Size") => "Size",
            (false, "Opacity") => "Opacity",
            (false, "PointSize") => "Point size",
            (false, "PointSpacing") => "Point spacing",
            (false, "Rows") => "Rows",
            (false, "Columns") => "Columns",
            (false, "RadiusPoints") => "Radius points",
            (false, "HorizontalLength") => "Horizontal length",
            (false, "VerticalLength") => "Vertical length",
            (false, "Gap") => "Gap",
            (false, "Thickness") => "Thickness",
            (false, "Monitor") => "Monitor",
            (false, "MotionDetection") => "Motion Detection",
            (false, "Experimental") => "(Experimental)",
            (false, "EnableMotionDetection") => "Enable motion detection",
            (false, "MotionRegionPreview") => "Show capture region",
            (false, "MotionRegionSize") => "Capture region size",
            (false, "MotionSmoothingFrames") => "Frame smoothing",
            (false, "MotionCancellationIntensity") => "Cancellation intensity",
            (false, "MotionCaptureFps") => "Capture FPS",
            (false, "MotionDeadZonePixels") => "Dead zone (px)",
            (false, "ScreenCaptureAccess") => "Screen capture access",
            (false, "ScreenCaptureAccessDescription") =>
                "On Wayland the compositor decides what each application may record. Motion detection asks for permission when you enable it; if you decline or the session drops, ask again from here.",
            (false, "ScreenCaptureInactive") => "No session: enable motion detection to ask for permission.",
            (false, "ScreenCaptureRequesting") => "Waiting for you to approve the screen sharing prompt…",
            (false, "ScreenCaptureActive") => "Connected: frames are arriving from the compositor.",
            (false, "ScreenCaptureDenied") => "Permission denied. Motion detection cannot work without it.",
            (false, "ScreenCaptureFailed") => "Capture failed",
            (false, "ScreenCaptureGrant") => "Grant access",
            (false, "ScreenCaptureReconnect") => "Reconnect",
            (false, "AimingTab") => "Aiming",
            (false, "HideWhileAiming") => "Hide while aiming",
            (false, "HideWhileAimingDescription") => "Hides the overlay while you aim down the game's sights, so it doesn't cover them.",
            (false, "EnableHideWhileAiming") => "Hide the overlay while aiming",
            (false, "AimButton") => "Button",
            (false, "AimButton_Right") => "Right click",
            (false, "AimButton_Middle") => "Middle click",
            (false, "AimButton_Back") => "Back side button",
            (false, "AimButton_Forward") => "Forward side button",
            (false, "AimButtonInline_Right") => "right click",
            (false, "AimButtonInline_Middle") => "middle click",
            (false, "AimButtonInline_Back") => "the back side button",
            (false, "AimButtonInline_Forward") => "the forward side button",
            (false, "AimMode") => "Mode",
            (false, "AimMode_Hold") => "While held",
            (false, "AimMode_Toggle") => "Toggle on each press",
            (false, "AimTestTitle") => "Try it: press {0} anywhere",
            (false, "AimTestWaiting") => "Not detected yet.",
            (false, "AimTestPressed") => "Detected: button is down.",
            (false, "AimTestPressedHiding") => "Detected: the overlay hides while you hold it.",
            (false, "AimTestDetected") => "Works ✓",
            (false, "AimTestUnavailable") => "Not available.",
            (false, "AimAccessTitle") => "Mouse access",
            (false, "AimAccessXWayland") => "Works with games running through XWayland",
            (false, "AimAccessXWaylandDescription") =>
                "Most Steam/Proton games run through XWayland and work with nothing to set up. Native Wayland games don't report the button: for those the app has to read the mouse directly, which takes an extra permission.",
            (false, "AimAccessRelogin") => "Log out to finish",
            (false, "AimAccessReloginDescription") =>
                "You're already in the input group, but the change only applies to new sessions. Log out and back in.",
            (false, "AimAccessFullDirect") => "Works with every game",
            (false, "AimAccessFullDirectDescription") =>
                "The app reads the mouse directly from the system. Your game still receives every click.",
            (false, "AimAccessMacPermission") => "macOS may ask for the Input Monitoring permission",
            (false, "AimAccessMacPermissionDescription") =>
                "If the test above already detects the button, nothing else is needed. Otherwise, allow Crosshair Overlay in System Settings → Privacy & Security → Input Monitoring.",
            (false, "AimAccessMacGranted") => "Permission granted",
            (false, "AimAccessMacGrantedDescription") => "macOS lets the app read the mouse while you play.",
            (false, "AimAccessUnavailable") => "The mouse can't be read",
            (false, "AimAccessUnavailableDescription") => "This system doesn't let the app see the mouse buttons.",
            (false, "AimEnableAllGames") => "Enable for every game",
            (false, "AimHideSteps") => "Hide steps",
            (false, "AimOpenSystemSettings") => "Open System Settings",
            (false, "AimCheckAgain") => "Check again",
            (false, "AimSetupStep1") => "1. Run this command in a terminal:",
            (false, "AimSetupStep2") => "2. Log out and back in.",
            (false, "AimSetupNote") =>
                "This adds your user to the input group, which gives the apps you run read access to the keyboard and mouse. This app only looks at the mouse buttons and never blocks clicks.",
            (false, "Copy") => "Copy",
            (false, "Copied") => "Copied ✓",
            (false, "DebugTools") => "Debug Tools",
            (false, "DebugShowMotionCapturePreview") => "Show captured motion image preview",
            (false, "DebugAllowConfigWindowCapture") => "Allow capturing the config window",
            (false, "DebugAllowOverlayCapture") => "Allow capturing overlays",
            (false, "HideDebugTab") => "Hide Debug tab",
            (false, "Presets") => "Presets",
            (false, "Preset_default-crosshair") => "Crosshair",
            (false, "Preset_default-dotgrid") => "Dot Grid",
            (false, "Preset_default-centerdot") => "Center Dot",
            (false, "Preset_grid-sniper") => "Grid Sniper",
            (false, "Preset_Action_Overwrite") => "Update with current config",
            (false, "Preset_Action_Rename") => "Rename",
            (false, "Preset_Action_Delete") => "Delete",
            (false, "Preset_Delete_Confirm") => "Delete this preset?",
            (false, "Preset_NewCard_Placeholder") => "New preset",
            (false, "Preset_NewCard_NameHint") => "Preset name",
            (false, "SearchNoResults") => "No settings matched that search",
            (false, "SearchResultsFormat") => "{0} matching sections",
            (false, "Reset") => "Reset",

            _ => key
        };
    }

    private bool IsSpanish => Language.SelectedIndex == 0;

    private void UpdateDotGridAreaEditors()
    {
        var isSquare = DotGridAreaShape.SelectedIndex <= 0;
        DotGridSquarePanel.IsVisible = isSquare;
        DotGridCirclePanel.IsVisible = !isSquare;
    }

    private static int ToShapeIndex(string? shape)
    {
        return string.Equals(shape, "Square", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static string FromShapeIndex(int index)
    {
        return index == 1 ? "Square" : "Circle";
    }

    private static int ToAreaShapeIndex(string? shape)
    {
        return string.Equals(shape, "Circle", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static string FromAreaShapeIndex(int index)
    {
        return index == 1 ? "Circle" : "Square";
    }

    private void OnResetCenterDot(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _settingsStore.Update(s =>
        {
            var d = new OverlaySettings();
            s.CenterDotSize = d.CenterDotSize;
            s.CenterDotShape = d.CenterDotShape;
            s.CenterDotColor = d.CenterDotColor;
            s.CenterDotOpacity = d.CenterDotOpacity;
        });
    }

    private void OnResetDotGrid(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _settingsStore.Update(s =>
        {
            var d = new OverlaySettings();
            s.DotGridPointSize = d.DotGridPointSize;
            s.DotGridPointShape = d.DotGridPointShape;
            s.DotGridAreaShape = d.DotGridAreaShape;
            s.DotGridColor = d.DotGridColor;
            s.DotGridRows = d.DotGridRows;
            s.DotGridColumns = d.DotGridColumns;
            s.DotGridRadiusPoints = d.DotGridRadiusPoints;
            s.DotGridSpacing = d.DotGridSpacing;
            s.DotGridOpacity = d.DotGridOpacity;
        });
    }

    private void OnResetCrosshair(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _settingsStore.Update(s =>
        {
            var d = new OverlaySettings();
            s.CrosshairColor = d.CrosshairColor;
            s.CrosshairOpacity = d.CrosshairOpacity;
            s.CrosshairHorizontalLength = d.CrosshairHorizontalLength;
            s.CrosshairVerticalLength = d.CrosshairVerticalLength;
            s.CrosshairGap = d.CrosshairGap;
            s.CrosshairThickness = d.CrosshairThickness;
        });
    }

    private void OnResetMotionDetection(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _settingsStore.Update(s =>
        {
            var d = new OverlaySettings();
            s.MotionRegionSize = d.MotionRegionSize;
            s.MotionRegionPreview = d.MotionRegionPreview;
            s.MotionSmoothingFrames = d.MotionSmoothingFrames;
            s.MotionCancellationIntensity = d.MotionCancellationIntensity;
            s.MotionCaptureFps = d.MotionCaptureFps;
            s.MotionDeadZonePixels = d.MotionDeadZonePixels;
        });
    }

    /// <param name="Availability">
    /// For cards that only apply to some systems: the search must never show them where they don't.
    /// </param>
    private sealed record SearchSection(TabItem Tab, Control Card, string[] Keywords, Func<bool>? Availability = null)
    {
        public bool IsAvailable() => Availability?.Invoke() ?? true;
    }
}
