// Образ памяти WLN KD-C1 (он же Retevis RT22): кодирование каналов и настроек.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace KdC1
{
    public class UserError : Exception { public UserError(string m) : base(m) { } }

    public class Tone
    {
        public const ushort None = 0xFFFF;

        public static ushort Parse(string s)
        {
            s = (s ?? "").Trim().ToUpperInvariant().Replace(',', '.');
            if (s == "" || s == "НЕТ" || s == "-") return None;
            if (s[0] == 'D')
            {
                char pol = s[s.Length - 1];
                string digits = s.Substring(1).TrimEnd('N', 'I', 'R');
                bool ok = digits.Length == 3 && s.Length <= 5;
                int code = 0;
                foreach (char c in digits) { if (c < '0' || c > '7') ok = false; else code = code * 8 + (c - '0'); }
                if (!ok || code == 0) throw new UserError("Неверный код DCS «" + s + "». Пример: D023N или D023I.");
                return (ushort)(0x2800 | code | ((pol == 'I' || pol == 'R') ? 0x8000 : 0));
            }
            decimal f;
            if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out f)
                || f < 60 || f > 260 || f * 10 != Math.Floor(f * 10))
                throw new UserError("Неверный субтон «" + s + "». Пример: 88.5 или D023N, либо «нет».");
            return (ushort)(f * 10);
        }

        public static string Format(ushort v)
        {
            if (v == 0xFFFF || v == 0) return "нет";
            if ((v & 0x2800) == 0x2800)
                return "D" + Convert.ToString(v & 0x1FF, 8).PadLeft(3, '0') + ((v & 0x8000) != 0 ? "I" : "N");
            return ((v & 0x3FFF) / 10m).ToString("0.0", CultureInfo.InvariantCulture);
        }
    }

    public class Channel
    {
        public bool Empty = true;
        public int Rx, Tx;              // в единицах 10 Гц; Tx = -1 - только приём
        public ushort RxTone = Tone.None, TxTone = Tone.None;
        public bool High, Wide, Scan = true;
        public byte[] Raw;              // исходные байты: неизменённый канал пишется как был

        bool Same(Channel o)
        {
            if (Empty || o.Empty) return Empty == o.Empty;
            return Rx == o.Rx && Tx == o.Tx && Tone.Format(RxTone) == Tone.Format(o.RxTone)
                && Tone.Format(TxTone) == Tone.Format(o.TxTone) && High == o.High && Wide == o.Wide;
        }

        static int Bcd(byte[] b, int o)
        {
            int v = 0;
            for (int i = 3; i >= 0; i--)
            {
                int hi = b[o + i] >> 4, lo = b[o + i] & 15;
                if (hi > 9 || lo > 9) return -1;
                v = v * 100 + hi * 10 + lo;
            }
            return v;
        }

        static void PutBcd(byte[] b, int o, int v)
        {
            for (int i = 0; i < 4; i++) { int d = v % 100; b[o + i] = (byte)((d / 10 << 4) | d % 10); v /= 100; }
        }

        public static Channel Decode(byte[] r)
        {
            var c = new Channel { Raw = (byte[])r.Clone() };
            int rx = Bcd(r, 0);
            if (rx <= 0) return c;
            c.Empty = false;
            c.Rx = rx;
            c.Tx = Bcd(r, 4);
            c.RxTone = BitConverter.ToUInt16(r, 8);
            c.TxTone = BitConverter.ToUInt16(r, 10);
            c.High = (r[13] & 0x20) != 0;
            c.Wide = (r[13] & 0x10) != 0;
            return c;
        }

        public byte[] Encode()
        {
            if (Raw != null && Decode(Raw).Same(this)) return (byte[])Raw.Clone();
            var r = new byte[16];
            if (Empty) { for (int i = 0; i < 16; i++) r[i] = 0xFF; return r; }
            PutBcd(r, 0, Rx);
            if (Tx < 0) for (int i = 4; i < 8; i++) r[i] = 0xFF; else PutBcd(r, 4, Tx);
            r[8] = (byte)RxTone; r[9] = (byte)(RxTone >> 8);
            r[10] = (byte)TxTone; r[11] = (byte)(TxTone >> 8);
            r[13] = (byte)((High ? 0x20 : 0) | (Wide ? 0x10 : 0));
            r[14] = 0x80;
            return r;
        }

        public static int ParseFreq(string s)
        {
            decimal f;
            s = (s ?? "").Trim().Replace(',', '.');
            if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out f))
                throw new UserError("Неверная частота «" + s + "». Пример: 446.00625");
            if (f < 400 || f > 520) throw new UserError("Частота " + s + " вне диапазона рации (400–520 МГц).");
            decimal hz = f * 1000000m;
            if (hz % 2500 != 0 && hz % 6250 != 0)
                throw new UserError("Частота " + s + " не попадает в шаг сетки (2.5 или 6.25 кГц). Проверьте цифры.");
            return (int)(hz / 10);
        }

        public static string FormatFreq(int v) { return (v / 100000m).ToString("0.00000", CultureInfo.InvariantCulture); }
    }

    /// Значение -1 означает «не менять».
    public class Settings
    {
        public int Squelch = -1, Timeout = -1, Voice = -1, Save = -1, Beep = -1, Vox = -1, VoxGain = -1;
    }

    public class RadioImage
    {
        public const int Size = 0x400, WriteEnd = 0x180, Block = 0x10;
        public readonly byte[] Data;

        public RadioImage(byte[] d)
        {
            if (d.Length < Size) throw new UserError("Файл слишком короткий: это не копия памяти KD-C1.");
            Data = new byte[Size];
            Array.Copy(d, Data, Size);
        }

        /// Похоже ли содержимое на память KD-C1 (а не мусор или другая модель).
        public bool LooksValid()
        {
            int used = 0;
            for (int n = 0; n < 16; n++)
            {
                byte b3 = Data[0x13 + n * 16];
                if (b3 == 0xFF || b3 == 0) continue;
                var c = GetChannel(n);
                if (c.Empty || c.Rx < 40000000 || c.Rx > 52000000) return false;
                used++;
            }
            return Data[0x134] <= 9 && (used > 0 || Data[0x130] <= 40);
        }

        public Channel GetChannel(int n)
        {
            var r = new byte[16];
            Array.Copy(Data, 0x10 + n * 16, r, 0, 16);
            var c = Channel.Decode(r);
            c.Scan = (Data[0x17E + n / 8] & (1 << n % 8)) != 0;
            return c;
        }

        public void SetChannel(int n, Channel c)
        {
            c.Encode().CopyTo(Data, 0x10 + n * 16);
            int bit = 1 << n % 8;
            if (c.Scan) Data[0x17E + n / 8] |= (byte)bit; else Data[0x17E + n / 8] &= (byte)~bit;
        }

        static int Get(byte v, int max) { return v <= max ? v : -1; }
        static void Put(ref byte b, int v) { if (v >= 0) b = (byte)v; }

        public Settings GetSettings()
        {
            return new Settings
            {
                Voice = Get((byte)(Data[0x12F] & 3), 2),
                Timeout = Get(Data[0x130], 40),
                Squelch = Get(Data[0x134], 9),
                Save = Get(Data[0x135], 1),
                Beep = Get(Data[0x136], 1),
                Vox = Get(Data[0x139], 1),
                VoxGain = Get(Data[0x13A], 16)
            };
        }

        public void SetSettings(Settings s)
        {
            // в части прошивок старшие биты этого байта заняты другим - сохраняем их
            if (s.Voice >= 0) Data[0x12F] = (byte)((Data[0x12F] & 0xFC) | s.Voice);
            Put(ref Data[0x130], s.Timeout);
            Put(ref Data[0x134], s.Squelch);
            Put(ref Data[0x135], s.Save);
            Put(ref Data[0x136], s.Beep);
            Put(ref Data[0x139], s.Vox);
            Put(ref Data[0x13A], s.VoxGain);
        }

        /// Файл в том же виде, что и классический образ CHIRP: 0x400 байт + имя модели.
        public byte[] ToFile()
        {
            var f = new byte[Size + 8];
            Data.CopyTo(f, 0);
            System.Text.Encoding.ASCII.GetBytes("KD-C1   ").CopyTo(f, Size);
            return f;
        }

        public List<int> DiffBlocks(RadioImage o)
        {
            var l = new List<int>();
            for (int a = 0; a < WriteEnd; a += Block)
                if (!BlockEquals(o, a)) l.Add(a);
            return l;
        }

        public bool BlockEquals(RadioImage o, int a)
        {
            for (int i = 0; i < Block; i++) if (Data[a + i] != o.Data[a + i]) return false;
            return true;
        }
    }
}
