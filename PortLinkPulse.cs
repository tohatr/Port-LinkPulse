using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Port-Link Pulse - монитор соединения для двоих.
// Сервер сам шлёт udp пробы клиенту а клиент только отвечает.
// Клиенту порт открывать не нада: он первым шлёт пакет на твой порт и его роутер пускает ответы обратно.

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(18, 20, 26);
    public static readonly Color Card = Color.FromArgb(27, 30, 39);
    public static readonly Color CardHover = Color.FromArgb(36, 40, 52);
    public static readonly Color Border = Color.FromArgb(42, 46, 58);
    public static readonly Color Text = Color.FromArgb(236, 238, 243);
    public static readonly Color Muted = Color.FromArgb(137, 144, 160);
    public static readonly Color Accent = Color.FromArgb(70, 205, 165);
    public static readonly Color AccentDim = Color.FromArgb(30, 66, 62);
    public static readonly Color Good = Color.FromArgb(74, 222, 128);
    public static readonly Color Warn = Color.FromArgb(251, 191, 36);
    public static readonly Color Bad = Color.FromArgb(248, 113, 113);
}

static class Ui
{
    public static GraphicsPath Round(RectangleF r, float rad)
    {
        float d = rad * 2;
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillCard(Graphics g, Rectangle r, Color fill, Color border, float rad)
    {
        RectangleF rf = new RectangleF(r.Left + 0.5f, r.Top + 0.5f, r.Width - 1, r.Height - 1);
        using (GraphicsPath p = Round(rf, rad))
        using (SolidBrush b = new SolidBrush(fill))
        using (Pen pen = new Pen(border))
        {
            g.FillPath(b, p);
            g.DrawPath(pen, p);
        }
    }

    public static void Txt(Graphics g, string s, Font f, Color c, float x, float y)
    {
        using (SolidBrush b = new SolidBrush(c)) g.DrawString(s, f, b, x, y);
    }

    public static void DrawLogo(Graphics g, Rectangle r)
    {
        using (GraphicsPath p = Round(new RectangleF(r.Left, r.Top, r.Width, r.Height), r.Width * 0.28f))
        using (LinearGradientBrush b = new LinearGradientBrush(r, Color.FromArgb(90, 225, 185), Color.FromArgb(40, 150, 140), 45f))
            g.FillPath(b, p);
        float[] xs = { 0.14f, 0.34f, 0.45f, 0.58f, 0.69f, 0.76f, 0.88f };
        float[] ys = { 0.56f, 0.56f, 0.24f, 0.80f, 0.42f, 0.56f, 0.56f };
        PointF[] pts = new PointF[xs.Length];
        for (int i = 0; i < xs.Length; i++)
            pts[i] = new PointF(r.Left + xs[i] * r.Width, r.Top + ys[i] * r.Height);
        using (Pen pen = new Pen(Color.White, Math.Max(1.6f, r.Width * 0.07f)))
        {
            pen.LineJoin = LineJoin.Round;
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            g.DrawLines(pen, pts);
        }
    }
}

class Session
{
    public volatile bool Running = true;
    public Socket Sock;
    public volatile string Error;
}

class BufPanel : Panel
{
    public BufPanel()
    {
        this.DoubleBuffered = true;
        this.ResizeRedraw = true;
    }
}

class FlatButton : Control
{
    public Color Fill = Theme.Card;
    public Color FillHover = Theme.CardHover;
    public Color TextColor = Theme.Text;
    public bool Locked;
    bool hover;

    public FlatButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        BackColor = Theme.Bg;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (GraphicsPath p = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), 9))
        using (SolidBrush b = new SolidBrush(hover && !Locked ? FillHover : Fill))
            g.FillPath(b, p);
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, TextColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

class MainForm : Form
{
    const int MaxSamples = 120;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    FlatButton btnServer, btnClient, btnStart;
    TextBox tbAddr, tbPort;
    BufPanel view;
    System.Windows.Forms.Timer timer;
    Session session;
    bool serverMode = true;
    string savedAddr = "";

