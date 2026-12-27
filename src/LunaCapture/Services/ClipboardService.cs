using LunaCapture.Graphics;
using LunaCapture.Interop;

namespace LunaCapture.Services;

internal static unsafe class ClipboardService
{
    internal const int MaxObjectBytes = 64 * 1024 * 1024;
    static readonly uint ObjectFormat = User32.RegisterClipboardFormatW("LunaCapture.EditableObjects.v1");
    static readonly uint PngFormat = User32.RegisterClipboardFormatW("PNG");
    const uint CF_BITMAP = 2, CF_DIBV5 = 17;
    public static bool HasObjects => ObjectFormat != 0 && User32.IsClipboardFormatAvailable(ObjectFormat) != 0;
    /// <summary>
    /// 파일 자체를 클립보드에 넣는다 (탐색기에서 Ctrl+C 한 것과 같음).
    /// 메신저·디스코드·슬랙 등에 Ctrl+V 하면 GIF 파일이 그대로 첨부된다.
    /// </summary>
    public static bool SetFile(nint owner, string path, bool preserveObjects = false)
    {
        byte[]? objects = preserveObjects ? GetObjects(owner) : null;
        if (preserveObjects && HasObjects && objects == null) return false;
        // DROPFILES 헤더(20바이트) + 유니코드 경로 + 이중 널
        const int headerSize = 20;
        int bytes = headerSize + (path.Length + 2) * 2;
        nint mem = Kernel32.GlobalAlloc(Win.GMEM_MOVEABLE | 0x0040 /* GMEM_ZEROINIT */, (nuint)bytes);
        if (mem == 0) return false;

        byte* p = (byte*)Kernel32.GlobalLock(mem);
        if (p == null) { Kernel32.GlobalFree(mem); return false; }
        *(uint*)p = headerSize;   // pFiles
        *(int*)(p + 16) = 1;      // fWide
        char* dst = (char*)(p + headerSize);
        for (int i = 0; i < path.Length; i++) dst[i] = path[i];
        Kernel32.GlobalUnlock(mem);

        return SetData(owner, Win.CF_HDROP, mem, objects);
    }

    public static bool SetText(nint owner, string text)
    {
        nint mem = Kernel32.GlobalAlloc(Win.GMEM_MOVEABLE | 0x0040 /* GMEM_ZEROINIT */, (nuint)((text.Length + 1) * 2));
        if (mem == 0) return false;
        char* dst = (char*)Kernel32.GlobalLock(mem);
        if (dst == null) { Kernel32.GlobalFree(mem); return false; }
        text.CopyTo(new Span<char>(dst, text.Length));
        Kernel32.GlobalUnlock(mem);
        return SetData(owner, 13 /* CF_UNICODETEXT */, mem);
    }

