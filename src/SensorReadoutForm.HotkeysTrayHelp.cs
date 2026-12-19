using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public sealed partial class SensorReadoutForm : Form
{
    private const int WinFormsTrayTooltipTextLimit = 63;
    private const int ExtendedTrayTooltipTextLimit = 127;
    private const int MaxGlobalHotKeyProfiles = 100;
    private const int ImportedHotKeyProbeId = 2004;

    private void RegisterGlobalHotKeys()
    {
        UnregisterGlobalHotKeys();
        registeredSpokenHotKeys.Clear();
        registeredFanProfileHotKeys.Clear();
        LogMessage("Debug", "Registering global hotkeys. Show/hide=" + (settings.ShowHideHotKey ?? "") + ", speak tray=" + (settings.SpeakTrayHotKey ?? "") + ", spoken profiles=" + ((settings.SpokenHotKeys == null) ? 0 : settings.SpokenHotKeys.Count) + ", fan profiles=" + ((settings.FanProfiles == null) ? 0 : settings.FanProfiles.Count) + ".");
        RegisterGlobalHotKey(settings.ShowHideHotKey, ShowHideHotKeyId, "show/hide");
        RegisterGlobalHotKey(settings.SpeakTrayHotKey, SpeakTrayHotKeyId, "speak tray status");
        var profiles = settings.SpokenHotKeys ?? new List<SpokenHotKeySetting>();
        for (var i = 0; i < profiles.Count && i < MaxGlobalHotKeyProfiles; i++)
        {
            var profile = profiles[i];
            if (profile == null || string.IsNullOrWhiteSpace(profile.HotKey))
            {
                continue;
            }

            var id = SpokenHotKeyBaseId + i;
            if (RegisterGlobalHotKey(profile.HotKey, id, "spoken hotkey " + (string.IsNullOrWhiteSpace(profile.Name) ? (i + 1).ToString(CultureInfo.InvariantCulture) : profile.Name)))
            {
                registeredSpokenHotKeys[id] = profile;
            }
        }

        var fanProfiles = settings.FanProfiles ?? new List<FanProfileSetting>();
        for (var i = 0; i < fanProfiles.Count && i < MaxGlobalHotKeyProfiles; i++)
        {
            var profile = fanProfiles[i];
            if (profile == null || string.IsNullOrWhiteSpace(profile.HotKey))
            {
                continue;
            }

            var id = FanProfileHotKeyBaseId + i;
            if (RegisterGlobalHotKey(profile.HotKey, id, "fan profile " + (string.IsNullOrWhiteSpace(profile.Name) ? (i + 1).ToString(CultureInfo.InvariantCulture) : profile.Name)))
            {
                registeredFanProfileHotKeys[id] = profile;
            }
        }
        diskActivityHotKeyRegistered = RegisterGlobalHotKey(settings.DiskActivityHotKey, DiskActivityHotKeyId, "disk activity sounds");
    }

    private bool RegisterGlobalHotKey(string hotKeyText, int id, string description)
    {
        var hotKey = ParseHotKey(hotKeyText);
        if (hotKey == null || !hotKey.IsValid)
        {
            if (!string.IsNullOrWhiteSpace(hotKeyText))
            {
                LogError("Invalid " + description + " hotkey setting: " + hotKeyText + ".");
            }
            return false;
        }

        var hotKeyHandle = hotKeyWindow == null ? Handle : hotKeyWindow.Handle;
        if (!NativeMethods.RegisterHotKey(hotKeyHandle, id, GlobalHotKeyRegistrationModifiers(hotKey.Modifiers), (uint)hotKey.Key))
        {
            var error = Marshal.GetLastWin32Error();
            var message = "Could not register " + description + " hotkey " + NormalizeHotKeyText(hotKeyText) + ". Windows error " + error + ". It may already be in use.";
            statusLabel.Text = message;
            LogError(message);
            return false;
        }

        LogMessage("Normal", "Registered " + description + " hotkey " + NormalizeHotKeyText(hotKeyText) + ".");
        return true;
    }

    private static uint GlobalHotKeyRegistrationModifiers(uint modifiers)
    {
        return modifiers | NativeMethods.ModNoRepeat;
    }

    private static bool CanRegisterImportedHotKey(string text)
    {
        var hotKey = ParseHotKey(text);
        // A null window registers against this thread, not the application's hotkey window.
        if (hotKey == null || !hotKey.IsValid ||
            !NativeMethods.RegisterHotKey(IntPtr.Zero, ImportedHotKeyProbeId, GlobalHotKeyRegistrationModifiers(hotKey.Modifiers), (uint)hotKey.Key))
        {
            return false;
        }

        NativeMethods.UnregisterHotKey(IntPtr.Zero, ImportedHotKeyProbeId);
        return true;
    }

    private void UnregisterGlobalHotKeys()
    {
        var hotKeyHandle = hotKeyWindow == null ? (IsHandleCreated ? Handle : IntPtr.Zero) : hotKeyWindow.Handle;
        if (hotKeyHandle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.UnregisterHotKey(hotKeyHandle, ShowHideHotKeyId);
        NativeMethods.UnregisterHotKey(hotKeyHandle, SpeakTrayHotKeyId);
        NativeMethods.UnregisterHotKey(hotKeyHandle, DiskActivityHotKeyId);
        diskActivityHotKeyRegistered = false;
        for (var id = SpokenHotKeyBaseId; id < SpokenHotKeyBaseId + MaxGlobalHotKeyProfiles; id++)
        {
            NativeMethods.UnregisterHotKey(hotKeyHandle, id);
        }
        for (var id = FanProfileHotKeyBaseId; id < FanProfileHotKeyBaseId + MaxGlobalHotKeyProfiles; id++)
        {
            NativeMethods.UnregisterHotKey(hotKeyHandle, id);
        }
        registeredSpokenHotKeys.Clear();
        registeredFanProfileHotKeys.Clear();
    }

    public bool HandleHotKeyMessage(ref Message m)
    {
        if (m.Msg == WmHotKey)
        {
            var id = m.WParam.ToInt32();
            if (id == DiskActivityHotKeyId)
            {
                ToggleDiskActivityAudio();
                return true;
            }
            if (id == ShowHideHotKeyId)
            {
                LogMessage("Debug", "Show/hide hotkey pressed.");
                ToggleShowHide();
                return true;
            }

            if (id == SpeakTrayHotKeyId)
            {
                LogMessage("Debug", "Speak tray status hotkey pressed.");
                HandleTraySpeechHotKey(id);
                return true;
            }

            SpokenHotKeySetting profile;
            if (registeredSpokenHotKeys.TryGetValue(id, out profile))
            {
                LogMessage("Debug", "Spoken hotkey pressed: " + (profile == null ? "" : profile.Name));
                HandleSpokenHotKey(id, profile);
                return true;
            }

            FanProfileSetting fanProfile;
            if (registeredFanProfileHotKeys.TryGetValue(id, out fanProfile))
            {
                LogMessage("Debug", "Fan profile hotkey pressed: " + (fanProfile == null ? "" : fanProfile.Name));
                if (IsExternalDataView)
                {
                    var message = remoteViewMode
                        ? T("speech.fanProfilesUnavailableInRemote", "Fan profile hotkeys are unavailable while viewing another computer. Return to this computer first.")
                        : T("speech.fanProfilesUnavailableInReport", "Fan profile hotkeys are unavailable while viewing a static report. Return to live readings first.");
                    SpeakTextWithScreenReader(message, "fan profile hotkey");
                    statusLabel.Text = message;
                    return true;
                }

                ApplyFanProfile(fanProfile, true);
                return true;
            }
        }

        return false;
    }

    protected override void WndProc(ref Message m)
    {
        if (HandleHotKeyMessage(ref m))
        {
            return;
        }

        CheckDiskActivityDeviceChange(m);
        CheckSensorChangeNotification(m);
        base.WndProc(ref m);
    }

    private void ToggleShowHide()
    {
        var blockMessage = ShowHideBlockedMessage();
        if (!string.IsNullOrWhiteSpace(blockMessage))
        {
            if (IsMinimizedOrHidden())
            {
                RestoreFromTray();
            }

            statusLabel.Text = blockMessage;
            SpeakTextWithScreenReader(blockMessage, "show/hide hotkey");
            return;
        }

        if (Visible && WindowState != FormWindowState.Minimized && ShowInTaskbar)
        {
            LogMessage("Normal", "Hiding Sensor Readout from global hotkey.");
            CaptureReadingExpansionBeforeHide();
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
            if (settings.TrayStatusEnabled)
            {
                trayIcon.Visible = true;
            }
            Hide();
            return;
        }

        LogMessage("Normal", "Showing Sensor Readout from global hotkey.");
        RestoreFromTray();
    }

    private string ShowHideBlockedMessage()
    {
        if (openPreferencesDialog != null && !openPreferencesDialog.IsDisposed)
        {
            return T("speech.showHideBlockedPreferences", "Preferences is open. Close Preferences before hiding Sensor Readout.");
        }

        if (diagnosticsRunning)
        {
            return T("speech.showHideBlockedDiagnostics", "Diagnostics or support report generation is running. Please wait before hiding Sensor Readout.");
        }

        if (communityStatsDialogActive)
        {
            return T("speech.showHideBlockedCommunityStats", "Community stats is preparing or waiting for review. Please finish or close it before hiding Sensor Readout.");
        }

        if (OwnedForms.Any(form => form != null && !form.IsDisposed && form.Visible))
        {
            return T("speech.showHideBlockedDialog", "A Sensor Readout dialog is open. Close the dialog before hiding Sensor Readout.");
        }

        return "";
    }

    private void SpeakTrayStatus()
    {
        SpeakHotKeyTextWithScreenReader(BuildCurrentSpeechStatusText(), "tray status");
    }

    private void SpeakSpokenHotKey(SpokenHotKeySetting profile)
    {
        var rows = GetSpokenHotKeyRows(profile);
        var skipUnavailable = profile != null && profile.SkipUnavailableReadings;
        var text = BuildSpeechStatusText(rows, skipUnavailable);
        var description = profile == null || string.IsNullOrWhiteSpace(profile.Name) ? "spoken hotkey" : profile.Name.Trim();
        SpeakHotKeyTextWithScreenReader(text, description);
    }

    private void BuildHotkeysMenu()
    {
        if (hotkeysMenu == null)
        {
            return;
        }

        ClearMenuItems(hotkeysMenu.DropDownItems);
        hotkeysMenu.DropDownItems.Add(CreateConfiguredHotKeyMenuItem(
            T("ui.Speak tray status now", "&Speak tray status now"),
            settings.SpeakTrayHotKey,
            delegate { SpeakTrayStatus(); }));
        hotkeysMenu.DropDownItems.Add(CreateConfiguredHotKeyMenuItem(
            T("ui.Show or hide Sensor Readout", "Show or &hide Sensor Readout"),
            settings.ShowHideHotKey,
            delegate { ToggleShowHide(); }));

        hotkeysMenu.DropDownItems.Add(new ToolStripSeparator());
        hotkeysSpokenHotKeyMenuItem = CreateShortcutMenuItem("Add/remove current reading from hotkey or &tray...", Keys.Control | Keys.Shift | Keys.H, delegate { ShowSpokenHotKeyAssignmentDialog(); });
        ApplyLanguageToToolStripItem(hotkeysSpokenHotKeyMenuItem);
        if (readingTree == null)
        {
            hotkeysSpokenHotKeyMenuItem.Visible = false;
        }
        else
        {
            UpdateSelectedTreeCommandVisibility();
        }
        hotkeysMenu.DropDownItems.Add(hotkeysSpokenHotKeyMenuItem);

        var spokenProfiles = (settings.SpokenHotKeys ?? new List<SpokenHotKeySetting>())
            .Where(p => p != null)
            .ToList();
        if (spokenProfiles.Count > 0)
        {
            hotkeysMenu.DropDownItems.Add(new ToolStripSeparator());
            var spokenMenu = new ToolStripMenuItem(T("ui.Spoken hotkeys", "&Spoken hotkeys"));
            foreach (var profile in spokenProfiles)
            {
                var profileForHandler = profile;
                var item = CreateConfiguredHotKeyMenuItem(
                    SpokenHotKeyMenuText(profileForHandler),
                    profileForHandler.HotKey,
                    delegate { SpeakSpokenHotKey(profileForHandler); });
                item.Tag = profile;
                spokenMenu.DropDownItems.Add(item);
            }
            hotkeysMenu.DropDownItems.Add(spokenMenu);
        }

        var fanProfiles = (settings.FanProfiles ?? new List<FanProfileSetting>())
            .Where(p => p != null)
            .ToList();
        if (fanProfiles.Count > 0)
        {
            hotkeysMenu.DropDownItems.Add(new ToolStripSeparator());
            var fanMenu = new ToolStripMenuItem(T("ui.Fan profile hotkeys", "&Fan profile hotkeys"));
            foreach (var profile in fanProfiles)
            {
                var profileForHandler = profile;
                var item = CreateConfiguredHotKeyMenuItem(
                    FanProfileHotKeyMenuText(profileForHandler),
                    profileForHandler.HotKey,
                    delegate { ApplyFanProfile(profileForHandler, true); });
                item.Tag = profile;
                fanMenu.DropDownItems.Add(item);
            }
            hotkeysMenu.DropDownItems.Add(fanMenu);
        }
        UiMnemonics.ForMenu(hotkeysMenu.DropDownItems);
    }

    private ToolStripMenuItem CreateConfiguredHotKeyMenuItem(string text, string hotKeyText, EventHandler handler)
    {
        var display = NormalizeHotKeyText(hotKeyText);
        if (string.IsNullOrWhiteSpace(display))
        {
            display = T("ui.Not assigned", "Not assigned");
        }

        return new ToolStripMenuItem(WithShortcutText(text, display), null, handler)
        {
            ShortcutKeyDisplayString = display,
            ShowShortcutKeys = false
        };
    }

    private string SpokenHotKeyMenuText(SpokenHotKeySetting profile)
    {
        var name = profile == null || string.IsNullOrWhiteSpace(profile.Name)
            ? T("ui.Spoken hotkey", "Spoken hotkey")
            : profile.Name.Trim();
        var rows = GetSpokenHotKeyRows(profile);
        var summary = rows.Count == 0
            ? T("ui.No readings", "No readings")
            : string.Join("; ", rows.Take(3).Select(TrayChoiceLabel).ToArray());
        if (rows.Count > 3)
        {
            summary += "; " + string.Format(T("ui.plus more readings", "plus {0} more"), rows.Count - 3);
        }

        return name + ": " + summary;
    }

    private string FanProfileHotKeyMenuText(FanProfileSetting profile)
    {
        var name = profile == null || string.IsNullOrWhiteSpace(profile.Name)
            ? T("ui.Fan profile", "Fan profile")
            : profile.Name.Trim();
        var count = profile == null || profile.Actions == null ? 0 : profile.Actions.Count;
        return name + ": " + count + " " + T(count == 1 ? "ui.fan action" : "ui.fan actions", count == 1 ? "fan action" : "fan actions");
    }

    private void HandleTraySpeechHotKey(int id)
    {
        var stopwatch = Stopwatch.StartNew();
        var text = BuildCurrentSpeechStatusText();
        LogMessage("Debug", "Tray hotkey built speech text in " + stopwatch.ElapsedMilliseconds + " ms.");
        if (ShouldCopyFromDoublePress(id))
        {
            CopyHotKeyTextToClipboard(text, "tray status");
            LogMessage("Debug", "Tray hotkey copied in " + stopwatch.ElapsedMilliseconds + " ms.");
            return;
        }

        SpeakHotKeyTextWithScreenReader(text, "tray status");
        LogMessage("Debug", "Tray hotkey completed in " + stopwatch.ElapsedMilliseconds + " ms.");
    }

    private void HandleSpokenHotKey(int id, SpokenHotKeySetting profile)
    {
        var stopwatch = Stopwatch.StartNew();
        var rows = GetSpokenHotKeyRows(profile);
        var rowResolveMs = stopwatch.ElapsedMilliseconds;
        var skipUnavailable = profile != null && profile.SkipUnavailableReadings;
        var text = BuildSpeechStatusText(rows, skipUnavailable);
        var description = profile == null || string.IsNullOrWhiteSpace(profile.Name) ? "spoken hotkey" : profile.Name.Trim();
        LogMessage("Debug", "Spoken hotkey " + description + " resolved " + rows.Count + " row(s) and built text in " + rowResolveMs + " ms.");
        if (ShouldCopyFromDoublePress(id))
        {
            CopyHotKeyTextToClipboard(text, description);
            LogMessage("Debug", "Spoken hotkey " + description + " copied in " + stopwatch.ElapsedMilliseconds + " ms.");
            return;
        }

        SpeakHotKeyTextWithScreenReader(text, description);
        LogMessage("Debug", "Spoken hotkey " + description + " completed in " + stopwatch.ElapsedMilliseconds + " ms.");
    }

    private bool ShouldCopyFromDoublePress(int id)
    {
        var timeout = EffectiveHotKeyCopyDoublePressMs();
        if (timeout <= 0)
        {
            lastSpeechHotKeyId = id;
            lastSpeechHotKeyPressedUtc = DateTime.UtcNow;
            return false;
        }

        var now = DateTime.UtcNow;
        var isDoublePress = id == lastSpeechHotKeyId && (now - lastSpeechHotKeyPressedUtc).TotalMilliseconds <= timeout;
        lastSpeechHotKeyId = id;
        lastSpeechHotKeyPressedUtc = now;
        return isDoublePress;
    }

    private int EffectiveHotKeyCopyDoublePressMs()
    {
        if (settings.HotKeyCopyDoublePressMs < 0)
        {
            return SystemInformation.DoubleClickTime;
        }

        return NormalizeHotKeyCopyDoublePressMs(settings.HotKeyCopyDoublePressMs);
    }

    private void CopyHotKeyTextToClipboard(string text, string description)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            statusLabel.Text = string.Format(T("status.Nothing to copy for.", "Nothing to copy for {0}."), description);
            System.Media.SystemSounds.Beep.Play();
            return;
        }

        try
        {
            Clipboard.SetText(text);
            statusLabel.Text = string.Format(T("status.Copied to clipboard.", "Copied {0} to clipboard."), description);
            LogMessage("Normal", "Copied " + description + " to clipboard: " + text);
            AnnounceCopiedToClipboard();
        }
        catch (Exception ex)
        {
            statusLabel.Text = string.Format(T("status.Could not copy to clipboard.", "Could not copy {0} to clipboard."), description);
            LogError("Could not copy " + description + " to clipboard: " + ex.Message);
            System.Media.SystemSounds.Beep.Play();
        }
    }

    private void AnnounceCopiedToClipboard()
    {
        string error;
        var message = T("message.copiedToClipboard", "Copied to Clipboard.");
        if (ScreenReaderOutput.TrySpeakForActiveScreenReader(message, out error))
        {
            LogMessage("Debug", "Announced clipboard copy with screen reader.");
        }
        else
        {
            LogMessage("Debug", "Clipboard copy announcement was not spoken. " + error);
        }
    }

    private void SpeakTextWithScreenReader(string text, string description)
    {
        SpeakTextWithScreenReader(text, description, false, false);
    }

    private void SpeakHotKeyTextWithScreenReader(string text, string description)
    {
        SpeakTextWithScreenReader(text, description, false, true);
    }

    private void SpeakTextWithScreenReaderPolite(string text, string description)
    {
        SpeakTextWithScreenReader(text, description, true, false);
    }

    private void SpeakTextWithScreenReader(string text, string description, bool polite, bool showVisualFallback)
    {
        string error;
        var visualShown = showVisualFallback && ShowVisualSpokenFeedbackIfNeeded(text);
        var spoken = polite
            ? ScreenReaderOutput.TrySpeakPolite(text, out error)
            : ScreenReaderOutput.TrySpeak(text, out error);
        if (spoken)
        {
            if (statusLabel != null)
            {
                statusLabel.Text = string.Format(T("status.Spoke with screen reader.", "Spoke {0} with screen reader."), description);
            }
            LogMessage("Normal", "Spoke " + description + " with screen reader: " + text);
            return;
        }

        if (visualShown)
        {
            if (statusLabel != null)
            {
                statusLabel.Text = string.Format(T("status.Shown visual spoken feedback.", "Shown {0} in visual spoken feedback."), description);
            }
            LogMessage("Normal", "Showed visual spoken feedback for " + description + ": " + text);
            return;
        }

        if (statusLabel != null)
        {
            statusLabel.Text = T("status.Could not speak with screen reader.", "Could not speak with screen reader.") + " " + error;
        }
        LogError("Could not speak with screen reader. " + error);
        System.Media.SystemSounds.Beep.Play();
    }

    private void ScheduleStartupActiveMessage()
    {
        if (!settings.StartMinimizedToTray && !startMinimizedRequested)
        {
            return;
        }

        var startupSpeechTimer = new Timer { Interval = 1500 };
        startupSpeechTimer.Tick += delegate
        {
            startupSpeechTimer.Stop();
            startupSpeechTimer.Dispose();
            SpeakStartupActiveMessage();
        };
        startupSpeechTimer.Start();
    }

    private void SpeakStartupActiveMessage()
    {
        if (!settings.StartupSpeechEnabled)
        {
            LogMessage("Debug", "Startup active message is disabled.");
            return;
        }

        var message = string.IsNullOrWhiteSpace(settings.StartupSpeechMessage) ? DefaultStartupSpeechMessage() : settings.StartupSpeechMessage.Trim();
        string error;
        if (ScreenReaderOutput.TrySpeakPoliteForActiveScreenReader(message, out error))
        {
            var backend = ScreenReaderOutput.ActiveBackendName;
            LogMessage("Normal", "Spoke startup active message with screen reader"
                + (string.IsNullOrWhiteSpace(backend) ? "" : " via " + backend)
                + ": " + message);
        }
        else
        {
            LogMessage("Debug", "Startup active message was not spoken. " + error);
        }
    }

    private void MinimizeToTray()
    {
        minimizingToTray = true;
        BeginInvoke((MethodInvoker)delegate
        {
            try
            {
                if (WindowState == FormWindowState.Minimized && settings.TrayStatusEnabled)
                {
                    trayIcon.Visible = true;
                    ShowInTaskbar = false;
                    Hide();
                }
            }
            finally
            {
                minimizingToTray = false;
            }
        });
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        UpdateDeviceList();
        UpdateReadingList();
        RestoreReadingExpansionAfterShow();
        UpdateFanControlBox();
        Activate();
    }

    private bool IsMinimizedOrHidden()
    {
        return !Visible || WindowState == FormWindowState.Minimized || !ShowInTaskbar;
    }

    private void BringToFrontForUserPrompt()
    {
        if (IsMinimizedOrHidden())
        {
            RestoreFromTray();
        }
        else
        {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
        }

        var wasTopMost = TopMost;
        TopMost = true;
        BringToFront();
        Activate();
        TopMost = wasTopMost;
    }

    private void ShowManual()
    {
        var manualPath = ResolveManualPath(ManualFileName());
        if (!System.IO.File.Exists(manualPath))
        {
            manualPath = ResolveManualPath("README-en.html");
        }
        if (!System.IO.File.Exists(manualPath))
        {
            manualPath = ResolveManualPath("README.md");
        }

        if (!System.IO.File.Exists(manualPath))
        {
            MessageBox.Show(this, T("message.manualNotFound", "The manual could not be found beside Sensor Readout."), T("ui.Sensor Readout manual", "Sensor Readout manual"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = manualPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, T("ui.Could not open manual", "Could not open manual"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static string ManualFileName()
    {
        var configured = T("manual.file", "");
        if (!string.IsNullOrWhiteSpace(SanitizeManualFileName(configured)))
        {
            return configured;
        }

        var languageFile = activeLanguage == null ? "" : activeLanguage.FileName;
        languageFile = System.IO.Path.GetFileNameWithoutExtension(languageFile);
        return string.IsNullOrWhiteSpace(languageFile) ? "README-en.html" : languageFile + ".html";
    }

    private static string ResolveManualPath(string fileName)
    {
        fileName = SanitizeManualFileName(fileName);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "README-en.html";
        }

        var path = System.IO.Path.Combine(GetDocsFolderPath(), fileName);
        if (System.IO.File.Exists(path))
        {
            return path;
        }

        path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName);
        if (System.IO.File.Exists(path))
        {
            return path;
        }

        path = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Docs", fileName));
        if (System.IO.File.Exists(path))
        {
            return path;
        }

        return System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", fileName));
    }

    private static string SanitizeManualFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "";
        }

        fileName = System.IO.Path.GetFileName(fileName.Trim());
        return fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            ? fileName
            : "";
    }

    private void BuildHelpMenu()
    {
        if (helpMenu == null)
        {
            return;
        }

        ClearMenuItems(helpMenu.DropDownItems);
        helpMenu.DropDownItems.Add(CreateShortcutMenuItem("Help for &focused control", Keys.F1, delegate { ContextHelp.ShowFor(this); }));
        helpMenu.DropDownItems.Add(new ToolStripMenuItem("&Manual", null, delegate { ShowManual(); }));
        helpMenu.DropDownItems.Add(CreateShortcutMenuItem("&Check for updates...", Keys.Shift | Keys.F1, delegate { CheckForUpdates(); }));
        helpMenu.DropDownItems.Add("&Version history...", null, delegate { ShowVersionHistoryDialog(); });
        helpMenu.DropDownItems.Add(CreateShortcutMenuItem("&Project on GitHub", Keys.Control | Keys.F1, delegate { OpenProjectPage(); }));
        helpMenu.DropDownItems.Add("Con&tact", null, delegate { OpenContactPage(); });
        helpMenu.DropDownItems.Add("&Donate", null, delegate { OpenDonatePage(); });
        helpMenu.DropDownItems.Add("Install Core Temp &support...", null, delegate { ShowCoreTempSupportOptions(); });
        helpMenu.DropDownItems.Add("&Install prerequisites...", null, delegate { RunPrerequisiteInstaller(); });
        AddPlugInHelpMenuItems(helpMenu);
        helpMenu.DropDownItems.Add("Run initial set&up wizard...", null, delegate { ShowInitialSetupWizard(false); });
        helpMenu.DropDownItems.Add("&Hints and tips...", null, delegate { ShowTipsDialog(false); });
        helpMenu.DropDownItems.Add("Check accessibilit&y setup...", null, delegate { ShowAccessibilitySetupCheck(); });
        helpMenu.DropDownItems.Add(CreateShortcutMenuItem("Run dia&gnostics...", Keys.Alt | Keys.F1, delegate { RunDiagnostics(); }));
        helpMenu.DropDownItems.Add("Prepare support &report...", null, delegate { PrepareSupportReport(); });
        helpMenu.DropDownItems.Add("Share a&nonymous community stats...", null, delegate { ShowCommunityStatsDialog(); });
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add("&About Sensor Readout", null, delegate { ShowAbout(); });
        ApplyLanguageToToolStripItems(helpMenu.DropDownItems);
    }

    private void ShowAccessibilitySetupCheck()
    {
        var lines = new List<string>();
        lines.Add(T("ui.Accessibility setup check", "Accessibility setup check"));
        lines.Add("");
        AddCheckLine(lines, T("ui.Screen reader speech", "Screen reader speech"), ScreenReaderOutput.IsActiveScreenReaderOutputAvailable, ScreenReaderOutput.IsActiveScreenReaderOutputAvailable ? T("ui.Available", "Available") : T("ui.Not available", "Not available"));
        AddCheckLine(lines, T("ui.Notification area status", "Notification area status"), settings.TrayStatusEnabled, settings.TrayStatusEnabled ? T("ui.Enabled", "Enabled") : T("ui.Disabled", "Disabled"));
        AddCheckLine(lines, T("ui.Show/hide hotkey", "Show/hide hotkey"), !string.IsNullOrWhiteSpace(settings.ShowHideHotKey), string.IsNullOrWhiteSpace(settings.ShowHideHotKey) ? T("ui.Not set", "Not set") : settings.ShowHideHotKey);
        AddCheckLine(lines, T("ui.Speak tray status hotkey", "Speak tray status hotkey"), !string.IsNullOrWhiteSpace(settings.SpeakTrayHotKey), string.IsNullOrWhiteSpace(settings.SpeakTrayHotKey) ? T("ui.Not set", "Not set") : settings.SpeakTrayHotKey);
        AddCheckLine(lines, T("ui.Start minimized", "Start minimized"), !settings.StartMinimizedToTray || !settings.TrayStatusEnabled || !string.IsNullOrWhiteSpace(settings.ShowHideHotKey), settings.StartMinimizedToTray ? T("ui.Enabled", "Enabled") : T("ui.Disabled", "Disabled"));
        AddCheckLine(lines, T("ui.Reports folder", "Reports folder"), System.IO.Directory.Exists(GetReportsFolderPath()), GetReportsFolderPath());
        AddCheckLine(lines, T("ui.Logs folder", "Logs folder"), System.IO.Directory.Exists(GetLogsFolderPath()), GetLogsFolderPath());
        lines.Add("");
        lines.Add(T("message.Accessibility setup check guidance", "Items marked Check deserve attention. They may be intentional, but they can make Sensor Readout harder to recover or test with a screen reader."));

        using (var dialog = new Form())
        {
            dialog.Text = T("ui.Accessibility setup check", "Accessibility setup check");
            dialog.StartPosition = FormStartPosition.CenterParent;
            dialog.Size = new Size(720, 420);
            dialog.MinimumSize = new Size(460, 260);
            dialog.ShowInTaskbar = false;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10) };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var text = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Text = string.Join(Environment.NewLine, lines.ToArray()),
                AccessibleName = T("a11y.Accessibility setup results", "Accessibility setup results")
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var closeButton = CreateCloseButton();
            var prefsButton = new Button { Text = T("ui.Open &Preferences", "Open &Preferences"), AutoSize = true };
            closeButton.Click += delegate { dialog.Close(); };
            prefsButton.Click += delegate { dialog.Close(); ShowPreferences("Hotkeys"); };
            buttons.Controls.Add(closeButton);
            buttons.Controls.Add(prefsButton);
            layout.Controls.Add(text, 0, 0);
            layout.Controls.Add(buttons, 0, 1);
            dialog.Controls.Add(layout);
            dialog.CancelButton = closeButton;
            dialog.Shown += delegate { text.Focus(); text.Select(0, 0); };
            dialog.ShowDialog(this);
        }
    }

    private static void AddCheckLine(List<string> lines, string label, bool ok, string value)
    {
        lines.Add((ok ? T("ui.OK", "OK") : T("ui.Check", "Check")) + ": " + label + ": " + value);
    }

    private void AddPlugInHelpMenuItems(ToolStripMenuItem menu)
    {
        var links = LoadEnabledPlugInHelpLinks();
        if (links.Count == 0)
        {
            return;
        }

        menu.DropDownItems.Add(new ToolStripSeparator());
        foreach (var helpLink in links)
        {
            var link = helpLink;
            var item = menu.DropDownItems.Add(link.Label, null, delegate { OpenPlugInHelpLink(link); });
            item.Tag = link;
        }
        menu.DropDownItems.Add(new ToolStripSeparator());
    }

    private void OpenPlugInHelpLink(PlugInHelpLink link)
    {
        if (link == null || string.IsNullOrWhiteSpace(link.Url))
        {
            return;
        }

        var label = string.IsNullOrWhiteSpace(link.Label) ? T("ui.Plug-In help page", "Plug-In help page") : StripMenuMnemonic(link.Label);
        OpenExternalPage(link.Url, string.Format(T("ui.Could not open page", "Could not open {0}"), label));
    }

    private void ShowAbout()
    {
        using (var dialog = CreateAboutDialog())
            dialog.ShowDialog(this);
    }

    private Form CreateAboutDialog()
    {
        var dialog = new Form();
        dialog.Text = StripMenuMnemonic(T("ui.About Sensor Readout", "About Sensor Readout"));
        dialog.StartPosition = FormStartPosition.CenterParent;
        dialog.MinimizeBox = false;
        dialog.MaximizeBox = false;
        dialog.ShowInTaskbar = false;
        dialog.Size = new Size(560, 330);
        dialog.FormBorderStyle = FormBorderStyle.FixedDialog;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(12)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var text = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            AccessibleName = T("a11y.About Sensor Readout text", "About Sensor Readout text"),
            Text =
                "Sensor Readout " + AppVersion + Environment.NewLine + Environment.NewLine +
                StripMenuMnemonic(T("ui.Project page", "Project page")) + ":" + Environment.NewLine +
                ProjectUrl + Environment.NewLine + Environment.NewLine +
                T("ui.Created by Codex.", "Created by Codex.") + Environment.NewLine +
                T("ui.Ideas by Andre Louis.", "Ideas by Andre Louis.") + Environment.NewLine +
                T("ui.Disk activity sound idea credit", "Thanks to Kara Goldfinch for inspiring Disk Activity Sounds.") + Environment.NewLine +
                T("ui.Contributor thanks", "A huge thanks to everyone who has submitted a GitHub issue or pull request. You have helped make Sensor Readout better.") + Environment.NewLine + Environment.NewLine +
                T("ui.Bundled and referenced components:", "Bundled and referenced components:") + Environment.NewLine +
                T("ui.Bundled components list", "LibreHardwareMonitorLib, Newtonsoft.Json, PawnIO, HidSharp, DiskInfoToolkit, RAMSPDToolkit, BlackSharp.Core, Prism screen reader library, Tolk screen reader library, usb.ids, and Microsoft .NET Framework support libraries.")
        };

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft
        };
        var okButton = new Button { Text = T("ui.OK", "OK"), DialogResult = DialogResult.OK, AutoSize = true };
        var projectButton = new Button { Text = TranslateUiText("&Project page"), AutoSize = true, AccessibleName = T("a11y.Open project page", "Open project page") };
        projectButton.Click += delegate { OpenProjectPage(); };
        buttons.Controls.Add(okButton);
        buttons.Controls.Add(projectButton);

        dialog.AcceptButton = okButton;
        dialog.CancelButton = okButton;
        layout.Controls.Add(text, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        dialog.Controls.Add(layout);
        return dialog;
    }

    private void OpenProjectPage()
    {
        OpenExternalPage(ProjectUrl, T("ui.Could not open project page", "Could not open project page"));
    }

    private void OpenDonatePage()
    {
        OpenExternalPage("https://www.paypal.me/AndreLouis", T("ui.Could not open donate page", "Could not open donate page"));
    }

    private void OpenContactPage()
    {
        OpenExternalPage("https://onj.me/contact", T("ui.Could not open contact page", "Could not open contact page"));
    }

    private void OpenExternalPage(string url, string errorTitle)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, errorTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void UpdateTrayStatus()
    {
        if (trayIcon == null)
        {
            return;
        }

        trayIcon.Visible = settings.TrayStatusEnabled;
        if (!settings.TrayStatusEnabled)
        {
            lastTrayTooltipText = "";
            lastTrayIconSignature = "";
            return;
        }

        var selectedRows = GetTrayStatusRows();
        var speechText = BuildSpeechStatusText(selectedRows);
        currentTrayStatusText = speechText;
        var tooltipText = BuildTrayTooltipText(selectedRows, speechText);
        if (!settings.AutoRefreshEnabled && !reportViewMode)
        {
            tooltipText = T("status.Paused", "Paused") + ": " + tooltipText;
        }
        SetTrayTooltipText(tooltipText);
        SetTrayIcon(selectedRows);
    }

    private string BuildCurrentSpeechStatusText()
    {
        return BuildSpeechStatusText(GetTrayStatusRows(settings.TraySpeechSkipsUnavailableReadings), settings.TraySpeechSkipsUnavailableReadings);
    }

    private string StaticReportSpeechPrefix()
    {
        var reportTitle = ReportWindowTitleText();
        var prefix = string.IsNullOrWhiteSpace(reportTitle)
            ? T("speech.staticReportPrefix", "Static report:")
            : string.Format(T("speech.staticReportForPrefix", "Static report for {0}:"), reportTitle);
        return prefix.TrimEnd() + " ";
    }

    private string StaticReportMissingReadingsMessage()
    {
        var reportTitle = ReportWindowTitleText();
        return string.IsNullOrWhiteSpace(reportTitle)
            ? T("speech.staticReportMissingReadings", "This static report does not contain the selected readings.")
            : string.Format(T("speech.staticReportForMissingReadings", "The static report for {0} does not contain the selected readings."), reportTitle);
    }

    private string RemoteSpeechPrefix()
    {
        var machineName = activeRemoteSnapshot == null ? "" : activeRemoteSnapshot.MachineName ?? "";
        var prefix = string.IsNullOrWhiteSpace(machineName)
            ? T("speech.remoteComputerPrefix", "Remote computer:")
            : string.Format(T("speech.remoteComputerNamedPrefix", "{0}:"), machineName.Trim());
        return prefix.TrimEnd() + " ";
    }

    private string RemoteMissingReadingsMessage()
    {
        var machineName = activeRemoteSnapshot == null ? "" : activeRemoteSnapshot.MachineName ?? "";
        return string.IsNullOrWhiteSpace(machineName)
            ? T("speech.remoteComputerMissingReadings", "The remote computer does not contain the selected readings.")
            : string.Format(T("speech.remoteComputerNamedMissingReadings", "The remote computer {0} does not contain the selected readings."), machineName);
    }

    private List<SensorRow> GetTrayStatusRows()
    {
        return GetTrayStatusRows(false);
    }

    private List<SensorRow> GetTrayStatusRows(bool skipUnavailable)
    {
        var selectedKeys = settings.TrayItemKeys ?? new List<string>();
        var hasConfiguredKeys = selectedKeys.Any(k => !string.IsNullOrWhiteSpace(k));
        var selectedRows = selectedKeys
            .Select(FindTrayRowByKey)
            .Where(r => r != null)
            .Take(MaxTrayStatusReadings)
            .ToList();

        if (skipUnavailable)
        {
            selectedRows = FilterUnavailableAnnouncementRows(selectedRows);
            if (hasConfiguredKeys)
            {
                return selectedRows;
            }
        }

        if (reportViewMode && hasConfiguredKeys)
        {
            return selectedRows;
        }

        if (selectedRows.Count == 0)
        {
            selectedRows = latestRows
                .Where(r => r.Type == "Temperature")
                .OrderBy(r => ShortHardwareName(r.Hardware))
                .ThenBy(r => CleanSensorName(r.Name))
                .Take(2)
                .ToList();
        }

        return selectedRows;
    }

    private List<SensorRow> GetSpokenHotKeyRows(SpokenHotKeySetting profile)
    {
        return GetSpokenHotKeyRows(profile, profile != null && profile.SkipUnavailableReadings);
    }

    private List<SensorRow> GetSpokenHotKeyRows(SpokenHotKeySetting profile, bool skipUnavailable)
    {
        var selectedKeys = profile == null || profile.ReadingKeys == null ? new List<string>() : profile.ReadingKeys;
        var rows = new List<SensorRow>();
        foreach (var key in selectedKeys)
        {
            var row = FindTrayRowByKey(key);
            if (row == null)
            {
                LogMessage("Debug", "Spoken hotkey " + (profile == null ? "" : profile.Name ?? "") + " missing row key: " + key);
                continue;
            }

            rows.Add(row);
        }

        return skipUnavailable ? FilterUnavailableAnnouncementRows(rows) : rows;
    }

    private SensorRow FindTrayRowByKey(string key)
    {
        return FindTrayRowByKey(key, true);
    }

    private SensorRow FindTrayRowByKey(string key, bool promoteLabels)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        SensorRow exact;
        if (latestRowsBySettingsKey.TryGetValue(key, out exact))
        {
            return exact;
        }

        exact = latestRows.FirstOrDefault(r => RowSettingsKey(r) == key);
        if (exact != null)
        {
            return exact;
        }

        var parts = key.Split('|');
        if (parts.Length < 3)
        {
            return null;
        }

        var type = parts[0];
        var hardware = parts[1];
        var name = parts[2];
        var identifier = parts.Length > 3 ? parts[3] : "";
        var normalizedHardware = NormalizeHardwareName(hardware);
        var cleanName = CleanSensorName(name);
        if (string.Equals(type, "SMART", StringComparison.OrdinalIgnoreCase) && IsStoragePerformanceName(cleanName))
        {
            var driveLetter = DriveLetterFromSpeechLabel(key);
            if (string.IsNullOrWhiteSpace(driveLetter))
            {
                driveLetter = DriveLetterFromRelatedSpeechLabels(hardware);
            }

            if (!string.IsNullOrWhiteSpace(driveLetter))
            {
                var driveRow = latestRows.FirstOrDefault(r =>
                    string.Equals(r.Type ?? "", "Performance", StringComparison.OrdinalIgnoreCase) &&
                    (r.Hardware ?? "").StartsWith(driveLetter + ":", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(CleanSensorName(r.Name), cleanName, StringComparison.OrdinalIgnoreCase));
                if (driveRow != null)
                {
                    if (promoteLabels)
                    {
                        PromoteSpeechLabelToResolvedRow(key, driveRow);
                    }
                    return driveRow;
                }
            }

            var storagePerformance = latestRows.FirstOrDefault(r =>
                string.Equals(r.Type ?? "", "Performance", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(r.Hardware ?? "", hardware, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(NormalizeHardwareName(r.Hardware), normalizedHardware, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(identifier) || string.Equals(r.Identifier ?? "", identifier, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(CleanSensorName(r.Name), cleanName, StringComparison.OrdinalIgnoreCase));
            if (storagePerformance != null)
            {
                if (promoteLabels)
                {
                    PromoteSpeechLabelToResolvedRow(key, storagePerformance);
                }
                return storagePerformance;
            }

            storagePerformance = latestRows.FirstOrDefault(r =>
                string.Equals(r.Type ?? "", "Performance", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(r.Hardware ?? "", hardware, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(NormalizeHardwareName(r.Hardware), normalizedHardware, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(CleanSensorName(r.Name), cleanName, StringComparison.OrdinalIgnoreCase));
            if (storagePerformance != null)
            {
                if (promoteLabels)
                {
                    PromoteSpeechLabelToResolvedRow(key, storagePerformance);
                }
                return storagePerformance;
            }
        }

        var resolved = ResolveReadingKeyAgainstRows(key, latestRows);
        if (resolved != null && promoteLabels)
        {
            PromoteSpeechLabelToResolvedRow(key, resolved);
        }
        return resolved;
    }

    private void PromoteSpeechLabelToResolvedRow(string oldKey, SensorRow resolvedRow)
    {
        if (settings.ReadingSpeechLabels == null || string.IsNullOrWhiteSpace(oldKey) || resolvedRow == null)
        {
            return;
        }

        string label;
        if (!settings.ReadingSpeechLabels.TryGetValue(oldKey, out label) || string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        var newKey = RowSettingsKey(resolvedRow);
        if (string.IsNullOrWhiteSpace(newKey) || string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string existing;
        if (settings.ReadingSpeechLabels.TryGetValue(newKey, out existing) && !string.IsNullOrWhiteSpace(existing))
        {
            return;
        }

        settings.ReadingSpeechLabels[newKey] = label.Trim();
        SaveSettings(settings);
        LogMessage("Debug", "Migrated spoken label from " + oldKey + " to " + newKey + ".");
    }

    private void MigrateLegacyStoragePerformanceSettings()
    {
        if (latestRows.Count == 0)
        {
            return;
        }

        var changed = false;
        if (settings.TrayItemKeys != null)
        {
            changed |= MigrateLegacyStorageKeyList(settings.TrayItemKeys);
        }

        if (settings.ReadingSpeechLabels != null)
        {
            foreach (var key in settings.ReadingSpeechLabels.Keys.ToList())
            {
                if (WouldAddMigratedSpeechLabel(key))
                {
                    MigratedLegacyStorageKey(key);
                    changed = true;
                }
            }
        }

        if (settings.SpokenHotKeys != null)
        {
            foreach (var profile in settings.SpokenHotKeys.Where(p => p != null && p.ReadingKeys != null))
            {
                changed |= MigrateLegacyStorageKeyList(profile.ReadingKeys);
            }
        }

        if (settings.Alarms != null)
        {
            foreach (var alarm in settings.Alarms.Where(a => a != null && !string.IsNullOrWhiteSpace(a.ReadingKey)))
            {
                var migrated = MigratedLegacyStorageKey(alarm.ReadingKey);
                if (!string.IsNullOrWhiteSpace(migrated) && !string.Equals(migrated, alarm.ReadingKey, StringComparison.OrdinalIgnoreCase))
                {
                    alarm.ReadingKey = migrated;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            SaveSettings(settings);
            LogMessage("Debug", "Migrated legacy storage performance setting keys to live logical disk rows.");
        }
    }

    private bool MigrateLegacyStorageKeyList(List<string> keys)
    {
        var changed = false;
        for (var i = 0; i < keys.Count; i++)
        {
            var migrated = MigratedLegacyStorageKey(keys[i]);
            if (!string.IsNullOrWhiteSpace(migrated) && !string.Equals(migrated, keys[i], StringComparison.OrdinalIgnoreCase))
            {
                keys[i] = migrated;
                changed = true;
            }
        }

        return changed;
    }

    private string MigratedLegacyStorageKey(string key)
    {
        if (!IsLegacyStoragePerformanceKey(key))
        {
            return key;
        }

        var row = FindTrayRowByKey(key);
        if (row == null)
        {
            return key;
        }

        var migrated = RowSettingsKey(row);
        return string.IsNullOrWhiteSpace(migrated) ? key : migrated;
    }

    private bool WouldAddMigratedSpeechLabel(string key)
    {
        if (!IsLegacyStoragePerformanceKey(key) || settings.ReadingSpeechLabels == null)
        {
            return false;
        }

        var row = FindTrayRowByKey(key, false);
        if (row == null)
        {
            return false;
        }

        var migrated = RowSettingsKey(row);
        if (string.IsNullOrWhiteSpace(migrated) || string.Equals(migrated, key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string existing;
        return !settings.ReadingSpeechLabels.TryGetValue(migrated, out existing) || string.IsNullOrWhiteSpace(existing);
    }

    private static bool IsLegacyStoragePerformanceKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var parts = key.Split('|');
        if (parts.Length < 3 || !string.Equals(parts[0], "SMART", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = CleanSensorName(parts[2]);
        return name.Equals("Read rate", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Write rate", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Read Rate", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Write Rate", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Space used", StringComparison.OrdinalIgnoreCase);
    }

    private string DriveLetterFromSpeechLabel(string key)
    {
        string label;
        if (settings.ReadingSpeechLabels == null ||
            !settings.ReadingSpeechLabels.TryGetValue(key, out label) ||
            string.IsNullOrWhiteSpace(label))
        {
            return "";
        }

        label = label.Trim();
        return label.Length >= 2 && char.IsLetter(label[0]) && label[1] == ':'
            ? label.Substring(0, 1).ToUpperInvariant()
            : "";
    }

    private string DriveLetterFromRelatedSpeechLabels(string hardware)
    {
        if (settings.ReadingSpeechLabels == null || string.IsNullOrWhiteSpace(hardware))
        {
            return "";
        }

        var normalizedHardware = NormalizeHardwareName(hardware);
        foreach (var item in settings.ReadingSpeechLabels)
        {
            var parts = item.Key.Split('|');
            if (parts.Length < 2)
            {
                continue;
            }

            if (!string.Equals(parts[1], hardware, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(NormalizeHardwareName(parts[1]), normalizedHardware, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var label = item.Value == null ? "" : item.Value.Trim();
            if (label.Length >= 2 && char.IsLetter(label[0]) && label[1] == ':')
            {
                return label.Substring(0, 1).ToUpperInvariant();
            }
        }

        return "";
    }

    private static string BuildTrayStatusText(List<SensorRow> selectedRows)
    {
        return selectedRows == null || selectedRows.Count == 0
            ? "Sensor Readout"
            : string.Join("; ", selectedRows.Select(ShortTrayReadingText).ToArray());
    }

    private string BuildSpeechStatusText(List<SensorRow> selectedRows)
    {
        return BuildSpeechStatusText(selectedRows, false);
    }

    private string BuildSpeechStatusText(List<SensorRow> selectedRows, bool skippedUnavailable)
    {
        if (selectedRows == null || selectedRows.Count == 0)
        {
            if (reportViewMode)
            {
                return StaticReportMissingReadingsMessage();
            }
            if (remoteViewMode)
            {
                return RemoteMissingReadingsMessage();
            }

            if (skippedUnavailable)
            {
                return T("speech.noActiveReadings", "No active readings to announce.");
            }

            return T("speech.dataNotReady", "Sensor data is not ready yet. Please wait.");
        }

        var items = selectedRows.Select(r => ShortSpeechReadingText(r, settings.SpeechIncludesDeviceNames, settings.ReadingSpeechLabels)).ToList();
        var text = settings.SpeechIncludesDeviceNames
            ? string.Join("; ", items.ToArray())
            : CompactRepeatedSpeechLabels(items);
        if (reportViewMode) return StaticReportSpeechPrefix() + text;
        return remoteViewMode ? RemoteSpeechPrefix() + text : text;
    }

    private List<SensorRow> FilterUnavailableAnnouncementRows(List<SensorRow> rows)
    {
        if (rows == null || rows.Count == 0)
        {
            return new List<SensorRow>();
        }

        return rows.Where(r => !IsUnavailableAnnouncementRow(r)).ToList();
    }

    private bool IsUnavailableAnnouncementRow(SensorRow row)
    {
        if (row == null)
        {
            return true;
        }

        if (IsInactiveStatusRow(row))
        {
            return true;
        }

        return latestRows.Any(candidate =>
            candidate != null &&
            !object.ReferenceEquals(candidate, row) &&
            string.Equals(candidate.Type ?? "", row.Type ?? "", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidate.Hardware ?? "", row.Hardware ?? "", StringComparison.OrdinalIgnoreCase) &&
            IsInactiveStatusRow(candidate));
    }

    private static bool IsInactiveStatusRow(SensorRow row)
    {
        if (row == null)
        {
            return true;
        }

        var name = CleanSensorName(row.Name).ToLowerInvariant();
        if (!IsStatusLikeReadingName(name))
        {
            return false;
        }

        return IsInactiveStatusText(row.DisplayValue) || IsInactiveStatusText(FormatValue(row));
    }

    private static bool IsStatusLikeReadingName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Contains("status") ||
            name.Contains("state") ||
            name.Contains("connected") ||
            name.Contains("connection") ||
            name.Contains("media");
    }

    private static bool IsInactiveStatusText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.Trim().ToLowerInvariant();
        return normalized == "down" ||
            normalized == "offline" ||
            normalized == "disabled" ||
            normalized == "unavailable" ||
            normalized == "not available" ||
            normalized == "not connected" ||
            normalized == "disconnected" ||
            normalized == "not present" ||
            normalized == "not ready" ||
            normalized == "missing" ||
            normalized == "no media" ||
            normalized.StartsWith("down ", StringComparison.Ordinal) ||
            normalized.StartsWith("offline ", StringComparison.Ordinal) ||
            normalized.StartsWith("disabled ", StringComparison.Ordinal) ||
            normalized.StartsWith("unavailable ", StringComparison.Ordinal) ||
            normalized.StartsWith("disconnected ", StringComparison.Ordinal) ||
            normalized.StartsWith("not connected ", StringComparison.Ordinal) ||
            normalized.StartsWith("not present ", StringComparison.Ordinal) ||
            normalized.StartsWith("not ready ", StringComparison.Ordinal) ||
            normalized.StartsWith("no media ", StringComparison.Ordinal);
    }

    private static string ShortSpeechReadingText(SensorRow row, bool includeHardwareName, Dictionary<string, string> speechLabels)
    {
        if (row == null)
        {
            return "";
        }

        string custom;
        var key = RowSettingsKey(row);
        if (speechLabels != null && speechLabels.TryGetValue(key, out custom) && !string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim() + " " + FormatValue(row);
        }

        return ShortTrayReadingText(row, includeHardwareName);
    }

    private static string CompactRepeatedSpeechLabels(List<string> items)
    {
        if (items == null || items.Count < 2)
        {
            return items == null || items.Count == 0 ? T("speech.dataNotReady", "Sensor data is not ready yet. Please wait.") : items[0];
        }

        var labels = items.Select(LeadingSpeechLabel).ToList();
        var label = labels.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(label) || labels.Any(i => !string.Equals(i, label, StringComparison.OrdinalIgnoreCase)))
        {
            return string.Join("; ", items.ToArray());
        }

        var values = items.Select(i => RemoveLeadingSpeechLabel(i, label)).Where(i => !string.IsNullOrWhiteSpace(i)).ToArray();
        return values.Length == items.Count ? label + ": " + string.Join("; ", values) : string.Join("; ", items.ToArray());
    }

    private static string LeadingSpeechLabel(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var trimmed = text.Trim();
        var firstSpace = trimmed.IndexOf(' ');
        return firstSpace <= 0 ? "" : trimmed.Substring(0, firstSpace);
    }

    private static string RemoveLeadingSpeechLabel(string text, string label)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(label))
        {
            return text ?? "";
        }

        var trimmed = text.Trim();
        return trimmed.StartsWith(label + " ", StringComparison.OrdinalIgnoreCase)
            ? trimmed.Substring(label.Length + 1).Trim()
            : trimmed;
    }

    private string BuildTrayTooltipText(List<SensorRow> selectedRows, string speechText)
    {
        if (!string.IsNullOrWhiteSpace(speechText) && speechText.Length <= ExtendedTrayTooltipTextLimit)
        {
            return speechText;
        }

        var count = selectedRows == null ? 0 : selectedRows.Count;
        if (count <= 0)
        {
            var missing = reportViewMode
                ? StaticReportMissingReadingsMessage()
                : remoteViewMode
                    ? RemoteMissingReadingsMessage()
                    : T("speech.dataNotReady", "Sensor data is not ready yet. Please wait.");
            return ShortenTrayText(missing, true);
        }

        if (!settings.TrayTooltipShowsPartialReadings)
        {
            return "Sensor Readout";
        }

        var items = selectedRows
            .Select(r => ShortSpeechReadingText(r, settings.SpeechIncludesDeviceNames, settings.ReadingSpeechLabels))
            .Where(i => !string.IsNullOrWhiteSpace(i))
            .Select(i => i.Trim())
            .ToList();

        return BuildFittingTrayTooltipText(items);
    }

    private static string BuildFittingTrayTooltipText(List<string> items)
    {
        const int maxLength = ExtendedTrayTooltipTextLimit;
        const string separator = "; ";
        if (items == null || items.Count == 0)
        {
            return "Sensor Readout";
        }

        var text = "";
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var candidate = string.IsNullOrEmpty(text) ? item : text + separator + item;
            var hasMore = i < items.Count - 1;
            if (hasMore && candidate.Length + 3 > maxLength)
            {
                break;
            }

            if (!hasMore && candidate.Length <= maxLength)
            {
                return candidate;
            }

            if (candidate.Length <= maxLength)
            {
                text = candidate;
            }
        }

        return string.IsNullOrEmpty(text)
            ? ShortenTrayText(items[0], true)
            : AppendTrayTooltipEllipsis(text);
    }

    private static string AppendTrayTooltipEllipsis(string text)
    {
        const int maxLength = ExtendedTrayTooltipTextLimit;
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Sensor Readout";
        }

        text = text.Trim();
        if (text.Length + 5 <= maxLength)
        {
            return text + "; ...";
        }

        return text.Length + 3 <= maxLength
            ? text + "..."
            : ShortenTrayText(text, true);
    }

    private static string ShortenTrayText(string text, bool showEllipsis)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Sensor Readout";
        }

        if (text.Length <= ExtendedTrayTooltipTextLimit)
        {
            return text;
        }

        return showEllipsis
            ? text.Substring(0, ExtendedTrayTooltipTextLimit - 3) + "..."
            : text.Substring(0, ExtendedTrayTooltipTextLimit);
    }

    private void SetTrayTooltipText(string text)
    {
        if (trayIcon == null)
        {
            return;
        }

        text = string.IsNullOrWhiteSpace(text) ? "Sensor Readout" : text.Trim();
        if (string.Equals(lastTrayTooltipText, text, StringComparison.Ordinal))
        {
            return;
        }

        var fallback = text.Length <= WinFormsTrayTooltipTextLimit
            ? text
            : ShortenWinFormsTrayText(text);

        try
        {
            trayIcon.Text = fallback;
        }
        catch (Exception ex)
        {
            LogError("Could not set tray tooltip text. " + ex.Message);
            try
            {
                trayIcon.Text = "Sensor Readout";
            }
            catch
            {
            }
        }

        if (text.Length > WinFormsTrayTooltipTextLimit)
        {
            TrySetExtendedTrayTooltipText(text);
        }

        lastTrayTooltipText = text;
    }

    private static string ShortenWinFormsTrayText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Sensor Readout";
        }

        text = text.Trim();
        return text.Length <= WinFormsTrayTooltipTextLimit
            ? text
            : text.Substring(0, WinFormsTrayTooltipTextLimit - 3) + "...";
    }

    private void TrySetExtendedTrayTooltipText(string text)
    {
        try
        {
            var iconType = typeof(NotifyIcon);
            var windowField = iconType.GetField("window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var idField = iconType.GetField("id", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var window = windowField == null ? null : windowField.GetValue(trayIcon) as NativeWindow;
            if (window == null || window.Handle == IntPtr.Zero || idField == null)
            {
                return;
            }

            var id = Convert.ToUInt32(idField.GetValue(trayIcon), CultureInfo.InvariantCulture);
            var data = new NativeMethods.NotifyIconData
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.NotifyIconData)),
                hWnd = window.Handle,
                uID = id,
                uFlags = NativeMethods.NifTip,
                szTip = ShortenTrayText(text, true)
            };
            NativeMethods.Shell_NotifyIcon(NativeMethods.NimModify, ref data);
        }
        catch (Exception ex)
        {
            LogMessage("Debug", "Extended tray tooltip update unavailable: " + ex.Message);
        }
    }

    private void SetTrayIcon(IList<SensorRow> rows)
    {
        var visual = BuildTrayBadgeVisual(rows);
        var signature = TrayBadgeSignature(visual);
        if (string.Equals(lastTrayIconSignature, signature, StringComparison.Ordinal) &&
            ReferenceEquals(trayIcon.Icon, trayStatusIcon))
        {
            return;
        }

        var oldIcon = trayStatusIcon;
        try
        {
            trayStatusIcon = CreateTrayIcon(visual);
            trayIcon.Icon = trayStatusIcon;
            lastTrayIconSignature = signature;
        }
        catch (Exception ex)
        {
            LogError("Could not create tray status icon; using fallback icon. " + ex.Message);
            trayStatusIcon = LoadApplicationIcon();
            trayIcon.Icon = trayStatusIcon;
            lastTrayIconSignature = "";
        }

        if (oldIcon != null)
        {
            oldIcon.Dispose();
        }
    }

    private static Icon IconFromBitmap(Bitmap bitmap)
    {
        if (bitmap == null)
        {
            return LoadApplicationIcon();
        }

        var handle = IntPtr.Zero;
        try
        {
            handle = bitmap.GetHicon();
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                NativeMethods.DestroyIcon(handle);
            }
        }
    }


}