    Font fSmall = new Font("Segoe UI Semibold", 8f);
    Font fBody = new Font("Segoe UI", 9.5f);
    Font fBtn = new Font("Segoe UI Semibold", 9.5f);
    Font fTitle = new Font("Segoe UI Semibold", 17f);
    Font fBig = new Font("Segoe UI Light", 40f);
    Font fMid = new Font("Segoe UI Light", 22f);
    Font fUnit = new Font("Segoe UI", 12f);
    Font fTile = new Font("Segoe UI Semibold", 15f);
    Font fInput = new Font("Segoe UI", 11f);

    // состояние отображения
    string statusText = "";
    Color statusColor = Theme.Muted;
    string bigText = "-";
    Color bigColor = Theme.Muted;
    bool showUnit;
    string subText = "";
    string badge = "";
    Color badgeColor = Theme.Muted;
    string[] tileLabel = new string[4];
    string[] tileValue = new string[4];
    Color[] tileColor = new Color[4];

    readonly object lk = new object();
    List<double> samples = new List<double>();
    Dictionary<int, long> pending = new Dictionary<int, long>();
    EndPoint peer;
    int lastHeard;
    int clientProbes;
    int lastProbe;
    Stopwatch sw = Stopwatch.StartNew();

    static readonly Rectangle BoxAddr = new Rectangle(24, 146, 300, 38);
    static readonly Rectangle BoxPort = new Rectangle(336, 146, 96, 38);

    public MainForm()
    {
        Text = "Port-Link Pulse | ANTOG0";
        ClientSize = new Size(620, 600);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = fBody;
        DoubleBuffered = true;

        Bitmap bmp = new Bitmap(32, 32);
        using (Graphics ig = Graphics.FromImage(bmp))
        {
            ig.SmoothingMode = SmoothingMode.AntiAlias;
            Ui.DrawLogo(ig, new Rectangle(0, 0, 32, 32));
        }
        try { Icon = Icon.FromHandle(bmp.GetHicon()); } catch { }

        btnServer = new FlatButton();
        btnServer.Text = "Сервер";
        btnServer.Font = fBtn;
        btnServer.SetBounds(24, 76, 150, 34);
        btnServer.Click += delegate { if (session == null) SetMode(true); };

        btnClient = new FlatButton();
        btnClient.Text = "Клиент";
        btnClient.Font = fBtn;
        btnClient.SetBounds(182, 76, 170, 34);
        btnClient.Click += delegate { if (session == null) SetMode(false); };

        tbAddr = MakeBox(BoxAddr);
        tbPort = MakeBox(BoxPort);
        tbPort.Text = "25565";

        btnStart = new FlatButton();
        btnStart.Font = fBtn;
        btnStart.SetBounds(448, 146, 148, 38);
        btnStart.Click += delegate { if (session == null) StartSession(); else StopSession(); };
        StyleStartButton();

        view = new BufPanel();
        view.SetBounds(0, 226, 620, 374);
        view.BackColor = Theme.Bg;
        view.Paint += delegate(object o, PaintEventArgs e) { DrawView(e.Graphics, view.ClientSize); };

        Controls.AddRange(new Control[] { btnServer, btnClient, tbAddr, tbPort, btnStart, view });

        timer = new System.Windows.Forms.Timer();
        timer.Interval = 500;
        timer.Tick += delegate { OnTick(); };
        timer.Start();

        SetMode(true);
    }