    static nint Copy(ReadOnlySpan<byte> bytes)
    {
        nint mem = Kernel32.GlobalAlloc(Win.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (mem == 0) return 0;
        void* p = Kernel32.GlobalLock(mem);
        if (p == null) { Kernel32.GlobalFree(mem); return 0; }
        bytes.CopyTo(new Span<byte>(p, bytes.Length));
        Kernel32.GlobalUnlock(mem);
        return mem;
    }

    static bool SetData(nint owner, uint format, nint mem, byte[]? objects = null) => SetData(owner, [(format, mem)], objects);

    /// <summary>앞에 있는 형식부터 넣는다. 넘긴 메모리는 실패해도 여기서 정리한다.</summary>
    static bool SetData(nint owner, List<(uint Format, nint Memory)> data, byte[]? objects = null)
    {
        static void Release(uint format, nint memory)
        {
            if (memory == 0) return;
            if (format == CF_BITMAP) Gdi32.DeleteObject(memory); else Kernel32.GlobalFree(memory);
        }
        void Free() { foreach (var (format, memory) in data) Release(format, memory); }
        if (data.Exists(d => d.Memory == 0)) { Free(); return false; }
        if (objects != null)
        {
            if (ObjectFormat == 0 || objects.Length > MaxObjectBytes) { Free(); return false; }
            nint objectMemory = Kernel32.GlobalAlloc(Win.GMEM_MOVEABLE, (nuint)(objects.Length + 4));
            byte* destination = objectMemory == 0 ? null : (byte*)Kernel32.GlobalLock(objectMemory);
            if (destination == null) { if (objectMemory != 0) Kernel32.GlobalFree(objectMemory); Free(); return false; }
            *(int*)destination = objects.Length;
            objects.CopyTo(new Span<byte>(destination + 4, objects.Length));
            Kernel32.GlobalUnlock(objectMemory);
            data.Add((ObjectFormat, objectMemory));
        }
        for (int i = 0; i < 10; i++)
        {
            if (User32.OpenClipboard(owner) != 0)
            {
                bool ok = User32.EmptyClipboard() != 0;
                if (!ok) Free();
                else
                {
                    foreach (var (format, memory) in data)
                        if (User32.SetClipboardData(format, memory) == 0) { Release(format, memory); ok = false; }
                }
                User32.CloseClipboard();
                return ok;
            }
            Thread.Sleep(20);
        }
        Free();
        return false;
    }

    public static byte[]? GetObjects(nint owner)
    {
        if (!HasObjects) return null;
        bool opened = false;
        for (int i = 0; i < 10; i++)
        {
            if (User32.OpenClipboard(owner) != 0) { opened = true; break; }
            Thread.Sleep(20);
        }
        if (!opened) return null;
        try
        {
            nint memory = User32.GetClipboardData(ObjectFormat);
            if (memory == 0 || Kernel32.GlobalSize(memory) < 4) return null;
            byte* data = (byte*)Kernel32.GlobalLock(memory);
            if (data == null) return null;
            try
            {
                int length = *(int*)data;
                if (length <= 0 || length > MaxObjectBytes || (ulong)length + 4 > (ulong)Kernel32.GlobalSize(memory)) return null;
                return new ReadOnlySpan<byte>(data + 4, length).ToArray();
            }
            finally { Kernel32.GlobalUnlock(memory); }
        }
        finally { User32.CloseClipboard(); }
    }

    /// <summary>이미지를 클립보드에 넣는다. 형식은 <see cref="SetObjectImage"/> 참고.</summary>
    public static bool SetImage(nint owner, PixelImage img, bool preserveObjects = false)
    {
        byte[]? objects = preserveObjects ? GetObjects(owner) : null;
        if (preserveObjects && HasObjects && objects == null) return false;
        return SetObjectImage(owner, img, objects);
    }

    /// <summary>
    /// 불투명한 이미지는 CF_DIB만 넣는다. 투명한 이미지는 PNG와 CF_DIBV5에 투명도를 남기고,
    /// 투명도를 모르는 프로그램이 읽는 CF_DIB와 CF_BITMAP은 흰색 위에 합친다. 그대로 두면 배경이 검게 붙는다.
    /// </summary>
    public static bool SetObjectImage(nint owner, PixelImage img, byte[]? objects)
    {
        var data = new List<(uint, nint)>();
        bool transparent = img.HasTransparency();
        if (transparent)
        {
            // PNG를 만들지 못해도 나머지 형식으로 붙여넣을 수 있다.
            try
            {
                using var png = new MemoryStream();
                PngEncoder.Write(img, png);
                nint memory = PngFormat == 0 ? 0 : Copy(png.GetBuffer().AsSpan(0, (int)png.Length));
                if (memory != 0) data.Add((PngFormat, memory));
            }
            catch (Exception ex) { Log.Error(ex); }
        }
        nint dib = Dib(img, alpha: false, onWhite: transparent);
        data.Add((Win.CF_DIB, dib));
        if (transparent)
        {
            data.Add((CF_DIBV5, Dib(img, alpha: true)));
            // 비워 두면 Windows가 CF_DIBV5에서 투명도를 버리고 CF_BITMAP을 만들어 배경이 검게 된다.
            nint bitmap = dib == 0 ? 0 : Bitmap(dib);
            if (bitmap != 0) data.Add((CF_BITMAP, bitmap));
        }

        // 다른 프로그램이 클립보드를 잡고 있을 수 있어 SetData가 몇 번 재시도한다.
        return SetData(owner, data, objects);
    }

    static nint Bitmap(nint dib)
    {
        byte* p = (byte*)Kernel32.GlobalLock(dib);
        nint screen = User32.GetDC(0);
        try { return Gdi32.CreateDIBitmap(screen, (BITMAPINFOHEADER*)p, 4 /* CBM_INIT */, p + sizeof(BITMAPINFOHEADER), (BITMAPINFOHEADER*)p, 0); }
        finally { User32.ReleaseDC(0, screen); Kernel32.GlobalUnlock(dib); }
    }

    /// <summary>32bpp bottom-up DIB (가장 호환성 좋음). alpha면 투명도 자리를 밝힌 V5 헤더를 쓴다.</summary>
    internal static nint Dib(PixelImage img, bool alpha, bool onWhite = false)
    {
        int headerSize = alpha ? 124 /* BITMAPV5HEADER */ : sizeof(BITMAPINFOHEADER);
        int pixelBytes = img.Stride * img.Height;
        nint mem = Kernel32.GlobalAlloc(Win.GMEM_MOVEABLE | 0x0040 /* GMEM_ZEROINIT */, (nuint)(headerSize + pixelBytes));
        if (mem == 0) return 0;

        byte* p = (byte*)Kernel32.GlobalLock(mem);
        if (p == null) { Kernel32.GlobalFree(mem); return 0; }
        *(BITMAPINFOHEADER*)p = new BITMAPINFOHEADER
        {
            biSize = (uint)headerSize,
            biWidth = img.Width,
            biHeight = img.Height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = alpha ? 3u /* BI_BITFIELDS */ : 0,
            biSizeImage = (uint)pixelBytes,
        };
        if (alpha)
        {
            *(uint*)(p + 40) = 0x00FF0000;
            *(uint*)(p + 44) = 0x0000FF00;
            *(uint*)(p + 48) = 0x000000FF;
            *(uint*)(p + 52) = 0xFF000000;
            *(uint*)(p + 56) = 0x73524742; // LCS_sRGB
            *(uint*)(p + 108) = 4;         // LCS_GM_IMAGES
        }
        fixed (byte* src = img.Bgra)
        {
            byte* dst = p + headerSize;
            for (int y = 0; y < img.Height; y++)
                Buffer.MemoryCopy(src + (img.Height - 1 - y) * img.Stride, dst + y * img.Stride, img.Stride, img.Stride);
            if (onWhite)
                for (byte* d = dst, end = dst + pixelBytes; d < end; d += 4)
                {
                    int a = d[3];
                    if (a == 255) continue;
                    for (int c = 0; c < 3; c++) d[c] = (byte)((d[c] * a + 255 * (255 - a) + 127) / 255);
                    d[3] = 255;
                }
        }
        Kernel32.GlobalUnlock(mem);
        return mem;
    }

    public static bool CanPaste => HasObjects || User32.IsClipboardFormatAvailable(Win.CF_HDROP) != 0 ||
        User32.IsClipboardFormatAvailable(Win.CF_DIB) != 0 || User32.IsClipboardFormatAvailable(CF_DIBV5) != 0;

    // WM_DROPFILES의 핸들만 DragFinish로 해제한다. 클립보드 핸들은 Windows가 소유한다.
    public static string[] FilePaths(nint drop)
    {
        if (drop == 0) return [];
        uint count = Shell32.DragQueryFileW(drop, uint.MaxValue, null, 0);
        var paths = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            uint length = Shell32.DragQueryFileW(drop, i, null, 0);
            if (length is 0 or > 32767) continue;
            fixed (char* buffer = new char[length + 1])
                if (Shell32.DragQueryFileW(drop, i, buffer, length + 1) == length)
                    paths.Add(new string(buffer, 0, (int)length));
        }
        return paths.ToArray();
    }

