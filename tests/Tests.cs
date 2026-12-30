using System; using System.IO; using System.Linq; using KdC1;
class PtyPort : IPort {
    readonly System.IO.Ports.SerialPort p;
    public PtyPort(string n) { p = new System.IO.Ports.SerialPort(n, 9600) { DtrEnable = true, RtsEnable = true }; p.Open(); }
    public byte[] Read(int max, int ms) { var b = new byte[max]; p.ReadTimeout = ms; int g = 0; try { g = p.Read(b, 0, max); } catch (TimeoutException) { } Array.Resize(ref b, g); return b; }
    public void Write(byte b) { p.Write(new[] { b }, 0, 1); }
    public void Purge() { p.DiscardInBuffer(); }
    public void Dispose() { p.Dispose(); }
}
static class T {
    static void Eq(object a, object b, string n) { if (!Equals(a, b)) { Console.WriteLine("FAIL " + n + ": " + a + " != " + b); Environment.Exit(1); } }
    static void Main(string[] a) {
        if (a[0] == "codec") {
            var img = new RadioImage(File.ReadAllBytes(a[1]));
            Eq(img.LooksValid(), true, "valid");
            string all = string.Join(" ", Enumerable.Range(0, 16).Select(n => { var c = img.GetChannel(n); return Channel.FormatFreq(c.Rx) + "/" + Tone.Format(c.TxTone) + (c.High ? "H" : "L") + (c.Wide ? "W" : "N"); }));
            Console.WriteLine(all);
            var same = new RadioImage(img.Data);
            for (int n = 0; n < 16; n++) same.SetChannel(n, img.GetChannel(n));
            same.SetSettings(img.GetSettings());
            Eq(same.DiffBlocks(img).Count, 0, "roundtrip");
            for (int n = 0; n < 16; n++) { // кодирование без Raw даёт те же частоты, тоны, флаги
                var c = img.GetChannel(n); var raw = c.Raw; c.Raw = null; var e = c.Encode();
                Eq(BitConverter.ToString(e, 0, 14), BitConverter.ToString(raw, 0, 14), "encode " + n); }
            foreach (string s in new[] { "88.5", "254.1", "D023N", "D754I", "D777N", "нет" }) Eq(Tone.Format(Tone.Parse(s)), s, "tone");
            Eq(Channel.ParseFreq("446,00625"), 44600625, "freq");
            foreach (string s in new[] { "D089N", "D1", "D", "x", "88.55", "5" }) { bool t = false; try { Tone.Parse(s); } catch (UserError) { t = true; } Eq(t, true, "bad tone " + s); }
            foreach (string s in new[] { "144.5", "446.00001", "", "abc" }) { bool t = false; try { Channel.ParseFreq(s); } catch (UserError) { t = true; } Eq(t, true, "bad freq " + s); }
        } else {
            var p = new Programmer(new[] { a[1] }) { Log = Console.WriteLine, OpenPort = n => new PtyPort(n), ConnectSeconds = a[0] == "fail" ? 4 : 25, ConfirmUnknown = i => { Console.WriteLine("unknown " + i); return true; } };
            try {
                p.Program(img => { for (int n = 0; n < 16; n++) img.SetChannel(n, new Channel { Empty = false, Rx = 44600625, Tx = 44600625 }); }, a[2]);
                Eq(new RadioImage(File.ReadAllBytes(p.BackupPath)).LooksValid(), true, "backup");
            } catch (Exception e) when (a[0] == "fail") { Console.WriteLine("Диагноз: " + e.Message); return; }
        }
        Console.WriteLine("OK");
    }
}
