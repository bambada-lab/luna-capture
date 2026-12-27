using LunaCapture.Capture;
using LunaCapture.Editor;
using LunaCapture.Interop;
using LunaCapture.Services;

namespace LunaCapture;

internal sealed partial class TrayApp
{
    WelcomeWindow? _welcome;

    /// <summary>처음 쓰는 사람에게 한 번만 안내를 보인다. 보였으면 true.</summary>
    bool WelcomeFirstRun()
    {
        if (Settings.WelcomeShown != false) return false;
        Settings.WelcomeShown = true;
        AppSettings.Save();
        OpenWelcome();
        return true;
    }

    /// <summary>앱을 다시 실행했을 때 이미 실행 중인 앱이 받는 메시지. 안내를 열 수 있으면 1을 돌려준다.</summary>
    internal const uint ShowGuide = Win.WM_APP + 74;

    nint OnShowGuide(bool open)
    {
        if (CaptureBlocked || _recBar != null || _joining || _menuOpen || LunaPopup.ModalOpen || UninstallFlow.Active) return 0;
        // 새로 실행한 쪽이 기다리지 않도록 창은 답을 보낸 뒤에 연다.
        if (!open) User32.PostMessageW(Handle, ShowGuide, 1, 0);
        else if (_prompt != null) User32.ForceForeground(_prompt.Handle);
        else OpenWelcome();
        return 1;
    }

    void OpenWelcome()
    {
        if (_welcome != null) { User32.ForceForeground(_welcome.Handle); return; }
        _toast?.Destroy();
        bool? startup = null;
        try { startup = StartupRegistration.IsEnabled; } catch (Exception ex) { Log.Error(ex); }
        _welcome = new WelcomeWindow(_hasCaptureKey ? _captureShortcut.ToString() : null,
            _hasHistoryKey ? _historyShortcut.ToString() : null, Settings.AutoCopyImage, Settings.AutoSaveImage, startup,
            () => StartCapture(CaptureMode.Image), OpenHotkeySettings, () => _welcome = null);
    }
}