    public static string[] GetFiles(nint owner)
    {
        if (User32.IsClipboardFormatAvailable(Win.CF_HDROP) == 0 || User32.OpenClipboard(owner) == 0) return [];
        try { return FilePaths(User32.GetClipboardData(Win.CF_HDROP)); }
        finally { User32.CloseClipboard(); }
    }

    /// <summary>클립보드의 그림을 읽는다 (24/32bpp DIB). 그림이 없거나 읽을 수 없으면 null.</summary>
    public static PixelImage? GetImage(nint owner) => ReadImage(owner, false, out _);

    public static (int Width, int Height)? GetImageSize(nint owner)
    {
        ReadImage(owner, true, out var dimensions);
        return dimensions;
    }

    static PixelImage? ReadImage(nint owner, bool sizeOnly, out (int Width, int Height)? dimensions)
    {
        dimensions = null;
        uint format = User32.IsClipboardFormatAvailable(CF_DIBV5) != 0 ? CF_DIBV5
            : User32.IsClipboardFormatAvailable(Win.CF_DIB) != 0 ? Win.CF_DIB : 0;
        if (format == 0) return null;

        for (int i = 0; User32.OpenClipboard(owner) == 0; i++)
        {
            if (i >= 9) return null;
            Thread.Sleep(20);
        }
        try
        {
            nint h = User32.GetClipboardData(format);
            if (h == 0) return null;
            byte* p = (byte*)Kernel32.GlobalLock(h);
            if (p == null) return null;
            try { return ParseDib(p, (long)Kernel32.GlobalSize(h), sizeOnly, out dimensions); }
            finally { Kernel32.GlobalUnlock(h); }
        }
        catch (Exception ex) { Log.Error(ex); return null; }
        finally { User32.CloseClipboard(); }
    }