    TextBox MakeBox(Rectangle box)
    {
        TextBox tb = new TextBox();
        tb.BorderStyle = BorderStyle.None;
        tb.BackColor = Theme.Card;
        tb.ForeColor = Theme.Text;
        tb.Font = fInput;
        tb.Left = box.Left + 12;
        tb.Width = box.Width - 24;
        tb.Top = box.Top + (box.Height - tb.Height) / 2;
        return tb;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int on = 1;
            DwmSetWindowAttribute(Handle, 20, ref on, 4);   // тёмный заголовок окна
            int cap = 0x001A1412;                            // цвет заголовка (Windows 11)
            DwmSetWindowAttribute(Handle, 35, ref cap, 4);
        }
        catch { }
    }

    void StyleStartButton()
    {
        if (session == null)
        {
            btnStart.Text = "Старт";
            btnStart.Fill = Theme.Accent;
            btnStart.FillHover = Color.FromArgb(105, 225, 190);
            btnStart.TextColor = Color.FromArgb(10, 28, 24);
        }
        else
        {
            btnStart.Text = "Стоп";
            btnStart.Fill = Color.FromArgb(214, 84, 84);
            btnStart.FillHover = Color.FromArgb(232, 105, 105);
            btnStart.TextColor = Color.White;
        }
        btnStart.Invalidate();
    }

    void SetMode(bool server)
    {
        if (!serverMode && tbAddr.Text != "не нужен") savedAddr = tbAddr.Text;
        serverMode = server;

        btnServer.Fill = server ? Theme.AccentDim : Theme.Card;
        btnServer.TextColor = server ? Theme.Accent : Theme.Muted;
        btnClient.Fill = !server ? Theme.AccentDim : Theme.Card;
        btnClient.TextColor = !server ? Theme.Accent : Theme.Muted;
        btnServer.Invalidate();
        btnClient.Invalidate();

        if (server)
        {
            tbAddr.Text = "не нужен";
            tbAddr.ReadOnly = true;
            tbAddr.ForeColor = Theme.Muted;
            tbAddr.TabStop = false;
        }
        else
        {
            tbAddr.Text = savedAddr;
            tbAddr.ReadOnly = false;
            tbAddr.ForeColor = Theme.Text;
            tbAddr.TabStop = true;
        }
        SetIdleView();
        Invalidate();
    }

    void SetStatus(string text, Color c)
    {
        if (statusText == text && statusColor == c) return;
        statusText = text;
        statusColor = c;
        Invalidate(new Rectangle(0, 190, ClientSize.Width, 32));
    }

    void SetIdleView()
    {
        bigText = "-";
        bigColor = Theme.Muted;
        showUnit = false;
        badge = "";
        if (serverMode)
        {
            subText = "Пинг до клиента, измеряется раз в секунду";
            tileLabel = new string[] { "СРЕДНИЙ", "ДЖИТТЕР", "ПОТЕРИ", "МИН / МАКС" };
            SetStatus("Остановлено. Нужен проброс UDP-порта на роутере и разрешение в брандмауэре", Theme.Muted);
        }
        else
        {
            subText = "Пинг измеряет сервер, у тебя он не показывается";
            tileLabel = new string[] { "ПРОБ ПОЛУЧЕНО", "ПОСЛЕДНЯЯ ПРОБА", "СЕРВЕР", "ПОРТ" };
            SetStatus("Остановлено. Введи IP сервера и порт", Theme.Muted);
        }
        for (int i = 0; i < 4; i++) { tileValue[i] = "-"; tileColor[i] = Theme.Text; }
        if (view != null) view.Invalidate();
    }

    void ResetStats()
    {
        lock (lk)
        {
            samples.Clear();
            pending.Clear();
            peer = null;
            clientProbes = 0;
            lastProbe = 0;
            lastHeard = 0;
        }
        SetIdleView();
    }

    void StartSession()
    {
        int port;
        if (!int.TryParse(tbPort.Text.Trim(), out port) || port < 1 || port > 65535)
        {
            MessageBox.Show("Неверный порт");
            return;
        }
        bool server = serverMode;
        string addr = tbAddr.Text.Trim();
        if (!server && addr.Length == 0)
        {
            MessageBox.Show("Введите IP сервера");
            return;
        }
        ResetStats();
        Session s = new Session();
        session = s;
        Thread t = new Thread(() =>
        {
            try
            {
                if (server) ServerLoop(s, port); else ClientLoop(s, addr, port);
            }
            catch (Exception ex)
            {
                if (s.Running) s.Error = ex.Message;
            }
        });
        t.IsBackground = true;
        t.Start();

        btnServer.Locked = true;
        btnClient.Locked = true;
        tbPort.ReadOnly = true;
        tbAddr.ReadOnly = true;
        StyleStartButton();
        SetStatus(server ? "Запущено. Ждём подключения клиента..." : "Запущено. Подключаемся к серверу...", Theme.Warn);
        Invalidate();
    }

    void StopSession()
    {
        Session s = session;
        session = null;
        if (s != null)
        {
            s.Running = false;
            try { if (s.Sock != null) s.Sock.Close(); } catch { }
        }
        btnServer.Locked = false;
        btnClient.Locked = false;
        tbPort.ReadOnly = false;
        tbAddr.ReadOnly = serverMode;
        StyleStartButton();
        SetIdleView();
        Invalidate();
    }

    static IPAddress Resolve(string host)
    {
        IPAddress ip;
        if (IPAddress.TryParse(host, out ip)) return ip;
        foreach (IPAddress a in Dns.GetHostAddresses(host))
            if (a.AddressFamily == AddressFamily.InterNetwork) return a;
        throw new Exception("Не удалось найти адрес " + host);
    }

    void AddSample(double v)
    {
        lock (lk)
        {
            samples.Add(v);
            if (samples.Count > MaxSamples) samples.RemoveAt(0);
        }
    }

    // ---------- Сервер ----------

    void ServerLoop(Session s, int port)
    {
        Socket sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            sock.Bind(new IPEndPoint(IPAddress.Any, port));
        }
        catch (Exception ex)
        {
            s.Error = "Не удалось занять UDP-порт " + port + ": " + ex.Message;
            return;
        }
        s.Sock = sock;

        Thread probe = new Thread(() => ProbeLoop(s, sock));
        probe.IsBackground = true;
        probe.Start();

        byte[] buf = new byte[64];
        while (s.Running)
        {
            EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try { n = sock.ReceiveFrom(buf, ref ep); }
            catch (SocketException) { if (!s.Running) break; continue; }
            catch (ObjectDisposedException) { break; }
            if (n < 1) continue;

            lock (lk)
            {
                if (buf[0] == (byte)'H' || buf[0] == (byte)'E')
                {
                    peer = ep;
                    lastHeard = Environment.TickCount;
                }
                if (buf[0] == (byte)'E' && n >= 5)
                {
                    int seq = BitConverter.ToInt32(buf, 1);
                    long t0;
                    if (pending.TryGetValue(seq, out t0))
                    {
                        pending.Remove(seq);
                        AddSample((sw.ElapsedTicks - t0) * 1000.0 / Stopwatch.Frequency);
                    }
                }
            }
        }
    }

    void ProbeLoop(Session s, Socket sock)
    {
        int seq = 0;
        while (s.Running)
        {
            Thread.Sleep(1000);
            if (!s.Running) break;

            EndPoint p;
            int heard;
            lock (lk) { p = peer; heard = lastHeard; }
            bool online = p != null && Environment.TickCount - heard < 5000;
            if (online)
            {
                seq++;
                byte[] pk = new byte[5];
                pk[0] = (byte)'P';
                Array.Copy(BitConverter.GetBytes(seq), 0, pk, 1, 4);
                lock (lk) { pending[seq] = sw.ElapsedTicks; }
                try { sock.SendTo(pk, pk.Length, SocketFlags.None, p); } catch { }
            }

            // пробы без ответа дольше 2 секунд считаем потерянными
            lock (lk)
            {
                long now = sw.ElapsedTicks;
                List<int> dead = null;
                foreach (KeyValuePair<int, long> kv in pending)
                {
                    if ((now - kv.Value) * 1000 / Stopwatch.Frequency > 2000)
                    {
                        if (dead == null) dead = new List<int>();
                        dead.Add(kv.Key);
                    }
                }
                if (dead != null)
                    foreach (int k in dead) { pending.Remove(k); AddSample(-1); }
            }
        }
    }

    // ---------- Клиент ----------

    void ClientLoop(Session s, string host, int port)
    {
        IPAddress ip = Resolve(host);
        Socket sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        sock.Connect(new IPEndPoint(ip, port));
        s.Sock = sock;

        Thread hello = new Thread(() =>
        {
            byte[] h = new byte[] { (byte)'H' };
            while (s.Running)
            {
                try { sock.Send(h); } catch { }
                Thread.Sleep(1000);
            }
        });
        hello.IsBackground = true;
        hello.Start();

        byte[] buf = new byte[64];
        while (s.Running)
        {
            int n;
            try { n = sock.Receive(buf); }
            catch (SocketException) { if (!s.Running) break; Thread.Sleep(50); continue; }
            catch (ObjectDisposedException) { break; }
            if (n >= 5 && buf[0] == (byte)'P')
            {
                buf[0] = (byte)'E';
                try { sock.Send(buf, n, SocketFlags.None); } catch { }
                lock (lk)
                {
                    clientProbes++;
                    lastProbe = Environment.TickCount;
                }
            }
        }
    }

    // ---------- Обновление данных ----------

    void OnTick()
    {
        Session s = session;
        if (s == null) return;

        if (s.Error != null)
        {
            string err = s.Error;
            StopSession();
            MessageBox.Show(err, "Ошибка");
            return;
        }

        if (serverMode) UpdateServerUi(); else UpdateClientUi();
        view.Invalidate();
    }

    static Color PingColor(double ms)
    {
        return ms < 60 ? Theme.Good : (ms < 120 ? Theme.Warn : Theme.Bad);
    }

    void UpdateClientUi()
    {
        int probes, last;
        lock (lk) { probes = clientProbes; last = lastProbe; }

        if (probes == 0)
            SetStatus("Ждём ответ от сервера. Если долго: сервер не запущен, порт не проброшен или закрыт брандмауэром", Theme.Warn);
        else if (Environment.TickCount - last < 5000)
            SetStatus("Связь с сервером есть", Theme.Good);
        else
            SetStatus("Пробы перестали приходить (" + ((Environment.TickCount - last) / 1000) + " с)", Theme.Bad);

        bigText = "Пинг смотрит сервер";
        bigColor = Theme.Muted;
        showUnit = false;
        subText = "Окно можно свернуть, но не закрывать";
        badge = "";
        tileValue[0] = probes.ToString();
        tileValue[1] = probes == 0 ? "-" : (Environment.TickCount - last) / 1000 + " с назад";
        tileValue[2] = tbAddr.Text.Trim();
        tileValue[3] = tbPort.Text.Trim();
        for (int i = 0; i < 4; i++) tileColor[i] = Theme.Text;
    }

    void UpdateServerUi()
    {
        EndPoint p;
        int heard;
        double[] d;
        lock (lk) { p = peer; heard = lastHeard; d = samples.ToArray(); }

        if (p == null)
            SetStatus("Ждём подключения клиента...", Theme.Warn);
        else
        {
            string ipText = ((IPEndPoint)p).Address.ToString();
            int ago = (Environment.TickCount - heard) / 1000;
            if (ago < 5) SetStatus("Клиент на связи: " + ipText, Theme.Good);
            else SetStatus("Клиент пропал: " + ipText + " (нет пакетов " + ago + " с)", Theme.Bad);
        }

        if (d.Length == 0) return;

        int lost = 0, rc = 0, jc = 0;
        double sum = 0, min = double.MaxValue, max = 0, jit = 0, prev = -1;
        foreach (double v in d)
        {
            if (v < 0) { lost++; continue; }
            rc++;
            sum += v;
            if (v < min) min = v;
            if (v > max) max = v;
            if (prev >= 0) { jit += Math.Abs(v - prev); jc++; }
            prev = v;
        }
        double last = d[d.Length - 1];
        double avg = rc > 0 ? sum / rc : 0;
        double jitter = jc > 0 ? jit / jc : 0;
        double loss = 100.0 * lost / d.Length;

        if (last < 0)
        {
            bigText = "потеряно";
            bigColor = Theme.Bad;
            showUnit = false;
        }
        else
        {
            bigText = last.ToString("0");
            bigColor = PingColor(last);
            showUnit = true;
        }
        subText = "Последняя проба. Всего проб в окне: " + d.Length;

        string verdict;
        Color vc;
        if (loss == 0 && avg < 50 && jitter < 15) { verdict = "Отличное"; vc = Theme.Good; }
        else if (loss < 2 && avg < 100 && jitter < 30) { verdict = "Хорошее"; vc = Theme.Good; }
        else if (loss < 5 && avg < 180) { verdict = "Среднее"; vc = Theme.Warn; }
        else { verdict = "Плохое"; vc = Theme.Bad; }
        badge = verdict;
        badgeColor = vc;

        tileValue[0] = rc > 0 ? avg.ToString("0") + " мс" : "-";
        tileColor[0] = rc > 0 ? PingColor(avg) : Theme.Text;
        tileValue[1] = jitter.ToString("0") + " мс";
        tileColor[1] = jitter < 15 ? Theme.Good : (jitter < 30 ? Theme.Warn : Theme.Bad);
        tileValue[2] = loss.ToString("0.#") + " %";
        tileColor[2] = loss == 0 ? Theme.Good : (loss < 2 ? Theme.Warn : Theme.Bad);
        tileValue[3] = rc > 0 ? min.ToString("0") + " / " + max.ToString("0") : "-";
        tileColor[3] = Theme.Text;
    }

    // ---------- Отрисовка ----------

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // шапка
        Ui.DrawLogo(g, new Rectangle(24, 16, 40, 40));
        Ui.Txt(g, "Port-Link Pulse (by antog0)", fTitle, Theme.Text, 74, 12);
        Ui.Txt(g, "Мониторинг соединения с помощью порта.", fBody, Theme.Muted, 76, 40);

        // поля ввода
        Ui.Txt(g, "IP СЕРВЕРА", fSmall, Theme.Muted, 26, 126);
        Ui.Txt(g, "ПОРТ (UDP)", fSmall, Theme.Muted, 338, 126);
        Ui.FillCard(g, BoxAddr, tbAddr.ReadOnly ? Theme.Bg : Theme.Card, Theme.Border, 9);
        Ui.FillCard(g, BoxPort, tbPort.ReadOnly ? Theme.Bg : Theme.Card, Theme.Border, 9);
        tbAddr.BackColor = tbAddr.ReadOnly ? Theme.Bg : Theme.Card;
        tbPort.BackColor = tbPort.ReadOnly ? Theme.Bg : Theme.Card;
        tbPort.ForeColor = tbPort.ReadOnly ? Theme.Muted : Theme.Text;
        if (!serverMode) tbAddr.ForeColor = tbAddr.ReadOnly ? Theme.Muted : Theme.Text;

        // строка состояния
        using (SolidBrush b = new SolidBrush(statusColor))
            g.FillEllipse(b, 25, 204, 9, 9);
        Rectangle sr = new Rectangle(42, 198, ClientSize.Width - 66, 22);
        TextRenderer.DrawText(g, statusText, fBody, sr, statusColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    void DrawView(Graphics g, Size sz)
    {
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        int m = 24;
        int w = sz.Width - 2 * m;

        // --- карточка пинга ---
        Rectangle pc = new Rectangle(m, 0, w, 112);
        Ui.FillCard(g, pc, Theme.Card, Theme.Border, 12);
        Ui.Txt(g, "ПИНГ", fSmall, Theme.Muted, pc.Left + 20, pc.Top + 14);

        Font bf = bigText.Length > 4 ? fMid : fBig;
        float by = bigText.Length > 4 ? pc.Top + 40 : pc.Top + 30;
        SizeF bs = g.MeasureString(bigText, bf, 1000, StringFormat.GenericTypographic);
        using (SolidBrush b = new SolidBrush(bigColor))
            g.DrawString(bigText, bf, b, pc.Left + 20, by, StringFormat.GenericTypographic);
        if (showUnit)
            Ui.Txt(g, "мс", fUnit, Theme.Muted, pc.Left + 24 + bs.Width, by + bs.Height - 30);
        Ui.Txt(g, subText, fBody, Theme.Muted, pc.Left + 20, pc.Bottom - 26);

        if (badge.Length > 0)
        {
            SizeF ts = g.MeasureString(badge, fBtn);
            int pw = (int)ts.Width + 38;
            Rectangle br = new Rectangle(pc.Right - 20 - pw, pc.Top + 16, pw, 30);
            Ui.FillCard(g, br, Color.FromArgb(34, badgeColor), Color.FromArgb(70, badgeColor), 15);
            using (SolidBrush b = new SolidBrush(badgeColor))
                g.FillEllipse(b, br.Left + 12, br.Top + 11, 8, 8);
            Ui.Txt(g, badge, fBtn, badgeColor, br.Left + 24, br.Top + 5);
        }

        // --- плитки ---
        int gap = 12;
        int tw = (w - 3 * gap) / 4;
        for (int i = 0; i < 4; i++)
        {
            Rectangle tr = new Rectangle(m + i * (tw + gap), 124, tw, 70);
            Ui.FillCard(g, tr, Theme.Card, Theme.Border, 12);
            Ui.Txt(g, tileLabel[i], fSmall, Theme.Muted, tr.Left + 14, tr.Top + 11);
            Rectangle vr = new Rectangle(tr.Left + 12, tr.Top + 32, tr.Width - 20, 30);
            TextRenderer.DrawText(g, tileValue[i], fTile, vr, tileColor[i],
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // --- график ---
        Rectangle gc = new Rectangle(m, 206, w, sz.Height - 206 - 18);
        Ui.FillCard(g, gc, Theme.Card, Theme.Border, 12);
        Ui.Txt(g, "ПОСЛЕДНИЕ 2 МИНУТЫ", fSmall, Theme.Muted, gc.Left + 20, gc.Top + 12);

        double[] d;
        lock (lk) { d = samples.ToArray(); }

        double max = 100;
        foreach (double v in d) if (v > max) max = v;
        max *= 1.15;

        float px = gc.Left + 16;
        float py = gc.Top + 38;
        float pw2 = gc.Width - 32;
        float ph = gc.Height - 38 - 14;

        using (Pen grid = new Pen(Color.FromArgb(46, 50, 62)))
        {
            grid.DashStyle = DashStyle.Dash;
            foreach (int mark in new int[] { 50, 100, 200, 500 })
            {
                if (mark >= max) continue;
                float y = (float)(py + ph - mark / max * ph);
                g.DrawLine(grid, px, y, px + pw2, y);
                Ui.Txt(g, mark + " мс", fSmall, Color.FromArgb(100, 106, 122), px + 2, y - 15);
            }
        }

        if (d.Length == 0)
        {
            TextRenderer.DrawText(g, "Данных пока нет", fBody, new Rectangle((int)px, (int)py, (int)pw2, (int)ph),
                Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        float step = pw2 / (MaxSamples - 1);
        PointF[] pts = new PointF[d.Length];
        for (int i = 0; i < d.Length; i++)
        {
            float x = px + pw2 - (d.Length - 1 - i) * step;
            float y = d[i] < 0 ? float.NaN : (float)(py + ph - d[i] / max * ph);
            pts[i] = new PointF(x, y);
        }

        // потери: красные полосы
        using (SolidBrush lb = new SolidBrush(Color.FromArgb(46, Theme.Bad)))
        using (SolidBrush lm = new SolidBrush(Theme.Bad))
        {
            for (int i = 0; i < d.Length; i++)
            {
                if (d[i] >= 0) continue;
                g.FillRectangle(lb, pts[i].X - step / 2, py, Math.Max(2f, step), ph);
                g.FillRectangle(lm, pts[i].X - Math.Max(1f, step / 2), py + ph - 3, Math.Max(2f, step), 3);
            }
        }

        // линия и заливка по непрерывным отрезкам
        int a = 0;
        while (a < d.Length)
        {
            if (d[a] < 0) { a++; continue; }
            int bEnd = a;
            while (bEnd + 1 < d.Length && d[bEnd + 1] >= 0) bEnd++;
            int cnt = bEnd - a + 1;
            if (cnt == 1)
            {
                using (SolidBrush dot = new SolidBrush(Theme.Accent))
                    g.FillEllipse(dot, pts[a].X - 2.5f, pts[a].Y - 2.5f, 5, 5);
            }
            else
            {
                PointF[] seg = new PointF[cnt];
                Array.Copy(pts, a, seg, 0, cnt);

                PointF[] poly = new PointF[cnt + 2];
                Array.Copy(seg, poly, cnt);
                poly[cnt] = new PointF(seg[cnt - 1].X, py + ph);
                poly[cnt + 1] = new PointF(seg[0].X, py + ph);
                RectangleF fr = new RectangleF(seg[0].X, py, Math.Max(1f, seg[cnt - 1].X - seg[0].X), ph + 1);
                using (LinearGradientBrush fill = new LinearGradientBrush(fr,
                    Color.FromArgb(80, Theme.Accent), Color.FromArgb(0, Theme.Accent), 90f))
                    g.FillPolygon(fill, poly);

                using (Pen line = new Pen(Theme.Accent, 2f))
                {
                    line.LineJoin = LineJoin.Round;
                    g.DrawLines(line, seg);
                }
            }
            a = bEnd + 1;
        }

        // маркер последней точки
        if (d[d.Length - 1] >= 0)
        {
            PointF lp = pts[d.Length - 1];
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(60, Theme.Accent)))
                g.FillEllipse(halo, lp.X - 6, lp.Y - 6, 12, 12);
            using (SolidBrush dot = new SolidBrush(Theme.Accent))
                g.FillEllipse(dot, lp.X - 3.5f, lp.Y - 3.5f, 7, 7);
        }
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.Run(new MainForm());
    }
}
