using LunaCapture.Editor;
using Microsoft.Win32;

namespace LunaCapture.Services;

/// <summary>
/// "Windows 시작 시 자동 실행" — 현재 사용자 Run 레지스트리 키에 등록/해제한다 (관리자 권한 불필요).
/// Store판은 레지스트리 변경이 앱 안에만 남으므로 패키지의 시작 작업을 쓴다.
/// </summary>
internal static class StartupRegistration
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "LunaCapture";

    static string Command(string exe) => $"\"{exe}\"";

    /// <summary>지금 실행 중인 이 exe가 자동 실행으로 등록돼 있는지.</summary>
    public static bool IsEnabled
    {
        get
        {
            if (StorePackage.IsPackaged) return StorePackage.StartupEnabled;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string v && string.Equals(v, Command(Environment.ProcessPath ?? ""), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>어떤 위치든 LunaCapture 자동 실행이 등록돼 있는지.</summary>
    public static bool IsRegistered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    /// <param name="exePath">등록할 exe (기본: 지금 실행 중인 exe)</param>
    public static void Set(bool enabled, string? exePath = null)
    {
        if (StorePackage.IsPackaged) { StorePackage.SetStartup(enabled); return; }
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command(exePath ?? Environment.ProcessPath ?? ""));
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>설정과 사용 안내의 스위치. 바꾸지 못하면 이유를 알리고 실제 상태를 돌려준다.</summary>
    public static bool Toggle(nint owner, bool current)
    {
        bool wanted = !current, enabled;
        try { Set(wanted); enabled = IsEnabled; }
        catch (Exception ex) { Log.Error(ex); LunaPopup.Alert(owner, T("자동 실행 설정을 변경하지 못했어요.", "Couldn't change the startup setting."), "LunaCapture", warning: true); return current; }
        // Windows 설정에서 끈 항목은 앱이 다시 켤 수 없다.
        if (StorePackage.IsPackaged && wanted && !enabled && LunaPopup.Confirm(owner,
                T("Windows 설정에서 꺼져 있어 앱에서 켤 수 없어요.\n시작 프로그램에서 LunaCapture를 켜 주세요.", "Startup is turned off in Windows Settings, so the app can't turn it on.\nPlease turn on LunaCapture under Startup apps."), T("Windows 시작 시 자동 실행", "Start with Windows"), T("설정 열기", "Open Settings")))
            StorePackage.OpenStartupApps();
        return enabled;
    }
}