    internal static PixelImage? ParseDib(byte* p, long size, bool sizeOnly, out (int Width, int Height)? dimensions)
    {
        dimensions = null;
        if (size < 40) return null;
        uint hdr = *(uint*)p;
        if (hdr < 40 || hdr > size) return null;
        int w = *(int*)(p + 4), hRaw = *(int*)(p + 8);
        int bpp = *(ushort*)(p + 14);
        uint compression = *(uint*)(p + 16), clrUsed = *(uint*)(p + 32);
        if (w <= 0 || hRaw == 0 || (bpp != 32 && bpp != 24) || (compression != 0 && compression != 3)) return null;
        if ((long)w * Math.Abs((long)hRaw) > Editor.ObjectTransfer.MaxImagePixels) return null;
        int h = Math.Abs(hRaw);
        bool topDown = hRaw < 0;
        // BI_BITFIELDS면 색 마스크 12바이트가 헤더 뒤에 붙을 수 있다: 기본 헤더(40바이트)면 항상,
        // 큰 헤더(V4/V5)도 Windows가 변환해 넣은 경우엔 헤더 안 마스크를 한 번 더 붙인다 → 같은 값이면 건너뛴다
        bool masksFollow = compression == 3 && (hdr == 40 ||
            (hdr >= 52 && size >= (long)hdr + 12 && *(uint*)(p + hdr) == *(uint*)(p + 40) && *(uint*)(p + hdr + 4) == *(uint*)(p + 44) && *(uint*)(p + hdr + 8) == *(uint*)(p + 48)));
        long offset = (long)hdr + (masksFollow ? 12 : 0) + (long)clrUsed * 4;
        int stride = ((w * bpp / 8) + 3) & ~3;
        if (offset + (long)stride * h > size) return null;

        dimensions = (w, h);
        if (sizeOnly) return null;
        var img = new PixelImage(w, h);
        bool anyAlpha = false;
        fixed (byte* dst = img.Bgra)
        {
            for (int y = 0; y < h; y++)
            {
                byte* s = p + offset + (long)(topDown ? y : h - 1 - y) * stride;
                byte* d = dst + y * img.Stride;
                if (bpp == 32)
                {
                    Buffer.MemoryCopy(s, d, img.Stride, img.Stride);
                    for (int x = 0; x < w && !anyAlpha; x++) anyAlpha = d[x * 4 + 3] != 0;
                }
                else
                {
                    for (int x = 0; x < w; x++)
                    {
                        d[x * 4] = s[x * 3]; d[x * 4 + 1] = s[x * 3 + 1]; d[x * 4 + 2] = s[x * 3 + 2]; d[x * 4 + 3] = 255;
                    }
                }
            }
            // 알파를 안 쓰는 프로그램이 많다 (전부 0) → 불투명으로
            if (bpp == 32 && !anyAlpha)
                for (int i = 3; i < img.Bgra.Length; i += 4) dst[i] = 255;
        }
        return img;
    }
}
