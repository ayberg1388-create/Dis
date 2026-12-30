using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("WLN KD-C1 Прошивальщик")]
[assembly: AssemblyProduct("WLN KD-C1 Прошивальщик")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace KdC1
{
    static class Entry
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    public class MainForm : Form
    {
        static readonly string[] Tones = ("нет 67.0 69.3 71.9 74.4 77.0 79.7 82.5 85.4 88.5 91.5 94.8 97.4 100.0 103.5 107.2 110.9 114.8 118.8 123.0 127.3 " +
            "131.8 136.5 141.3 146.2 151.4 156.7 162.2 167.9 173.8 179.9 186.2 192.8 203.5 210.7 218.1 225.7 233.6 241.8 250.3 D023N D025N D026N D031N D032N D043N D047N").Split(' ');

        readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WLN KD-C1");
        readonly ComboBox port = Drop(330), preset = Drop(230), tone = new ComboBox { Width = 110 }, power = Drop(190), band = Drop(190);
        readonly TextBox freq = new TextBox { Width = 140 };
        readonly RadioButton all16 = new RadioButton { Text = "Все 16 каналов (волна одна при любом положении ручки)", AutoSize = true, Checked = true };
        readonly RadioButton oneCh = new RadioButton { Text = "Только канал №", AutoSize = true };
        readonly NumericUpDown chNo = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 1, Width = 55 };
        readonly DataGridView grid = new DataGridView();
        readonly ComboBox[] sets = new ComboBox[7];
        readonly Label status = new Label { Dock = DockStyle.Fill, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 8, 0) };
        readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Fill };
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.White };
        readonly Button cancel = new Button { Text = "Стоп", AutoSize = true, Enabled = false };
        readonly List<Control> busyOff = new List<Control>();
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        Button writeAll, saveFile;
        Channel[] loaded;
        Programmer job;
        bool scanning, filling;

        static ComboBox Drop(int w) { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = w }; }

        Button Btn(string text, Action a)
        {
            var b = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 3, 6, 3) };
            b.Click += delegate { try { a(); } catch (UserError e) { Warn(e.Message); } catch (Exception e) { Warn("Ошибка: " + e.Message); } };
            busyOff.Add(b);
            return b;
        }

        static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 3, 3) }; }

        static FlowLayoutPanel Row(params Control[] c)
        {
            var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0), WrapContents = true };
            p.Controls.AddRange(c);
            return p;
        }

        public MainForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9.75f);
            Text = "WLN KD-C1 Прошивальщик 1.0";
            ClientSize = new Size(860, 700);
            MinimumSize = new Size(760, 640);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
            Controls.Add(root);

            root.Controls.Add(Row(Lbl("Кабель:"), port, Btn("Обновить", ScanPorts), Btn("Проверить связь", CheckLink)), 0, 0);
            root.Controls.Add(tabs, 0, 1);
            tabs.TabPages.Add(OneWaveTab());
            tabs.TabPages.Add(ChannelsTab());
            tabs.TabPages.Add(HelpTab());
            status.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            root.Controls.Add(status, 0, 2);
            var pr = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            pr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pr.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pr.Controls.Add(bar, 0, 0); pr.Controls.Add(cancel, 1, 0);
            root.Controls.Add(pr, 0, 3);
            root.Controls.Add(log, 0, 4);
            cancel.Click += delegate { if (job != null) { job.Cancel = true; cancel.Enabled = false; } };
            busyOff.Add(port); busyOff.Add(tabs);
            Say("Вставьте кабель в компьютер и рацию, включите рацию.", Color.FromArgb(225, 236, 250));
            ResumeLayout(true);

            LoadPrefs();
            Shown += delegate { ScanPorts(); };
            FormClosing += (s, e) =>
            {
                if (job != null) { e.Cancel = true; Warn("Идёт обмен с рацией. Нажмите «Стоп» и дождитесь остановки."); }
                else SavePrefs();
            };
        }

        // ---------- вкладки ----------
        TabPage OneWaveTab()
        {
            preset.Items.Add("Своя частота");
            for (int i = 0; i < 16; i++) preset.Items.Add("PMR " + (i + 1) + "  –  " + Channel.FormatFreq(44600625 + i * 1250));
            for (int i = 0; i < 69; i++) preset.Items.Add("LPD " + (i + 1) + "  –  " + Channel.FormatFreq(43307500 + i * 2500));
            preset.SelectedIndexChanged += delegate
            {
                if (filling || preset.SelectedIndex <= 0) return;
                string s = preset.Text;
                filling = true; freq.Text = s.Substring(s.LastIndexOf(' ') + 1); filling = false;
            };
            freq.TextChanged += delegate { if (!filling) MatchPreset(); };
            tone.Items.AddRange(Tones); tone.Text = "нет";
            power.Items.AddRange(new object[] { "Низкая", "Высокая" });
            band.Items.AddRange(new object[] { "Узкая 12.5 кГц (PMR)", "Широкая 25 кГц" });
            power.SelectedIndex = 0; band.SelectedIndex = 0; preset.SelectedIndex = 1;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(10), AutoScroll = true };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Action<string, Control> add = (l, c) => { t.Controls.Add(Lbl(l)); t.Controls.Add(c); };
            add("Готовая волна:", preset);
            add("Частота, МГц:", freq);
            add("Субтон (CTCSS/DCS):", Row(tone, Lbl("у всех раций должен быть одинаковый; проще всего «нет»")));
            add("Мощность:", power);
            add("Полоса:", band);
            add("Куда записать:", all16);
            add("", Row(oneCh, chNo));
            var go = Btn("ПРОШИТЬ РАЦИЮ", FlashOneWave);
            go.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            go.BackColor = Color.FromArgb(46, 140, 70); go.ForeColor = Color.White; go.FlatStyle = FlatStyle.Flat;
            add("", Row(go, Btn("Взять волну с другой рации (канал № выше)", TakeWave)));
            add("", Lbl("Следующая рация: переставьте штекер, включите её и снова нажмите «ПРОШИТЬ»."));
            t.Controls.Add(new Label { AutoSize = true });
            return Page("Одна волна", t);
        }

        TabPage ChannelsTab()
        {
            grid.Dock = DockStyle.Fill;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.BackgroundColor = Color.White;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            grid.Columns.Add("n", "№"); grid.Columns[0].ReadOnly = true; grid.Columns[0].FillWeight = 35;
            grid.Columns.Add("rx", "Приём, МГц"); grid.Columns.Add("tx", "Передача, МГц");
            grid.Columns.Add("rt", "Субтон приёма"); grid.Columns.Add("tt", "Субтон передачи");
            grid.Columns.Add(Combo("Мощность", "Низкая", "Высокая"));
            grid.Columns.Add(Combo("Полоса", "Узкая", "Широкая"));
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Скан", FillWeight = 50 });
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            for (int i = 0; i < 16; i++) grid.Rows.Add((i + 1).ToString(), "", "", "", "", "Низкая", "Узкая", true);
            // приём и передача совпадали - меняем их вместе, чтобы канал не «разъехался»
            string before = null;
            grid.CellBeginEdit += (o, e) => { if (e.ColumnIndex == 1) before = Convert.ToString(grid[1, e.RowIndex].Value); };
            grid.CellEndEdit += (o, e) =>
            {
                if (e.ColumnIndex == 1 && Convert.ToString(grid[2, e.RowIndex].Value) == before) grid[2, e.RowIndex].Value = grid[1, e.RowIndex].Value;
            };
            grid.DataError += (s, e) => { e.ThrowException = false; };

            writeAll = Btn("Записать в рацию", WriteGrid); saveFile = Btn("Сохранить файл…", SaveFile);
            var buttons = Row(Btn("Считать с рации", ReadGrid), writeAll, Btn("Открыть файл…", OpenFile), saveFile);

            string[] names = { "Шумодав", "Лимит передачи", "Голос", "Экономия", "Писк", "VOX", "Чувств. VOX" };
            var onoff = new[] { "Выкл", "Вкл" };
            string[][] vals = { Range(0, 9), new string[41], new[] { "Выкл", "Китайский", "Английский" }, onoff, onoff, onoff, Range(0, 16) };
            for (int i = 0; i <= 40; i++) vals[1][i] = i == 0 ? "Выкл" : i * 15 + " с";
            var sp = Row();
            sp.Dock = DockStyle.Fill;
            for (int i = 0; i < 7; i++)
            {
                sets[i] = Drop(i == 2 ? 115 : 100);
                sets[i].Items.Add("не менять"); sets[i].Items.AddRange(vals[i]); sets[i].SelectedIndex = 0;
                var cell = Row(new Label { Text = names[i], AutoSize = true }, sets[i]);
                cell.FlowDirection = FlowDirection.TopDown; cell.WrapContents = false;
                sp.Controls.Add(cell);
            }
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(buttons, 0, 0);
            t.Controls.Add(Lbl("Пустая частота приёма – канал выключен. Пустая передача – как приём, «нет» – только приём."), 0, 1);
            t.Controls.Add(grid, 0, 2); t.Controls.Add(sp, 0, 3);
            writeAll.Enabled = saveFile.Enabled = false;
            return Page("Все каналы и настройки", t);
        }

        static string[] Range(int a, int b) { var r = new string[b - a + 1]; for (int i = a; i <= b; i++) r[i - a] = i.ToString(); return r; }

        static DataGridViewComboBoxColumn Combo(string h, params string[] v)
        {
            var c = new DataGridViewComboBoxColumn { HeaderText = h, FlatStyle = FlatStyle.Flat };
            c.Items.AddRange(v);
            return c;
        }

        TabPage HelpTab()
        {
            var b = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BackColor = Color.White, BorderStyle = BorderStyle.None };
            b.Text = string.Join("\r\n", new[] {
                "КАК ПРОШИТЬ",
                "1. Закройте заводскую программу: она занимает порт.",
                "2. Вставьте USB-кабель для программирования (двухштырьковый, тип Kenwood/Baofeng) в компьютер.",
                "3. Выключите рацию, вставьте штекер до упора, включите рацию.",
                "4. На вкладке «Одна волна» выберите частоту и нажмите «ПРОШИТЬ РАЦИЮ».",
                "5. Дождитесь зелёной надписи «ГОТОВО». Для следующей рации повторите с теми же настройками.",
                "",
                "РАЦИИ НЕ СЛЫШАТ ДРУГ ДРУГА",
                "У всех должны совпадать частота, субтон и полоса. Прошейте каждую одной и той же волной с субтоном «нет».",
                "",
                "РАЦИЯ МОЛЧИТ",
                "Чаще всего штекер не дожат. Корпус рации иногда не даёт ему войти: нажмите сильнее.",
                "Зарядный шнур не подходит: нужен кабель для программирования.",
                "",
                "КАБЕЛЬ НЕ ВИДЕН ИЛИ ДРАЙВЕР НЕ РАБОТАЕТ",
                "Откройте «Диспетчер устройств» → «Порты (COM и LPT)».",
                "• CH340 / CH341: установите драйвер CH341SER с сайта производителя wch-ic.com.",
                "• PL2303 «PHASED OUT» или жёлтый знак: в кабеле старый чип, новый драйвер его блокирует. Правой кнопкой по устройству →",
                "  «Обновить драйвер» → «Найти на этом компьютере» → «Выбрать из списка» → более старая версия.",
                "  Если старой версии нет, проще взять кабель на CH340 или FTDI.",
                "",
                "КОПИИ ПАМЯТИ",
                "Перед каждой записью прежняя память сохраняется в папку «Документы\\WLN KD-C1». Чтобы вернуть каналы:",
                "«Все каналы и настройки» → «Открыть файл…» → «Записать в рацию».",
                "",
                "Разрешённые частоты и мощность зависят от страны: проверьте правила у себя. Обычно без лицензии доступны",
                "PMR446 и LPD433, но с малой мощностью; «Высокая» мощность этой рации, как правило, превышает лимит." });
            return Page("Помощь", b);
        }

        static TabPage Page(string t, Control c) { var p = new TabPage(t) { UseVisualStyleBackColor = true, Padding = new Padding(6) }; p.Controls.Add(c); return p; }

        // ---------- порты и состояние ----------
        void ScanPorts()
        {
            if (scanning) return;
            scanning = true;
            string keep = port.SelectedIndex > 0 ? ((PortItem)port.SelectedItem).Name : null;
            var th = new Thread(() =>
            {
                var warn = new List<string>();
                var l = new List<PortItem>();
                try { l = PortFinder.Scan(warn); } catch (Exception e) { warn.Add(e.Message); }
                Ui(() =>
                {
                    scanning = false;
                    port.Items.Clear(); port.Items.Add("Авто – найти рацию самостоятельно");
                    foreach (var p in l) port.Items.Add(p);
                    port.SelectedIndex = Math.Max(0, l.FindIndex(p => p.Name == keep) + 1);
                    AddLog(l.Count == 0 ? "Кабель не найден." : "Портов найдено: " + l.Count);
                    foreach (string w in warn) AddLog(w);
                    if (job != null) return;
                    if (warn.Count > 0) Say(warn[0], Color.FromArgb(255, 224, 178));
                    else if (l.Count == 0) Say("Кабель не найден. Вставьте его и нажмите «Обновить».", Color.FromArgb(255, 224, 178));
                });
            }) { IsBackground = true };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
        }

        void Ui(Action a) { try { if (IsHandleCreated) BeginInvoke(a); } catch (InvalidOperationException) { } }
        void Say(string t, Color c) { status.Text = t; status.BackColor = c; }
        void AddLog(string t) { log.AppendText(DateTime.Now.ToString("HH:mm:ss  ") + t + "\r\n"); }
        void Warn(string t) { MessageBox.Show(this, t, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        void Run(string what, Func<Programmer, string> work, Action done)
        {
            if (job != null) return;
            bool auto = port.SelectedIndex <= 0;
            string chosen = auto ? null : ((PortItem)port.SelectedItem).Name;
            var p = job = new Programmer(new string[0]);
            foreach (var c in busyOff) c.Enabled = false;
            cancel.Enabled = true; bar.Value = 0;
            Say(what + "… Не вынимайте штекер.", Color.FromArgb(255, 245, 190));
            new Thread(() =>
            {
                string msg; bool ok = false;
                try
                {
                    // кабель могли вставить уже после запуска программы
                    var list = auto ? PortFinder.Candidates(PortFinder.Scan(new List<string>())) : new List<string> { chosen };
                    bool stop = p.Cancel;
                    p = new Programmer(list) { Cancel = stop, OpenPort = n => new Win32Port(n) };
                    p.Log = s => Ui(() => AddLog(s));
                    p.Progress = v => Ui(() => bar.Value = Math.Max(0, Math.Min(100, v)));
                    p.ConfirmUnknown = id => (bool)Invoke((Func<bool>)(() => MessageBox.Show(this,
                        "Рация отвечает как KD-C1, но код модели незнаком: " + id + ".\nВозможно, это новая версия. Продолжить? Копия памяти будет сохранена.",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));
                    Invoke((Action)(() => { if (job.Cancel) p.Cancel = true; job = p; }));
                    msg = work(p); ok = true;
                }
                catch (OperationCanceledException) { msg = "Остановлено."; }
                catch (Exception e) { msg = e is UserError || e is LinkLost ? e.Message : "Ошибка: " + e.Message; }
                Ui(() =>
                {
                    job = null;
                    foreach (var c in busyOff) c.Enabled = true;
                    writeAll.Enabled = saveFile.Enabled = loaded != null;
                    cancel.Enabled = false;
                    if (ok) { bar.Value = 100; if (done != null) done(); } else bar.Value = 0;
                    AddLog(msg.Replace("\n", " "));
                    Say(msg, ok ? Color.FromArgb(190, 235, 195) : Color.FromArgb(255, 205, 205));
                    if (ok) System.Media.SystemSounds.Asterisk.Play(); else System.Media.SystemSounds.Hand.Play();
                });
            }) { IsBackground = true }.Start();
        }

        // ---------- действия ----------
        void CheckLink() { Run("Проверяю связь", p => "Связь есть: " + p.Check(), null); }

        void FlashOneWave()
        {
            int f = Channel.ParseFreq(freq.Text);
            ushort tn = Tone.Parse(tone.Text);
            bool hi = power.SelectedIndex == 1, wide = band.SelectedIndex == 1, all = all16.Checked;
            int only = (int)chNo.Value - 1;
            SavePrefs();
            string where = all ? "все 16 каналов" : "канал " + (only + 1);
            Run("Прошиваю", p =>
            {
                p.Program(img =>
                {
                    for (int n = 0; n < 16; n++)
                        if (all || n == only)
                            img.SetChannel(n, new Channel { Empty = false, Rx = f, Tx = f, RxTone = tn, TxTone = tn, High = hi, Wide = wide });
                }, dir);
                return "ГОТОВО. " + Channel.FormatFreq(f) + " МГц, субтон " + Tone.Format(tn) + ", " + where + ". Можно брать следующую рацию.";
            }, null);
        }

        void TakeWave()
        {
            int n = (int)chNo.Value - 1;
            RadioImage img = null;
            Run("Считываю волну", p =>
            {
                img = p.Read();
                var c = img.GetChannel(n);
                if (c.Empty) throw new UserError("Канал " + (n + 1) + " в этой рации пуст. Выберите другой номер.");
                if (c.Rx != c.Tx || Tone.Format(c.RxTone) != Tone.Format(c.TxTone))
                    throw new UserError("На канале " + (n + 1) + " приём и передача разные. Используйте вкладку «Все каналы и настройки».");
                return "Волна взята с канала " + (n + 1) + ". Подключите другую рацию и нажмите «ПРОШИТЬ».";
            }, () =>
            {
                var c = img.GetChannel(n);
                freq.Text = Channel.FormatFreq(c.Rx); tone.Text = Tone.Format(c.TxTone);
                power.SelectedIndex = c.High ? 1 : 0; band.SelectedIndex = c.Wide ? 1 : 0;
                Fill(img);
            });
        }

        void ReadGrid()
        {
            RadioImage img = null;
            Run("Считываю", p => { img = p.Read(); return "Память считана."; }, () => Fill(img));
        }

        void WriteGrid()
        {
            var ch = FromGrid(); var s = FromSets();
            Run("Записываю", p =>
            {
                p.Program(img => { for (int n = 0; n < 16; n++) img.SetChannel(n, ch[n]); img.SetSettings(s); }, dir);
                return "ГОТОВО. Каналы и настройки записаны и проверены.";
            }, null);
        }

        void OpenFile()
        {
            using (var d = new OpenFileDialog { Filter = "Копия памяти (*.img)|*.img|Все файлы|*.*", InitialDirectory = Directory.Exists(dir) ? dir : null })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var img = new RadioImage(File.ReadAllBytes(d.FileName));
                if (!img.LooksValid()) throw new UserError("Этот файл не похож на копию памяти KD-C1.");
                Fill(img);
                Say("Файл открыт. Нажмите «Записать в рацию».", Color.FromArgb(225, 236, 250));
            }
        }

        RadioImage fileBase;
        void SaveFile()
        {
            var ch = FromGrid(); var s = FromSets();
            using (var d = new SaveFileDialog { Filter = "Копия памяти (*.img)|*.img", FileName = "KD-C1.img" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var img = new RadioImage(fileBase.Data);
                for (int n = 0; n < 16; n++) img.SetChannel(n, ch[n]);
                img.SetSettings(s);
                File.WriteAllBytes(d.FileName, img.ToFile());
            }
        }

        void Fill(RadioImage img)
        {
            fileBase = img;
            loaded = new Channel[16];
            for (int n = 0; n < 16; n++)
            {
                var c = loaded[n] = img.GetChannel(n);
                var r = grid.Rows[n].Cells;
                r[1].Value = c.Empty ? "" : Channel.FormatFreq(c.Rx);
                r[2].Value = c.Empty ? "" : c.Tx < 0 ? "нет" : Channel.FormatFreq(c.Tx);
                r[3].Value = c.Empty ? "" : Tone.Format(c.RxTone);
                r[4].Value = c.Empty ? "" : Tone.Format(c.TxTone);
                r[5].Value = c.High ? "Высокая" : "Низкая";
                r[6].Value = c.Wide ? "Широкая" : "Узкая";
                r[7].Value = c.Scan;
            }
            var s = img.GetSettings();
            int[] v = { s.Squelch, s.Timeout, s.Voice, s.Save, s.Beep, s.Vox, s.VoxGain };
            for (int i = 0; i < 7; i++) sets[i].SelectedIndex = v[i] + 1;
            writeAll.Enabled = saveFile.Enabled = true;
        }

        Channel[] FromGrid()
        {
            grid.EndEdit();
            var res = new Channel[16];
            for (int n = 0; n < 16; n++)
            {
                var r = grid.Rows[n].Cells;
                Func<int, string> cell = i => (Convert.ToString(r[i].Value) ?? "").Trim();
                var c = res[n] = new Channel { Raw = loaded[n].Raw, Scan = Convert.ToBoolean(r[7].Value) };
                if (cell(1) == "") continue;
                try
                {
                    c.Empty = false;
                    c.Rx = Channel.ParseFreq(cell(1));
                    c.Tx = cell(2) == "" ? c.Rx : cell(2).ToLowerInvariant() == "нет" ? -1 : Channel.ParseFreq(cell(2));
                    c.RxTone = Tone.Parse(cell(3)); c.TxTone = Tone.Parse(cell(4));
                    c.High = cell(5) == "Высокая"; c.Wide = cell(6) == "Широкая";
                }
                catch (UserError e) { throw new UserError("Канал " + (n + 1) + ". " + e.Message); }
            }
            return res;
        }

        Settings FromSets()
        {
            Func<int, int> v = i => sets[i].SelectedIndex - 1;
            return new Settings { Squelch = v(0), Timeout = v(1), Voice = v(2), Save = v(3), Beep = v(4), Vox = v(5), VoxGain = v(6) };
        }

        void MatchPreset()
        {
            filling = true;
            string f = freq.Text.Trim().Replace(',', '.');
            int hit = 0;
            for (int i = 1; i < preset.Items.Count && f.Length >= 7; i++)
                if (preset.Items[i].ToString().EndsWith(" " + f.PadRight(9, '0'))) hit = i;
            preset.SelectedIndex = hit;
            filling = false;
        }

        // ---------- запоминание последней волны ----------
        string PrefsPath { get { return Path.Combine(dir, "последняя-волна.txt"); } }

        void SavePrefs()
        {
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllLines(PrefsPath, new[] { freq.Text, tone.Text, power.SelectedIndex.ToString(), band.SelectedIndex.ToString(), all16.Checked ? "0" : chNo.Value.ToString() });
            }
            catch { }
        }

        void LoadPrefs()
        {
            try
            {
                var l = File.ReadAllLines(PrefsPath);
                Channel.ParseFreq(l[0]); Tone.Parse(l[1]);
                freq.Text = l[0]; tone.Text = l[1];
                power.SelectedIndex = int.Parse(l[2]); band.SelectedIndex = int.Parse(l[3]);
                if (l[4] != "0") { oneCh.Checked = true; chNo.Value = int.Parse(l[4]); }
            }
            catch { }
        }
    }
}
