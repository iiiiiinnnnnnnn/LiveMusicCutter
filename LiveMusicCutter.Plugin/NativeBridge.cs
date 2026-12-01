using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace LiveMusicCutter.Plugin;

public static class NativeBridge
{
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    public static unsafe nint Create(nint utf8Path, int delaySeconds, int flags, byte* errorBuffer, int errorCapacity)
    {
        try
        {
            string path = Marshal.PtrToStringUTF8(utf8Path) ?? "";
            var engine = new LiveEngine(path, delaySeconds, (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0);
            return GCHandle.ToIntPtr(GCHandle.Alloc(engine));
        }
        catch (Exception error)
        {
            // OBSはコンソールアプリではないため、例外をネイティブ側へ直接返す。
            if (errorBuffer != null && errorCapacity > 0)
            {
                var destination = new Span<byte>(errorBuffer, errorCapacity);
                Encoder encoder = Encoding.UTF8.GetEncoder();
                encoder.Convert(error.ToString().AsSpan(), destination[..^1], true,
                    out _, out int bytesUsed, out _);
                destination[bytesUsed] = 0;
            }
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    public static unsafe int Process(nint handle, float* left, float* right, int frames)
    {
        try
        {
            var engine = (LiveEngine)GCHandle.FromIntPtr(handle).Target!;
            engine.Process(new Span<float>(left, frames), new Span<float>(right, frames));
            return 1;
        }
        catch
        {
            new Span<float>(left, frames).Clear();
            new Span<float>(right, frames).Clear();
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    public static unsafe void GetDiagnostics(nint handle, byte* buffer, int capacity)
    {
        if (buffer == null || capacity <= 0) return;
        buffer[0] = 0;
        try
        {
            var engine = (LiveEngine)GCHandle.FromIntPtr(handle).Target!;
            string message = engine.GetDiagnostics();
            var destination = new Span<byte>(buffer, capacity);
            Encoder encoder = Encoding.UTF8.GetEncoder();
            encoder.Convert(message.AsSpan(), destination[..^1], true,
                out _, out int bytesUsed, out _);
            destination[bytesUsed] = 0;
        }
        catch
        {
            buffer[0] = 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void Destroy(nint handle)
    {
        try
        {
            GCHandle gcHandle = GCHandle.FromIntPtr(handle);
            ((LiveEngine)gcHandle.Target!).Dispose();
            gcHandle.Free();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
        }
    }
}
