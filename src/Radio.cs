// Обмен с рацией. Протокол - по открытому драйверу CHIRP (retevis_rt22.py),
// поверх него: повторы, продолжение с места сбоя, двойное чтение и проверка записи.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace KdC1
{
    public class LinkLost : Exception { public LinkLost(string m) : base(m) { } }

    public interface IPort : IDisposable
    {
        byte[] Read(int max, int ms);   // пусто, если за ms ничего не пришло
        void Write(byte b);
        void Purge();
    }

    public class Programmer
    {
        const byte Ack = 0x06;
        static readonly byte[] MagicStd = Encoding.ASCII.GetBytes("PROGRGS");
        static readonly byte[] MagicT = Encoding.ASCII.GetBytes("TUOGRGS"); // KD-C1T

        public Action<string> Log = delegate { };
        public Action<int> Progress = delegate { };
        /// Вызывается, если рация ответила по протоколу, но её код модели неизвестен.
        public Func<string, bool> ConfirmUnknown = delegate { return false; };
        public volatile bool Cancel;
        public Func<string, IPort> OpenPort;
        public int ConnectSeconds = 25;
        public string PortUsed { get; private set; }
        public bool IsT { get; private set; }
        public string BackupPath { get; private set; }

        readonly List<string> ports;
        IPort sp;
        byte[] ident;
        bool sawEcho, sawGarbage, unknownOk;
        string openError;

        public Programmer(IEnumerable<string> candidates) { ports = new List<string>(candidates); }

        // ---------- байты ----------
        void Send(params byte[] data)
        {
            // Рация не успевает принимать сплошной поток - шлём побайтно с паузой
            foreach (byte b in data) { Thread.Sleep(5); sp.Write(b); }
        }

        byte[] Recv(int n, int ms)
        {
            var buf = new byte[n];
            int got = 0;
            var t = Stopwatch.StartNew();
            while (got < n)
            {
                int left = ms - (int)t.ElapsedMilliseconds;
                if (left <= 0) break;
                var part = sp.Read(n - got, left);
                part.CopyTo(buf, got);
                got += part.Length;
            }
            Array.Resize(ref buf, got);
            return buf;
        }

        bool RecvIs(byte want, int ms) { var r = Recv(1, ms); return r.Length == 1 && r[0] == want; }

        void CheckCancel() { if (Cancel) throw new OperationCanceledException(); }

        // ---------- соединение ----------
        void Close(bool sayBye)
        {
            var p = sp; sp = null;
            if (p == null) return;
            try { if (sayBye) { p.Write((byte)'E'); Thread.Sleep(100); } } catch { }
            try { p.Dispose(); } catch { }
        }

        bool Open(string name)
        {
            try
            {
                sp = OpenPort(name);
                Thread.Sleep(250); // часть кабелей питается от DTR/RTS
                return true;
            }
            catch (UnauthorizedAccessException) { openError = name + " занят другой программой. Закройте заводскую программу, CHIRP и т. п."; }
            catch (Exception e) { openError = name + " не открывается: " + e.Message; }
            Close(false);
            return false;
        }

        bool TryEnter(bool tVariant)
        {
            sp.Purge();
            byte[] magic = tVariant ? MagicT : MagicStd;
            Send(magic);
            var seen = new List<byte>();
            bool acked = false;
            for (int i = 0; i < 24 && !acked; i++)
            {
                var b = Recv(1, 350);
                if (b.Length == 0) break;
                if (b[0] == Ack) acked = true; else seen.Add(b[0]);
            }
            if (!acked)
            {
                if (Encoding.ASCII.GetString(seen.ToArray()).Contains(Encoding.ASCII.GetString(magic))) sawEcho = true;
                else if (seen.Count > 0) sawGarbage = true;
                return false;
            }
            Send(0x02);
            var id = Recv(8, 600);
            if (id.Length < 8) { sawGarbage = true; return false; }
            Send(Ack);
            bool ok = RecvIs(Ack, 400);
            if (!tVariant)
            {
                if (!ok) return false;
                Send(0x07);
                if (!RecvIs(0x4E, 600)) return false;
            }
            if (!Known(id, tVariant) && !unknownOk)
            {
                // Возможна помеха: принимаем незнакомый код, только если он повторился
                if (ident == null || !Same(ident, id)) { ident = id; return false; }
                if (!ConfirmUnknown(BitConverter.ToString(id)))
                    throw new UserError("Остановлено: рация с неизвестным кодом " + BitConverter.ToString(id) + ".");
                unknownOk = true;
            }
            ident = id;
            IsT = tVariant;
            return true;
        }

        static bool Same(byte[] a, byte[] b) { return BitConverter.ToString(a) == BitConverter.ToString(b); }

        static bool Known(byte[] id, bool t)
        {
            string h = BitConverter.ToString(id);
            if (h.Contains("50-33-32-30-37-33")) return true;           // P32073
            if (t) return h.StartsWith("00-00-00-00-00-00-F8");
            return h.Contains("50-33-00-00-00-33") || h.Contains("50-33-32-30-37-21") // P3...3, P3207!
                || h == "00-00-00-00-00-00-F8-FF" || h.Contains("FF-FF-F8-FF");
        }

        public void Connect()
        {
            Close(true);
            if (ports.Count == 0)
                throw new UserError("Не найден USB-кабель для программирования.\nВставьте кабель в компьютер. Если он вставлен - не установлен драйвер (см. вкладку «Помощь»).");
            sawEcho = sawGarbage = false; openError = null;
            var list = PortUsed != null ? new List<string> { PortUsed } : ports;
            var t = Stopwatch.StartNew();
            bool hinted = false, everOpened = false;
            for (int pass = 0; pass == 0 || t.Elapsed.TotalSeconds < ConnectSeconds; pass++)
            {
                foreach (string name in list)
                {
                    CheckCancel();
                    if (!Open(name)) continue;
                    everOpened = true;
                    try
                    {
                        for (int k = 0; k < 3; k++)
                        {
                            CheckCancel();
                            // после первого контакта вариант прошивки уже известен
                            bool tv = PortUsed != null ? IsT : (pass % 2 == 1 && k == 2);
                            if (TryEnter(tv))
                            {
                                if (PortUsed == null) Log("Рация найдена на " + name + (tv ? " (версия KD-C1T)" : ""));
                                PortUsed = name;
                                return;
                            }
                            sp.Write((byte)'E');
                            Thread.Sleep(300);
                        }
                    }
                    catch (OperationCanceledException) { Close(true); throw; }
                    catch (UserError) { Close(true); throw; }
                    catch (Exception e) { openError = name + ": " + e.Message; }
                    Close(true);
                }
                if (!hinted)
                {
                    hinted = true;
                    Log(everOpened ? "Рация пока не отвечает, продолжаю попытки. Выключите её, вставьте штекер до упора и включите."
                                   : openError);
                }
                if (!everOpened) Thread.Sleep(500);
            }
            throw new LinkLost(Diagnose(everOpened));
        }

        string Diagnose(bool opened)
        {
            if (!opened) return openError ?? "Порт не открывается.";
            if (sawEcho) return "Компьютер слышит сам себя: контакты штекера замкнуты.\nШтекер вставлен не до конца. Вдавите его в рацию до упора (корпус рации иногда мешает).";
            if (sawGarbage) return "Рация отвечает, но с искажениями: плохой контакт или садится аккумулятор.\nПротрите штекер, вставьте до упора, зарядите рацию.";
            return "Рация молчит. Проверьте по порядку:\n1) рация включена и заряжена;  2) штекер вставлен до упора;\n3) выбран порт именно этого кабеля;  4) это кабель для программирования, а не для зарядки.";
        }

        // ---------- блоки ----------
        byte[] ReadBlockOnce(int addr, int size)
        {
            Send((byte)'R', (byte)(addr >> 8), (byte)addr, (byte)size);
            var r = Recv(4 + size, 1000);
            if (r.Length != 4 + size || r[0] != 'W' || r[1] != (byte)(addr >> 8) || r[2] != (byte)addr || r[3] != size)
                throw new LinkLost("сбой чтения");
            Send(Ack);
            bool ok = RecvIs(Ack, 500);
            if (!ok && !IsT) throw new LinkLost("нет подтверждения чтения");
            var d = new byte[size];
            Array.Copy(r, 4, d, 0, size);
            return d;
        }

        // В протоколе нет контрольной суммы, поэтому верим только двум одинаковым чтениям подряд
        byte[] ReadBlock(int addr, int size)
        {
            byte[] prev = ReadBlockOnce(addr, size);
            for (int i = 0; i < 4; i++)
            {
                byte[] cur = ReadBlockOnce(addr, size);
                if (Same(prev, cur)) return cur;
                prev = cur;
            }
            throw new LinkLost("данные читаются по-разному");
        }

        void WriteBlock(int addr, byte[] img)
        {
            var f = new byte[4 + RadioImage.Block];
            f[0] = (byte)'W'; f[1] = (byte)(addr >> 8); f[2] = (byte)addr; f[3] = RadioImage.Block;
            Array.Copy(img, addr, f, 4, RadioImage.Block);
            sp.Purge();
            Send(f);
            if (!RecvIs(Ack, 1000)) throw new LinkLost("нет подтверждения записи");
        }

        /// Выполняет шаги по порядку; при обрыве переподключается и продолжает с того же шага.
        void Steps(int count, Action<int> step, int from, int to)
        {
            Connect();
            byte[] first = ident;
            int fails = 0;
            for (int i = 0; i < count; )
            {
                CheckCancel();
                try { step(i); i++; fails = 0; Progress(from + (to - from) * i / count); }
                catch (Exception e)
                {
                    if (!(e is LinkLost || e is IOException || e is TimeoutException || e is InvalidOperationException || e is UnauthorizedAccessException)) throw;
                    if (++fails > 6) throw new LinkLost("Связь постоянно обрывается (" + e.Message + ").\n" + "Проверьте контакт штекера и заряд рации, затем повторите.");
                    Log("Обрыв связи, продолжаю с того же места (" + fails + "/6)…");
                    Connect();
                    if (!Same(first, ident)) throw new UserError("Во время работы подключили другую рацию. Начните заново.");
                }
            }
            Close(true);
            Thread.Sleep(400); // рация перезапускается после выхода из режима
        }

        // ---------- операции ----------
        public string Check()
        {
            try { Connect(); return PortUsed + ", код модели " + BitConverter.ToString(ident) + (IsT ? " (KD-C1T)" : ""); }
            finally { Close(true); }
        }

        RadioImage ReadRange(int end, int from, int to)
        {
            const int bs = 0x40;
            var d = new byte[RadioImage.Size];
            Steps(end / bs, i => ReadBlock(i * bs, bs).CopyTo(d, i * bs), from, to);
            return new RadioImage(d);
        }

        public RadioImage Read()
        {
            try
            {
                Log("Читаю память рации…");
                var img = ReadRange(RadioImage.Size, 0, 100);
                if (!img.LooksValid()) Log("Внимание: содержимое памяти не похоже на обычную KD-C1.");
                return img;
            }
            finally { Close(true); }
        }

        /// Прочитать, сохранить копию, изменить, записать только изменившееся, перечитать и сверить.
        public RadioImage Program(Action<RadioImage> edit, string backupDir)
        {
            try
            {
                Log("1/3 Читаю текущую память…");
                var old = ReadRange(RadioImage.Size, 0, 40);
                if (unknownOk && !old.LooksValid())
                    throw new UserError("Это не KD-C1: память устроена иначе. Ничего не записано.");
                Directory.CreateDirectory(backupDir);
                BackupPath = Path.Combine(backupDir, "копия-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + ".img");
                File.WriteAllBytes(BackupPath, old.ToFile());
                Log("Прежняя память сохранена: " + BackupPath);

                var want = new RadioImage(old.Data);
                edit(want);
                if (IsT)
                    for (int n = 0; n < 16; n++)
                    {
                        var c = want.GetChannel(n);
                        if (!c.Empty && (c.Rx < 44600000 || c.Rx > 44620000 || c.Tx >= 0 && (c.Tx < 44600000 || c.Tx > 44620000)))
                            throw new UserError("Версия KD-C1T работает только на 446.0–446.2 МГц (канал " + (n + 1) + "). Ничего не записано.");
                    }
                var changed = want.DiffBlocks(old);
                if (changed.Count == 0) { Log("В рации уже стоят эти настройки, запись не нужна."); Progress(100); return want; }

                var todo = changed;
                for (int round = 1; round <= 3; round++)
                {
                    Log("2/3 Записываю (блоков: " + todo.Count + ")…");
                    var now = todo;
                    Steps(now.Count, i => WriteBlock(now[i], want.Data), 40, 70);
                    Log("3/3 Перечитываю и сверяю…");
                    var back = ReadRange(RadioImage.WriteEnd, 70, 100);
                    todo = changed.FindAll(a => !want.BlockEquals(back, a));
                    if (todo.Count == 0) { Log("Проверено: в рации записано ровно то, что нужно."); return want; }
                    Log("Не совпало блоков: " + todo.Count + ". Записываю их ещё раз.");
                }
                throw new LinkLost("Рация не сохранила данные после трёх попыток.\nЗарядите аккумулятор, проверьте штекер и повторите.");
            }
            finally { Close(true); }
        }
    }
}
