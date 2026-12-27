using LunaCapture.Interop;
using LunaCapture.Recording;
using LunaCapture.Services;

namespace LunaCapture.Capture;

/// <summary>처음 실행했을 때 캡처 방법과 저장 위치를 알려 주는 창. 트레이의 '사용 안내'로 다시 연다.</summary>
internal sealed class WelcomeWindow : PanelWindow
{
    internal const int PanelWidth = 520, PanelHeight = 430, StartupHeight = 66;
    const int Margin = 24, TextLeft = 168;

    readonly string? _captureKey, _historyKey;
    readonly bool _copies, _saves;
    readonly int _height;
    bool? _startup;
    readonly Action _capture, _shortcuts, _closed;

    /// <param name="captureKey">지금 쓸 수 있는 캡처 단축키. 다른 앱이 쓰고 있으면 null.</param>
    /// <param name="startup">Windows를 켤 때 자동으로 실행하는지. 확인할 수 없으면 null이고 스위치를 숨긴다.</param>
    public WelcomeWindow(string? captureKey, string? historyKey, bool copies, bool saves, bool? startup, Action capture, Action shortcuts, Action closed)
    {
        (_captureKey, _historyKey, _copies, _saves) = (captureKey, historyKey, copies, saves);
        _startup = startup;
        _height = PanelHeight + (startup.HasValue ? StartupHeight : 0);
        (_capture, _shortcuts, _closed) = (capture, shortcuts, closed);
        PlacePanel(0, T("LunaCapture 사용 안내", "Getting started with LunaCapture"), PanelWidth, _height);
        User32.ShowWindow(Handle, Win.SW_SHOW);
        User32.ForceForeground(Handle);
    }

    protected override void Render(Gfx g)
    {
        using var title = new GdiFont(UiFonts.Family, 20 * S, true);
        using var body = new GdiFont(UiFonts.Medium, 15 * S, false);
        using var small = new GdiFont(UiFonts.Medium, 13 * S, false);

        g.Text(T("LunaCapture를 쓸 준비가 됐어요", "LunaCapture is ready to use"), title, TextMain, Px(Margin), Px(24));

        int y = 74;
        void Row(string key, string name, string detail)
        {
            float width = MathF.Max(Px(44), g.MeasureWidth(key, small) + Px(20));
            g.FillRoundRect(ItemHover, Px(Margin), Px(y + 7), width, Px(28), Px(7));
            g.CenterText(key, small, TextMain, Px(Margin), Px(y + 7), width, Px(28));
            g.Text(name, body, TextMain, Px(TextLeft), Px(y));
            g.Text(detail, small, TextSub, Px(TextLeft), Px(y + 23));
            y += 62;
        }

        Row(_captureKey ?? T("달 아이콘", "Moon icon"), T("화면 캡처", "Capture the screen"), _captureKey != null
            ? T("드래그한 부분이나 클릭한 창을 찍어요.", "Drag an area or click a window to capture it.") : T("아이콘을 누르고 드래그하거나 창을 클릭해요.", "Click the icon, then drag an area or click a window."));
        Row("Tab", T("GIF와 동영상 녹화", "Record GIF and video"), T("캡처 화면에서 누르면 녹화로 바뀌어요.", "Press it while capturing to switch to recording."));
        Row(_historyKey ?? T("트레이 메뉴", "Tray menu"), T("캡처 기록", "History"), T("지난 캡처를 다시 열어 고칠 수 있어요.", "Reopen past captures and edit them."));

        g.FillRect(PanelBorder, Px(Margin), Px(y), Px(PanelWidth - 2 * Margin), Px(1));
        y += 16;
        string? output = (_copies, _saves) switch
        {
            (true, true) => T("캡처한 이미지는 바로 복사되고 저장 폴더에도 남아요.", "Captures are copied right away and also saved to your folder."),
            (true, false) => T("캡처한 이미지는 바로 복사돼요.", "Captures are copied to the clipboard right away."),
            (false, true) => T("캡처한 이미지는 저장 폴더에 남아요.", "Captures are saved to your folder."),
            _ => null,
        };
        foreach (string? line in new[]
        {
            output,
            T("설정과 종료는 작업 표시줄 오른쪽 아래 달 아이콘을 우클릭하세요.", "Right-click the moon icon at the bottom right of the taskbar for settings."),
            T("아이콘이 안 보이면 작업 표시줄의 ^를 눌러 보세요.", "Can't see the icon? Click ^ on the taskbar."),
        })
        {
            if (line == null) continue;
            g.Text(line, small, TextSub, Px(Margin), Px(y));
            y += 23;
        }

        if (_startup is { } on)
        {
            int top = _height - 58 - StartupHeight;
            var row = new RECT(Px(Margin), Px(top), Px(PanelWidth - Margin), Px(top + 52));
            AddItem("startup", row, () => { _startup = StartupRegistration.Toggle(Handle, on); Invalidate(); });
            g.FillRoundRect(IsHover("startup") ? ItemHover : ItemBg, row.Left, row.Top, row.Width, row.Height, Px(8));
            g.Text(T("Windows 시작 시 자동 실행", "Start with Windows"), body, TextMain, Px(Margin + 14), Px(top + 6));
            g.Text(T("PC를 켜면 바로 캡처할 수 있어요.", "Ready to capture as soon as you sign in."), small, TextSub, Px(Margin + 14), Px(top + 28));
            int knob = PanelWidth - Margin - 58;
            g.FillRoundRect(on ? Accent : 0xFF5B5D6E, Px(knob), Px(top + 14), Px(44), Px(24), Px(12));
            g.FillEllipse(0xFFFFFFFF, Px(knob + (on ? 23 : 3)), Px(top + 17), Px(18), Px(18));
        }

        RECT Box(int x, int w) => new(Px(x), Px(_height - 58), Px(x + w), Px(_height - 22));
        if (_captureKey == null)
            Button(g, "shortcuts", Box(Margin, 130), T("단축키 정하기", "Set shortcuts"), body, () => Leave(_shortcuts));
        Button(g, "close", Box(PanelWidth - Margin - 244, 84), T("닫기", "Close"), body, Destroy);
        Button(g, "capture", Box(PanelWidth - Margin - 152, 152), T("지금 캡처해 보기", "Try a capture now"), body, () => Leave(_capture), primary: true);
    }

    void Leave(Action next)
    {
        Destroy();
        next();
    }

    protected override nint WndProc(uint msg, nint wParam, nint lParam)
    {
        if (msg == Win.WM_CLOSE || msg == Win.WM_KEYDOWN && wParam == Win.VK_ESCAPE) { Destroy(); return 0; }
        if (msg == Win.WM_KEYDOWN && wParam == Win.VK_RETURN)
        {
            if ((lParam & (1 << 30)) == 0) Leave(_capture);
            return 0;
        }
        return base.WndProc(msg, wParam, lParam);
    }

    protected override void OnDestroyed()
    {
        base.OnDestroyed();
        _closed();
    }
}
