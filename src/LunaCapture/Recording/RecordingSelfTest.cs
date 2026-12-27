using LunaCapture.Gif;
using LunaCapture.Graphics;
using LunaCapture.Interop;

namespace LunaCapture.Recording;

internal static unsafe class RecordingSelfTest
{
    public static void Run(string result)
    {
        try
        {
            VerifyTimeline();
            VerifySizes();
            string directory = Path.GetDirectoryName(Path.GetFullPath(result))!;
            VerifyMp4(Path.Combine(directory, "with-sound.mp4"), new AudioTimeline());
            VerifyMp4(Path.Combine(directory, "without-sound.mp4"), null);
            var (wide, high) = RecordOptions.ScaledSize(new RECT(0, 0, 5120, 2160), 1, 25);
            VerifyMp4(Path.Combine(directory, "5k.mp4"), null, wide, high);
            File.WriteAllText(result, "PASS: pause mapping and MP4 with/without AAC and 5K\n");
            MF.Check(MF.CoInitializeEx(0, MF.COINIT_MULTITHREADED), "COM 시작");
            try
            {
                File.AppendAllLines(result, [Probe("선택한 앱", () => Wasapi.OpenProcess((uint)Environment.ProcessId), Wasapi.Loopback | Wasapi.EventCallback)]);
                File.AppendAllLines(result, [Probe("PC 소리", () => Wasapi.OpenEndpoint(false), Wasapi.Loopback)]);
                File.AppendAllLines(result, [Probe("마이크", () => Wasapi.OpenEndpoint(true), 0)]);
            }
            finally { MF.CoUninitialize(); }
        }
        catch (Exception ex)
        {
            File.WriteAllText(result, ex.ToString());
            Environment.ExitCode = 1;
        }
    }

    static void VerifyTimeline()
    {
        var timeline = new AudioTimeline();
        timeline.Resume(100, 500);
        timeline.Resume(150, 1_200);
        int count = 1000;
        if (timeline.ReadPosition(4_400, ref count) != 4_400 || count != 10)
            throw new InvalidOperationException("오디오 블록이 일시정지 경계를 넘었어요.");
        count = 1000;
        if (timeline.ReadPosition(4_410, ref count) != 26_460 || count != 1000)
            throw new InvalidOperationException("첫 일시정지 구간이 남아 있어요.");
        if (timeline.ReadPosition(6_615, ref count) != 59_535)
            throw new InvalidOperationException("누적 일시정지 시간이 맞지 않아요.");
    }

    static void VerifySizes()
    {
        static (int w, int h) Size(int w, int h, float scale = 1, int fps = 30) => RecordOptions.ScaledSize(new RECT(0, 0, w, h), scale, fps);
        foreach (var (w, h) in new[] { (1920, 1080), (3840, 2160), (3840, 2400), (5120, 1440), (2160, 3840), (4096, 2304) })
            if (Size(w, h) != (w, h)) throw new InvalidOperationException($"{w}×{h} 녹화 크기가 바뀌었어요.");
        if (Size(3840, 2160, fps: 60) != (3840, 2160) || Size(5120, 1440, fps: 60) != (5120, 1440))
            throw new InvalidOperationException("60프레임 녹화 크기가 바뀌었어요.");
        foreach (int fps in VideoPlanner.FpsOptions)
        foreach (var (w, h) in new[] { (5120, 2160), (5120, 2880), (2880, 5120), (7680, 4320), (12000, 1440) })
        {
            var (fw, fh) = Size(w, h, fps: fps);
            int max = RecordOptions.MaxVideoBlocks(fps);
            if (fw % 2 != 0 || fh % 2 != 0 || (fw + 15) / 16 * ((fh + 15) / 16) > max ||
                (long)fw * fh < 0.95 * max * 256 || Math.Abs(fw / (double)fh * h / w - 1) > 0.005)
                throw new InvalidOperationException($"{w}×{h}을 줄인 크기 {fw}×{fh}이 맞지 않아요.");
        }
        if (Size(5120, 2160, 0.5f) != (2560, 1080) || RecordOptions.ScaledSize(new RECT(0, 0, 5120, 2160), 1) != (5120, 2160))
            throw new InvalidOperationException("줄일 필요가 없는 녹화 크기가 바뀌었어요.");
    }

    static void VerifyMp4(string path, AudioTimeline? timeline, int width = 256, int height = 144)
    {
        using var frame = new GdiSurface(width, height);
        new Span<byte>(frame.Bits, frame.Stride * frame.Height).Clear();
        using (var sink = new Mp4Sink(path, frame.Width, frame.Height,
            new RecordOptions { Fps = 25, BitrateBps = 500_000 }, timeline))
        {
            for (int i = 0; i < 15; i++)
                if (sink.AddFrame(frame, i * 40) != FrameResult.Added)
                    throw new InvalidOperationException("MP4 영상 프레임을 쓸 수 없어요.");
            sink.Finish(600);
        }
        var data = File.ReadAllBytes(path).AsSpan();
        if (data.IndexOf("avc1"u8) < 0 || (data.IndexOf("mp4a"u8) >= 0) != (timeline != null))
            throw new InvalidOperationException("MP4 영상 또는 AAC 트랙 구성이 맞지 않아요.");
    }

    static string Probe(string name, Func<nint> open, uint flags)
    {
        nint client = 0, capture = 0;
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset);
        try
        {
            client = open();
            MF.Check(Wasapi.Initialize(client, flags | Wasapi.AutoConvertPcm, Mp4Audio.Rate), name + " 초기화");
            if ((flags & Wasapi.EventCallback) != 0)
                MF.Check(Wasapi.SetEvent(client, ready.SafeWaitHandle.DangerousGetHandle()), name + " 이벤트 연결");
            MF.Check(Wasapi.GetCapture(client, &capture), name + " 캡처 연결");
            return $"PASS: {name} 장치 열기 및 초기화";
        }
        catch (Exception ex)
        {
            return $"미확인: {name} · {ex.Message}";
        }
        finally
        {
            MF.Release(ref capture);
            MF.Release(ref client);
        }
    }
}
