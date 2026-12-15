using System.Diagnostics;
using System.Runtime.InteropServices;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>The real clipboard. Writes need an owner window, or SetClipboardData fails.</summary>
public sealed class Win32Clipboard(Func<nint>? owner = null) : IClipboardAccess
{
    static readonly Dictionary<uint, string> Standard = new()
    {
        [1] = "CF_TEXT", [2] = "CF_BITMAP", [3] = "CF_METAFILEPICT", [7] = "CF_OEMTEXT", [8] = ClipboardFilter.Dib,
        [13] = ClipboardWriter.UnicodeText, [14] = "CF_ENHMETAFILE", [15] = ClipboardFilter.HDrop, [16] = "CF_LOCALE",
        [17] = ClipboardFilter.DibV5,
    };
    static readonly Dictionary<string, uint> ByName = Standard.ToDictionary(p => p.Value, p => p.Key);

    nint ownWindow;

    public uint SequenceNumber => Native.GetClipboardSequenceNumber();

    public bool TryOpen() => Native.OpenClipboard(0);

    public void Close() => Native.CloseClipboard();

    public IReadOnlySet<string> Formats()
    {
        var names = new HashSet<string>();
        var buffer = new char[256];
        for (var id = Native.EnumClipboardFormats(0); id != 0; id = Native.EnumClipboardFormats(id))
        {
            if (Standard.TryGetValue(id, out var known)) names.Add(known);
            else if (Native.GetClipboardFormatName(id, buffer, buffer.Length) is > 0 and var n) names.Add(new string(buffer, 0, n));
            else names.Add($"CF_{id}");
        }
        return names;
    }

    public IReadOnlyList<string> Files()
    {
        var drop = Native.GetClipboardData(Id(ClipboardFilter.HDrop));
        if (drop == 0) return [];
        var count = Native.DragQueryFile(drop, 0xFFFFFFFF, null, 0);
        var files = new List<string>((int)Math.Min(count, 64));
        for (uint i = 0; i < count; i++)
        {
            var length = Native.DragQueryFile(drop, i, null, 0);
            var buffer = new char[length + 1];
            Native.DragQueryFile(drop, i, buffer, length + 1);
            files.Add(new string(buffer, 0, (int)length));
        }
        return files;
    }

    public byte[]? Read(string format)
    {
        var handle = Native.GetClipboardData(Id(format));
        if (handle == 0) return null;
        var size = Native.GlobalSize(handle);
        var ptr = Native.GlobalLock(handle);
        if (ptr == 0) return null;
        try
        {
            var data = new byte[(int)Math.Min(size, int.MaxValue)];
            Marshal.Copy(ptr, data, 0, data.Length);
            return data;
        }
        finally { Native.GlobalUnlock(handle); }
    }

    public uint? ReadDword(string format) => Read(format) is { Length: >= 4 } b ? BitConverter.ToUInt32(b) : null;

    public string? OwnerProcess()
    {
        var hwnd = Native.GetClipboardOwner();
        if (hwnd == 0) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    public uint Write(IReadOnlyList<(string Format, byte[] Data)> items)
    {
        var window = owner?.Invoke() ?? OwnWindow();
        var opened = false;
        for (var i = 0; i < ClipboardListener.OpenTries && !(opened = Native.OpenClipboard(window)); i++) Thread.Sleep(30);
        if (!opened) return 0;
        try
        {
            Native.EmptyClipboard();
            foreach (var (format, data) in items)
            {
                var memory = Native.GlobalAlloc(Native.GmemMoveable, (nuint)Math.Max(1, data.Length));
                if (memory == 0) continue;
                var ptr = Native.GlobalLock(memory);
                Marshal.Copy(data, 0, ptr, data.Length);
                Native.GlobalUnlock(memory);
                // On success the clipboard owns the memory.
                if (Native.SetClipboardData(Id(format), memory) == 0) Native.GlobalFree(memory);
            }
        }
        finally { Native.CloseClipboard(); }
        return Native.GetClipboardSequenceNumber();
    }

    static uint Id(string format) => ByName.TryGetValue(format, out var id) ? id : Native.RegisterClipboardFormat(format);

    /// <summary>A message-only window to own writes when the app didn't give one (tests).</summary>
    nint OwnWindow()
    {
        if (ownWindow == 0) ownWindow = Native.CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
        return ownWindow;
    }
}
