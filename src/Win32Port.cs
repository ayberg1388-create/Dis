// COM-порт напрямую через Win32: без фонового потока событий SerialPort,
// который умеет уронить программу, если выдернуть USB-кабель.
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KdC1
{
    public class Win32Port : IPort
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Timeouts { public uint Interval, ReadMul, ReadConst, WriteMul, WriteConst; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetCommState(SafeFileHandle h, byte[] dcb);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetCommState(SafeFileHandle h, byte[] dcb);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool BuildCommDCB(string def, byte[] dcb);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetCommTimeouts(SafeFileHandle h, ref Timeouts t);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool PurgeComm(SafeFileHandle h, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] b, int n, out int got, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int put, IntPtr ov);

        readonly SafeFileHandle h;

        public Win32Port(string name)
        {
            h = CreateFile(@"\\.\" + name, 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int e = Marshal.GetLastWin32Error();
                if (e == 5 || e == 32) throw new UnauthorizedAccessException();
                throw new IOException(new Win32Exception(e).Message);
            }
            try
            {
                var dcb = new byte[28];
                dcb[0] = 28;
                Check(GetCommState(h, dcb));
                Check(BuildCommDCB("baud=9600 parity=N data=8 stop=1 xon=off odsr=off octs=off idsr=off dtr=on rts=on", dcb));
                Check(SetCommState(h, dcb));
                SetTimeout(500);
            }
            catch { h.Dispose(); throw; }
        }

        static void Check(bool ok) { if (!ok) throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message); }

        void SetTimeout(int ms)
        {
            // вернуть то, что пришло, сразу; иначе ждать до ms
            var t = new Timeouts { Interval = uint.MaxValue, ReadMul = uint.MaxValue, ReadConst = (uint)ms, WriteConst = 1500 };
            Check(SetCommTimeouts(h, ref t));
        }

        public byte[] Read(int max, int ms)
        {
            SetTimeout(Math.Max(1, ms));
            var b = new byte[max];
            int got;
            Check(ReadFile(h, b, max, out got, IntPtr.Zero));
            Array.Resize(ref b, got);
            return b;
        }

        public void Write(byte b)
        {
            int put;
            Check(WriteFile(h, new[] { b }, 1, out put, IntPtr.Zero));
            if (put != 1) throw new IOException("кабель не принимает данные");
        }

        public void Purge() { Check(PurgeComm(h, 0x0F)); }
        public void Dispose() { h.Dispose(); }
    }
}
