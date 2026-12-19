using System.Runtime.InteropServices;
using Flamoris.Capture.Core;

namespace Flamoris.Capture.Windows;

// Process-tree render loopback only. Never fall back to a microphone or endpoint mix.
// Packet QPC positions use the same 100 ns time base as the recorded frames.
public sealed class ProcessAudio
{
    public const int Rate = 48000;
    private const int Stride = 4;
    private readonly MemoryStream pcm = new();
    private ProcessAudio() { }

    internal static ProcessAudio FromPcm(ReadOnlySpan<byte> samples)
    {
        if (samples.Length % Stride != 0 || samples.Length > Rate * Stride * 901)
            throw new CaptureFault("invalid_request");
        var data = new ProcessAudio();
        data.pcm.Write(samples);
        return data;
    }

    public byte[] Slice(double startMs, int count)
    {
        if (!double.IsFinite(startMs) || startMs < 0 || startMs > ObservationWorkspace.MaximumDurationMs + 1000 ||
            count is < 1 or > Rate * 10) throw new CaptureFault("invalid_request");
        int offset = checked((int)Math.Round(startMs * Rate / 1000) * Stride);
        var output = new byte[count * Stride];
        int available = (int)Math.Min(output.Length, pcm.Length - offset);
        if (available > 0) Buffer.BlockCopy(pcm.GetBuffer(), offset, output, 0, available);
        return output;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Wave
    {
        public ushort Format, Channels;
        public uint Samples, Bytes;
        public ushort Align, Bits, Extra;
    }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public int Size;
        [FieldOffset(16)] public nint Data;
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOperation
    {
        [PreserveSig] int GetActivateResult(out int status, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }
    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompletion
    {
        [PreserveSig] int ActivateCompleted(IOperation operation);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Completion : ICompletion
    {
        internal readonly TaskCompletionSource<object> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActivateCompleted(IOperation operation)
        {
            try
            {
                Check(operation.GetActivateResult(out int status, out var client));
                Check(status);
                Result.TrySetResult(client);
            }
            catch (Exception e) { Result.TrySetException(e); }
            return 0;
        }
    }
    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, ref Variant parameters,
        ICompletion completion, out IOperation operation);

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long periodicity, ref Wave wave, nint session);
        void GetBufferSize();
        void GetStreamLatency();
        void GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        void Reset();
        void SetEventHandle();
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IReader reader);
    }
    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IReader
    {
        [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    private static IClient Open(uint pid, CancellationToken token)
    {
        if (pid == 0 || IntPtr.Size != 8) throw new CaptureFault("audio_unavailable");
        var args = new Variant { Type = 65, Size = 12, Data = Marshal.AllocCoTaskMem(12) };
        try
        {
            Marshal.Copy(new[] { 1, checked((int)pid), 0 }, 0, args.Data, 3);
            var handler = new Completion();
            var iid = typeof(IClient).GUID;
            Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, ref args, handler, out var operation));
            try { return (IClient)handler.Result.Task.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult(); }
            finally { GC.KeepAlive(operation); }
        }
        finally { Marshal.FreeCoTaskMem(args.Data); }
    }

    public static ProcessAudio Record(uint pid, long origin, Task done, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new ProcessAudio();
        var client = Open(pid, token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (done.IsCompleted) throw new CaptureFault("audio_unavailable");
            var wave = new Wave { Format = 1, Channels = 2, Samples = Rate, Bytes = Rate * Stride, Align = Stride, Bits = 16 };
            Check(client.Initialize(0, 0x20000 | 0x80000000, 2000000, 0, ref wave, 0));
            var iid = typeof(IReader).GUID;
            Check(client.GetService(ref iid, out var reader));
            try
            {
                Check(client.Start());
                try
                {
                    while (!done.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        Check(reader.GetNextPacketSize(out uint next));
                        if (next == 0) { token.WaitHandle.WaitOne(5); continue; }
                        Check(reader.GetBuffer(out var data, out uint frames, out uint flags, out _, out ulong qpc));
                        try
                        {
                            if (frames > Rate || (flags & 4) != 0) throw new CaptureFault("audio_timestamp");
                            var offset = (long)Math.Round(((long)qpc - origin) * (double)Rate / TimeSpan.TicksPerSecond);
                            if (offset < 0) continue;
                            if (offset + frames > Rate * 901L) throw new CaptureFault("resource_limit");
                            var bytes = new byte[frames * Stride];
                            if ((flags & 2) == 0) Marshal.Copy(data, bytes, 0, bytes.Length);
                            result.pcm.Position = offset * Stride;
                            result.pcm.Write(bytes);
                        }
                        finally { Check(reader.ReleaseBuffer(frames)); }
                    }
                }
                finally { client.Stop(); }
            }
            finally { Marshal.ReleaseComObject(reader); }
        }
        finally { Marshal.ReleaseComObject(client); }
        token.ThrowIfCancellationRequested();
        return result;
    }
}
