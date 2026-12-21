using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

// WinMM delivers PCM16 directly; the microphone is only open during a dictation.
internal static class Microphone
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format
    {
        public ushort tag, channels;
        public uint rate, bytesPerSecond;
        public ushort align, bits, extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public IntPtr data;
        public uint length, recorded;
        public IntPtr user;
        public uint flags, loops;
        public IntPtr next, reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Caps
    {
        public ushort manufacturer, product;
        public uint version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name;
        public uint formats;
        public ushort channels, reserved;
    }

    [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveInGetDevCapsW(UIntPtr id, out Caps caps, int size);
    [DllImport("winmm.dll")] static extern uint waveInOpen(out IntPtr device, uint id, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern uint waveInAddBuffer(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern uint waveInStart(IntPtr device);
    [DllImport("winmm.dll")] static extern uint waveInReset(IntPtr device);
    [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern uint waveInClose(IntPtr device);

    public static Dictionary<string, string> Devices()
    {
        var devices = new Dictionary<string, string> { ["-1"] = "По умолчанию в Windows" };
        for (uint i = 0; i < waveInGetNumDevs(); i++)
            if (waveInGetDevCapsW((UIntPtr)i, out var caps, Marshal.SizeOf<Caps>()) == 0)
                devices[i.ToString()] = caps.name;
        return devices;
    }

    static void Check(uint code)
    {
        if (code != 0) throw new InvalidOperationException("Микрофон недоступен. Проверь устройство и разрешения Windows. Код " + code);
    }

    public static void Capture(int id, WaitHandle stop, Action<byte[]> send)
    {
        var format = new Format { tag=1, channels=1, rate=16000, bytesPerSecond=32000, align=2, bits=16 };
        using var ready = new AutoResetEvent(false);
        Check(waveInOpen(out var device, unchecked((uint)id), ref format, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000));
        const int bytes = 3200;
        int size = Marshal.SizeOf<Header>();
        var buffers = new IntPtr[8];
        int prepared = 0, index = 0;
        try
        {
            for (int i=0; i<buffers.Length; i++)
            {
                var ptr = buffers[i] = Marshal.AllocHGlobal(size+bytes);
                Marshal.StructureToPtr(new Header { data = ptr+size, length=bytes }, ptr, false);
                Check(waveInPrepareHeader(device, ptr, size));
                prepared++;
                Check(waveInAddBuffer(device, ptr, size));
            }
            Check(waveInStart(device));
            var events = new[] {stop,ready};
            while (true)
            {
                int signal = WaitHandle.WaitAny(events, 4000);
                if (signal == WaitHandle.WaitTimeout) throw new InvalidOperationException("Микрофон перестал передавать звук.");
                bool last = signal == 0;
                if (last) Check(waveInReset(device));
                for (int i=0; i<buffers.Length; i++)
                {
                    var ptr = buffers[index];
                    var h = Marshal.PtrToStructure<Header>(ptr);
                    if ((h.flags & 1) == 0) break;
                    if (h.recorded > 0)
                    {
                        var block = new byte[h.recorded];
                        Marshal.Copy(h.data, block, 0, block.Length);
                        send(block);
                    }
                    if (!last) Check(waveInAddBuffer(device, ptr, size));
                    index = (index+1)%buffers.Length;
                }
                if (last) return;
            }
        }
        finally
        {
            waveInReset(device);
            for (int i=0; i<buffers.Length; i++)
                if (i>=prepared || waveInUnprepareHeader(device,buffers[i],size)==0)
                    Marshal.FreeHGlobal(buffers[i]);
            waveInClose(device);
        }
    }
}
