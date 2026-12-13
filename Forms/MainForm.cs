using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Collections.Concurrent;
using IOTC_Share.Storage;
using IOTC_Share.Security;
using IOTC_Share.Network;
using IOTC_Share.Services;

namespace IOTC_Share.Forms;

public sealed class MainForm : Form
{
    private readonly AppSettings _settings = SettingsStore.Load();
    private readonly TextBox _ip = new(), _port = new(), _receive = new(), _deviceName = new();
    private readonly ListBox _queue = new(), _devices = new();
    private readonly List<string> _selectedPaths = new();
    private readonly ProgressBar _progress = new();
    private readonly ListBox _activity = new();
    private readonly Label _status = new(), _speed = new(), _eta = new();
    private readonly Button _pause = new() { Text = "إلغاء النقل" };
    private readonly CheckBox _dark = new() { Text = "الوضع الداكن" };
    private readonly CheckBox _compress = new() { Text = "ضغط الملفات في ZIP قبل الإرسال (قد يزيد الوقت)" };
    private readonly NotifyIcon _tray = new();
    private readonly IncomingFilesForm _incomingWindow = new();
    private TcpListener? _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _incomingGate = new(1, 1);
    private CancellationTokenSource? _activeTransfer;
    private bool _allowClose;
    private long _lastBytes;
    private DateTime _lastSample = DateTime.UtcNow;
    private static readonly ConcurrentDictionary<string, (int Count, DateTime BlockedUntil)> PairingFailures = new();

    public MainForm()
    {
        Text = "مشاركة الملفات - IOTC"; Size = new Size(900, 700); MinimumSize = new Size(820, 620);
        StartPosition = FormStartPosition.CenterScreen; AllowDrop = true; RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        _receive.Text = _settings.ReceiveFolder;
        BuildUi(); ApplyTheme(); LoadDevices();
        Shown += async (_, _) =>
        {
            Opacity = 0;
            using var fade = new System.Windows.Forms.Timer { Interval = 15 };
            fade.Tick += (_, _) => { Opacity = Math.Min(1, Opacity + 0.08); if (Opacity >= 1) fade.Stop(); };
            fade.Start();
            await StartServerAsync();
        };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) { _selectedPaths.AddRange(ExpandPaths(files)); RefreshQueue(); } };
        FormClosing += (_, e) =>
        {
            if (!_allowClose && _settings.MinimizeToTray) { e.Cancel = true; Hide(); _tray.Visible = true; return; }
            _stop.Cancel(); _activeTransfer?.Cancel(); _listener?.Stop(); _tray.Visible = false;
            _settings.PeerIps = _settings.PeerIps.Distinct().ToArray(); SettingsStore.Save(_settings);
        };
    }

    private void BuildUi()
    {
        Text = "مشاركة الملفات - IOTC Share";
        Size = new Size(1050, 780); MinimumSize = new Size(900, 680);
        StartPosition = FormStartPosition.CenterScreen; AllowDrop = true;
        RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        Font = new Font("Segoe UI", 11F);

        var pages = new TabControl { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12F, FontStyle.Bold), Padding = new Point(18, 8) };
        var sendPage = MakePage("إرسال الملفات  ↗");
        var devicesPage = MakePage("الأجهزة  ▣");
        var receivePage = MakePage("الاستلام  ↓");
        var monitorPage = MakePage("المراقبة  ◷");
        var settingsPage = MakePage("الإعدادات  ⚙");
        pages.TabPages.AddRange(new[] { sendPage, devicesPage, receivePage, monitorPage, settingsPage });
        Controls.Add(pages);

        var send = MakeStack(sendPage);
        AddHeading(send, "إرسال الملفات", "١. اختر الجهاز من القائمة  ٢. اختر الملفات  ٣. اضغط إرسال");
        AddCaption(send, "اضغط على اسم الجهاز لتحديده. يمكنك تحديد أكثر من جهاز بالضغط مع Ctrl.");
        _devices.SelectionMode = SelectionMode.MultiExtended;
        _devices.HorizontalScrollbar = true; _devices.Font = new Font("Segoe UI", 13F);
        _devices.Height = 190; _devices.Width = 850;
        _devices.SelectedIndexChanged += (_, _) => SetStatus(_devices.SelectedItems.Count == 0 ? "لم يتم اختيار جهاز." : $"تم تحديد {_devices.SelectedItems.Count} جهاز.");
        send.Controls.Add(_devices);
        var fileButtons = MakeRow();
        var selectFiles = MakeButton("📄  اختيار ملفات", 0, 0, 190, 52); selectFiles.Click += (_, _) => ChooseFiles();
        var selectFolder = MakeButton("📁  اختيار مجلد", 0, 0, 190, 52); selectFolder.Click += (_, _) => ChooseFolder();
        var clear = MakeButton("مسح القائمة", 0, 0, 140, 52); clear.Click += (_, _) => { _selectedPaths.Clear(); RefreshQueue(); };
        fileButtons.Controls.AddRange(new Control[] { selectFiles, selectFolder, clear }); send.Controls.Add(fileButtons);
        _queue.Font = new Font("Segoe UI", 11F); _queue.Width = 850; _queue.Height = 150; _queue.HorizontalScrollbar = true;
        var count = new Label { Text = "لم يتم اختيار ملفات", AutoSize = true, Padding = new Padding(4), ForeColor = Color.Gray };
        _queue.Tag = count; send.Controls.Add(count); send.Controls.Add(_queue);
        _compress.AutoSize = true; _compress.Font = new Font("Segoe UI", 11F); send.Controls.Add(_compress);
        var sendButton = MakeButton("إرسال الملفات الآن", 0, 0, 850, 64);
        sendButton.Font = new Font("Segoe UI", 17F, FontStyle.Bold); sendButton.BackColor = Color.FromArgb(0, 120, 215); sendButton.ForeColor = Color.White;
        sendButton.Click += async (_, _) => await SendSelectedAsync(); send.Controls.Add(sendButton);

        var devices = MakeStack(devicesPage);
        AddHeading(devices, "إدارة الأجهزة", "أضف الجهاز الذي تريد الإرسال إليه باستخدام عنوانه والمنفذ.");
        AddCaption(devices, "لن تتم إضافة الأجهزة المكتشفة تلقائياً؛ يجب تأكيد إضافتها بنفسك.");
        AddCaption(devices, "عنوان IP"); _ip.Width = 420; _ip.Height = 38; _ip.Font = new Font("Segoe UI", 13F); _ip.PlaceholderText = "مثال: 100.x.x.x";
        if (_settings.PeerIps.Length > 0) _ip.Text = _settings.PeerIps[0]; devices.Controls.Add(_ip);
        AddCaption(devices, "المنفذ"); _port.Width = 420; _port.Height = 38; _port.Font = new Font("Segoe UI", 13F); _port.Text = _settings.Port.ToString(); devices.Controls.Add(_port);
        AddCaption(devices, "اسم الجهاز"); _deviceName.Width = 420; _deviceName.Height = 38; _deviceName.Font = new Font("Segoe UI", 13F); _deviceName.Text = Environment.MachineName; devices.Controls.Add(_deviceName);
        var deviceButtons = MakeRow();
        var add = MakeButton("＋ إضافة جهاز", 0, 0, 190, 50); add.Click += (_, _) => SavePeer();
        var refresh = MakeButton("البحث عن الأجهزة", 0, 0, 220, 50); refresh.Click += async (_, _) => await DiscoverTailscaleDevicesAsync();
        var remove = MakeButton("حذف الجهاز المحدد", 0, 0, 220, 50); remove.Click += (_, _) => RemoveDevice();
        deviceButtons.Controls.AddRange(new Control[] { add, refresh, remove }); devices.Controls.Add(deviceButtons);
        AddCaption(devices, "ملاحظة: البحث يعرض الأجهزة القريبة، ولا يعني منحها الثقة تلقائياً.");

        var receive = MakeStack(receivePage);
        AddHeading(receive, "استلام الملفات", "عند وصول طلب جديد ستظهر نافذة قبول أو رفض.");
        var incoming = MakeButton("طلبات الاستلام وسجلها", 0, 0, 500, 58); incoming.Click += (_, _) => _incomingWindow.Show(this);
        var downloads = MakeButton("فتح مجلد الملفات المستلمة", 0, 0, 500, 58); downloads.Click += (_, _) => OpenReceiveFolder();
        receive.Controls.Add(incoming); receive.Controls.Add(downloads);
        _receive.Text = _settings.ReceiveFolder;
        AddCaption(receive, "مكان حفظ الملفات:"); var receivePath = new Label { Text = _settings.ReceiveFolder, AutoSize = true, MaximumSize = new Size(820, 0) }; receive.Controls.Add(receivePath);

        var monitor = MakeStack(monitorPage);
        AddHeading(monitor, "لوحة المراقبة", "تابع تقدم النقل والسرعة وحالة الأجهزة.");
        _progress.Width = 850; _progress.Height = 28; monitor.Controls.Add(_progress);
        _speed.Font = new Font("Segoe UI", 14F, FontStyle.Bold); _eta.Font = new Font("Segoe UI", 14F, FontStyle.Bold);
        monitor.Controls.Add(_speed); monitor.Controls.Add(_eta);
        _status.AutoSize = true; _status.MaximumSize = new Size(850, 0); _status.Text = "جاهز لاستقبال وإرسال الملفات."; monitor.Controls.Add(_status);
        _activity.Width = 850; _activity.Height = 300; _activity.Font = new Font("Segoe UI", 10F); monitor.Controls.Add(_activity);
        var cancel = MakeButton("إلغاء النقل الحالي", 0, 0, 240, 50); cancel.Click += (_, _) => { _activeTransfer?.Cancel(); SetStatus("تم طلب إلغاء النقل."); }; monitor.Controls.Add(cancel);

        var settings = MakeStack(settingsPage);
        AddHeading(settings, "الإعدادات", "إعدادات واضحة وبسيطة.");
        var pairing = MakeButton("🔐 تعيين رمز الاقتران (PIN)", 0, 0, 380, 54);
        pairing.Click += (_, _) => ConfigurePairingSecret();
        settings.Controls.Add(pairing);
        AddCaption(settings, string.IsNullOrEmpty(_settings.PairingKeyVerifier) ? "لم يتم تعيين رمز اقتران بعد؛ الأجهزة الجديدة لن تتمكن من الاتصال." : "رمز الاقتران مضبوط. شاركه فقط مع الأجهزة التي تريد السماح لها.");
        _dark.Checked = _settings.DarkMode; _dark.AutoSize = true; _dark.Font = new Font("Segoe UI", 12F);
        _dark.CheckedChanged += (_, _) => { _settings.DarkMode = _dark.Checked; ApplyTheme(); SettingsStore.Save(_settings); }; settings.Controls.Add(_dark);
        var chooseReceive = MakeButton("اختيار مجلد التنزيلات", 0, 0, 320, 52); chooseReceive.Click += (_, _) => { BrowseReceive(); receivePath.Text = _settings.ReceiveFolder; }; settings.Controls.Add(chooseReceive);
        var history = MakeButton("سجل النقل والتقارير", 0, 0, 320, 52); history.Click += (_, _) => new HistoryDashboardForm().Show(this); settings.Controls.Add(history);
        var tools = MakeButton("إعدادات متقدمة", 0, 0, 320, 52); tools.Click += (_, _) => new ToolsForm(_settings).Show(this); settings.Controls.Add(tools);

        _tray.Icon = SystemIcons.Application; _tray.Text = "مشاركة الملفات";
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; _tray.Visible = false; };
        var menu = new ContextMenuStrip();
        menu.Items.Add("فتح البرنامج", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; _tray.Visible = false; });
        menu.Items.Add("إغلاق", null, (_, _) => { _allowClose = true; Close(); }); _tray.ContextMenuStrip = menu;
    }

    private static TabPage MakePage(string title) => new(title) { BackColor = Color.FromArgb(243, 246, 251), Padding = new Padding(18) };
    private static FlowLayoutPanel MakeStack(Control parent)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(24), BackColor = Color.FromArgb(243, 246, 251) };
        parent.Controls.Add(panel); return panel;
    }
    private static FlowLayoutPanel MakeRow() => new() { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 8, 0, 8) };
    private static void AddHeading(Control parent, string title, string subtitle)
    {
        parent.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI", 23F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) });
        parent.Controls.Add(new Label { Text = subtitle, AutoSize = true, ForeColor = Color.Gray, Font = new Font("Segoe UI", 11F), Margin = new Padding(0, 0, 0, 14) });
    }
    private static void AddCaption(Control parent, string text) => parent.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Color.Gray, Font = new Font("Segoe UI", 10.5F), Margin = new Padding(0, 8, 0, 5) });
    private Button MakeButton(string text, int x, int y, int w, int h) => new() { Text = text, Location = new Point(x, y), Size = new Size(w, h), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 12F, FontStyle.Bold), Margin = new Padding(4), Cursor = Cursors.Hand };
    private void ApplyTheme()
    {
        var bg = _settings.DarkMode ? Color.FromArgb(30, 34, 42) : Color.FromArgb(243, 246, 251);
        var fg = _settings.DarkMode ? Color.Gainsboro : Color.FromArgb(30, 35, 45);
        BackColor = bg; ForeColor = fg;
        foreach (Control c in Controls) ApplyThemeRecursive(c, bg, fg);
    }
    private static void ApplyThemeRecursive(Control parent, Color bg, Color fg)
    {
        foreach (Control c in parent.Controls)
        {
            c.ForeColor = fg;
            if (c is TextBox or ListBox) c.BackColor = bg == Color.FromArgb(30, 34, 42) ? Color.FromArgb(45, 50, 60) : Color.White;
            else if (c is Button) c.BackColor = bg == Color.FromArgb(30, 34, 42) ? Color.FromArgb(55, 62, 75) : Color.White;
            else c.BackColor = bg;
            ApplyThemeRecursive(c, bg, fg);
        }
    }

    private void SavePeer()
    {
        if (!IPAddress.TryParse(_ip.Text.Trim(), out var addr) || addr.AddressFamily != AddressFamily.InterNetwork || !IsTailscaleIp(addr) || !int.TryParse(_port.Text, out int p) || p is < 1024 or > 65535)
        { MessageBox.Show("أدخل عنوان Tailscale صحيحاً والمنفذ بين 1024 و65535."); return; }
        _settings.Port = p; _settings.PeerIps = _settings.PeerIps.Append(addr.ToString()).Distinct().ToArray();
        _settings.DeviceNames[addr.ToString()] = string.IsNullOrWhiteSpace(_deviceName.Text) ? addr.ToString() : _deviceName.Text.Trim();
        SettingsStore.Save(_settings); LoadDevices(); SetStatus("تمت إضافة الجهاز.");
    }

    private async Task StartServerAsync()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _settings.Port); _listener.Start();
            SetStatus($"البرنامج يستقبل الاتصالات على المنفذ {_settings.Port}. تأكد من اتصال الجهازين بنفس شبكة Tailscale.");
            while (!_stop.IsCancellationRequested) { var client = await _listener.AcceptTcpClientAsync(_stop.Token); _ = Task.Run(() => HandleIncomingAsync(client, _stop.Token)); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SetStatus("تعذر تشغيل خدمة الاستقبال: " + ex.Message); }
    }

    private async Task HandleIncomingAsync(TcpClient client, CancellationToken token)
    {
        await _incomingGate.WaitAsync(token);
        client.ReceiveBufferSize = 4 * 1024 * 1024; client.SendBufferSize = 4 * 1024 * 1024; client.NoDelay = true;
        string ip = ((IPEndPoint?)client.Client.RemoteEndPoint)?.Address.ToString() ?? "unknown";
        string name = _settings.DeviceNames.GetValueOrDefault(ip, ip);
        string? temp = null;
        try
        {
            if (!IPAddress.TryParse(ip, out var remoteIp) || !IsTailscaleIp(remoteIp)) throw new UnauthorizedAccessException("تم رفض اتصال غير تابع لشبكة Tailscale.");
            var stream = client.GetStream();
            bool trustedPeer = _settings.TrustedIps.Contains(ip);
            bool blocked = PairingFailures.TryGetValue(ip, out var failureState) && failureState.BlockedUntil > DateTime.UtcNow;
            bool authenticated = !blocked && await TransferProtocol.AuthenticateIncomingAsync(stream, trustedPeer, _settings.PairingKeyVerifier, _settings.PairingSaltBase64, token);
            await stream.WriteAsync(new byte[] { authenticated ? (byte)1 : (byte)0 }, token);
            if (!authenticated)
            {
                if (!blocked)
                {
                    var old = PairingFailures.GetValueOrDefault(ip);
                    int attempts = old.Count + 1;
                    PairingFailures[ip] = attempts >= 5 ? (attempts, DateTime.UtcNow.AddMinutes(10)) : (attempts, DateTime.MinValue);
                }
                throw new UnauthorizedAccessException(blocked ? "تم إيقاف محاولات هذا الجهاز مؤقتاً." : "تم رفض الاتصال: رمز الاقتران غير صحيح أو الجهاز غير موثوق.");
            }
            PairingFailures.TryRemove(ip, out _);
            var h = await TransferProtocol.ReadHeaderAsync(stream, token);
            _incomingWindow.AddRequest(h.Name, name, ip, h.Length, "بانتظار الموافقة");
            if (h.Length > _settings.MaxFileSizeMb * 1024L * 1024L) throw new InvalidDataException("حجم الملف أكبر من الحد المسموح.");
            if (_settings.AllowedExtensions.Length > 0 && !_settings.AllowedExtensions.Contains(Path.GetExtension(h.Name), StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("نوع الملف غير مسموح.");
            int decision;
            if (_settings.AutoAcceptTrusted && _settings.TrustedIps.Contains(ip)) decision = 1;
            else decision = await AskIncomingAsync(h.Name, h.Length, name, ip, token);
            bool accepted = decision > 0;
            if (decision == 2)
            {
                _settings.PeerIps = _settings.PeerIps.Append(ip).Distinct().ToArray();
                _settings.TrustedIps = _settings.TrustedIps.Append(ip).Distinct().ToArray();
                _settings.DeviceNames[ip] = name;
                SettingsStore.Save(_settings);
                UI(LoadDevices);
            }
            await stream.WriteAsync(new byte[] { !accepted ? (byte)0 : decision == 2 ? (byte)2 : (byte)1 }, token);
            _incomingWindow.AddRequest(h.Name, name, ip, h.Length, !accepted ? "تم الرفض" : decision == 2 ? "قُبل وأضيف للموثوقة" : "تم القبول");
            if (!accepted) { TransferHistory.Add(new(DateTime.Now, "Incoming", h.Name, h.Length, name, ip, "Rejected")); return; }
            string receiveRoot = _settings.DeviceReceiveFolders.GetValueOrDefault(ip, _settings.ReceiveFolder);
            Directory.CreateDirectory(receiveRoot);
            string dest = FileSafety.UniquePath(receiveRoot, h.Name);
            string hashTag = Convert.ToHexString(h.Hash)[..16];
            temp = dest + "." + hashTag + ".partial";
            var progress = new Progress<long>(v => UpdateProgress(v, h.Length));
            await TransferProtocol.ReceiveBodyAsync(stream, temp, h.Length, token, progress);
            var actual = Convert.FromHexString(await HashManager.Sha256Async(temp, token));
            if (!CryptographicOperations.FixedTimeEquals(actual, h.Hash)) { try { File.Delete(temp); } catch { } throw new InvalidDataException("SHA-256 mismatch; partial file discarded."); }
            File.Move(temp, dest); temp = null; await stream.WriteAsync(new byte[] { 1 }, token);
            TransferHistory.Add(new(DateTime.Now, "Incoming", h.Name, h.Length, name, ip, "Success"));
            _incomingWindow.AddRequest(h.Name, name, ip, h.Length, "تم الاستلام");
            AddActivity($"تم استلام: {h.Name}  ·  {FormatSize(h.Length)}  ·  {name}");
            if (IsHandleCreated) UI(() => { _tray.Visible = true; _tray.ShowBalloonTip(2500, "IOTC Share", $"تم الاستلام {h.Name}", ToolTipIcon.Info); });
            SetStatus("تم استلام الملف والتحقق من سلامته: " + Path.GetFileName(dest));
        }
        catch (Exception ex)
        {
            // Keep a valid partial file after network interruptions so the next attempt can resume.
            TransferHistory.Add(new(DateTime.Now, "Incoming", "(request)", 0, name, ip, "Failed", ex.Message));
            SetStatus("فشل الاستلام: " + ex.Message);
        }
        finally { client.Dispose(); _incomingGate.Release(); }
    }

    // 0 = reject, 1 = accept once, 2 = accept and trust this device.
    private async Task<int> AskIncomingAsync(string file, long size, string device, string ip, CancellationToken token)
    {
        var decision = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        UI(() =>
        {
            if (!Visible) { Show(); WindowState = FormWindowState.Normal; }
            Activate();
            AddActivity($"طلب وارد: {file} - {FormatSize(size)} - {device}");
            SetStatus("يوجد طلب لاستلام ملف.");
            using var dialog = new Form
            {
                Text = "طلب استلام ملف", Width = 520, Height = 260, FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false,
                RightToLeft = RightToLeft.Yes, RightToLeftLayout = true
            };
            var info = new Label { Dock = DockStyle.Fill, Padding = new Padding(18), TextAlign = ContentAlignment.MiddleCenter,
                Text = $"الجهاز: {device}\nالملف: {file}\nالحجم: {FormatSize(size)}\nالعنوان: {ip}\n\nهل تريد استلام هذا الملف؟" };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 55, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
            var trust = new Button { Text = "قبول وإضافة للموثوقة", Width = 175, Height = 38, DialogResult = DialogResult.Retry };
            var accept = new Button { Text = "قبول لهذه المرة", Width = 145, Height = 38, DialogResult = DialogResult.Yes };
            var deny = new Button { Text = "رفض", Width = 90, Height = 38, DialogResult = DialogResult.No };
            buttons.Controls.Add(trust); buttons.Controls.Add(accept); buttons.Controls.Add(deny); dialog.Controls.Add(info); dialog.Controls.Add(buttons);
            dialog.AcceptButton = accept; dialog.CancelButton = deny;
            var result = dialog.ShowDialog(this);
            decision.TrySetResult(result == DialogResult.Retry ? 2 : result == DialogResult.Yes ? 1 : 0);
        });
        try { return await decision.Task.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(_settings.RequestTimeoutSeconds, 10, 3600)), token); }
        catch (TimeoutException) { return 0; }
    }

    private void ConfigurePairingSecret()
    {
        using var form = new Form
        {
            Text = "إعداد رمز الاقتران", Width = 470, Height = 245,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true
        };
        var label = new Label
        {
            Dock = DockStyle.Top, Height = 82, Padding = new Padding(14),
            Text = "عيّن PIN من 8 إلى 12 رقماً، أو عبارة سرية من 20 حرفاً على الأقل.\nأدخل الرمز نفسه في الجهاز المرسل.",
            TextAlign = ContentAlignment.MiddleCenter
        };
        var secret = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14), Margin = new Padding(14) };
        var confirm = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14), PlaceholderText = "أعد كتابة الرمز" };
        var save = new Button { Text = "حفظ الرمز", Dock = DockStyle.Bottom, Height = 44, DialogResult = DialogResult.OK };
        form.Controls.Add(confirm); form.Controls.Add(secret); form.Controls.Add(label); form.Controls.Add(save);
        form.AcceptButton = save;
        if (form.ShowDialog(this) != DialogResult.OK) return;
        if (!PairingService.IsValidSecret(secret.Text) || !string.Equals(secret.Text, confirm.Text, StringComparison.Ordinal))
        {
            MessageBox.Show("الرمز غير صالح أو التأكيد غير مطابق. PIN يجب أن يكون 8-12 رقماً أو العبارة 20 حرفاً على الأقل.", "رمز غير صالح", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var salt = PairingService.CreateSalt();
        _settings.PairingSaltBase64 = Convert.ToBase64String(salt);
        _settings.PairingKeyVerifier = PairingService.CreateVerifier(secret.Text, salt);
        SettingsStore.Save(_settings);
        MessageBox.Show("تم حفظ رمز الاقتران. أعطِ الرمز للأجهزة التي تريد السماح لها فقط.", "تم الحفظ", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private string? PromptPairingSecret(string target)
    {
        using var form = new Form
        {
            Text = "رمز اقتران الجهاز", Width = 430, Height = 190,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true
        };
        var label = new Label { Dock = DockStyle.Top, Height = 54, TextAlign = ContentAlignment.MiddleCenter, Text = $"أدخل رمز الاقتران الذي عيّنه الجهاز {target}." };
        var input = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 14) };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "متابعة", Width = 110, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "إلغاء", Width = 100, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel); form.Controls.Add(input); form.Controls.Add(label); form.Controls.Add(buttons);
        form.AcceptButton = ok; form.CancelButton = cancel;
        if (form.ShowDialog(this) != DialogResult.OK) return null;
        if (!PairingService.IsValidSecret(input.Text))
        {
            MessageBox.Show("PIN يجب أن يكون 8-12 رقماً أو العبارة السرية 20 حرفاً على الأقل.");
            return null;
        }
        return input.Text;
    }

    private void ChooseFiles()
    {
        using var d = new OpenFileDialog { Multiselect = true, Filter = "كل الملفات (*.*)|*.*", Title = "اختيار الملفات المراد إرسالها" };
        if (d.ShowDialog() == DialogResult.OK) { _selectedPaths.AddRange(d.FileNames); RefreshQueue(); }
    }

    private void ChooseFolder()
    {
        using var d = new FolderBrowserDialog { Description = "اختيار المجلد المراد إرساله" };
        if (d.ShowDialog() != DialogResult.OK) return;
        _selectedPaths.AddRange(Directory.GetFiles(d.SelectedPath, "*", SearchOption.AllDirectories));
        RefreshQueue();
    }

    private void RefreshQueue()
    {
        _selectedPaths.RemoveAll(x => !File.Exists(x));
        var unique = _selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _selectedPaths.Clear(); _selectedPaths.AddRange(unique);
        _queue.Items.Clear();
        foreach (var path in _selectedPaths) _queue.Items.Add($"{Path.GetFileName(path)}   ({FormatSize(new FileInfo(path).Length)})");
        if (_queue.Tag is Label count) count.Text = $"{_selectedPaths.Count} ملف محدد";
    }

    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths) =>
        paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p, "*", SearchOption.AllDirectories) : File.Exists(p) ? new[] { p } : Array.Empty<string>());

    private async Task SendSelectedAsync()
    {
        var targets = _devices.SelectedIndices.Cast<int>()
            .Where(i => i >= 0 && i < _settings.PeerIps.Length)
            .Select(i => _settings.PeerIps[i]).Distinct().ToArray();
        if (targets.Length == 0) { MessageBox.Show("اختر جهازاً واحداً على الأقل من القائمة.", "لم يتم اختيار جهاز"); return; }
        var files = _selectedPaths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) { MessageBox.Show("اختر ملفات أو مجلداً أولاً.", "لم يتم اختيار ملفات"); return; }

        string? temporaryArchive = null;
        if (_compress.Checked)
        {
            try
            {
                temporaryArchive = Path.Combine(Path.GetTempPath(), $"IOTC-{Guid.NewGuid():N}.zip");
                IOTC_Share.Services.CompressionService.CreateArchive(files, temporaryArchive, System.IO.Compression.CompressionLevel.Optimal);
                files = new[] { temporaryArchive };
            }
            catch (Exception ex) { MessageBox.Show("تعذر ضغط الملفات: " + ex.Message); return; }
        }

        _activeTransfer = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        int totalSent = 0;
        try
        {
            foreach (var target in targets)
            {
                if (!IPAddress.TryParse(target, out var ip)) continue;
                bool trustedTarget = _settings.OutgoingTrustedIps.Contains(target);
                string? pairingSecret = trustedTarget ? null : PromptPairingSecret(target);
                if (!trustedTarget && string.IsNullOrEmpty(pairingSecret))
                {
                    AddActivity($"تم إلغاء الإرسال إلى {target}: لم يتم إدخال رمز الاقتران.");
                    continue;
                }
                foreach (var path in files)
                {
                    _activeTransfer.Token.ThrowIfCancellationRequested();
                    var info = new FileInfo(path);
                    if (info.Length > _settings.MaxFileSizeMb * 1024L * 1024L) { AddActivity($"تم تخطي الملف لتجاوز الحجم المسموح: {info.Name}"); continue; }
                    try
                    {
                        using var client = new TcpClient { SendBufferSize = 4 * 1024 * 1024, ReceiveBufferSize = 4 * 1024 * 1024, NoDelay = true };
                        await client.ConnectAsync(ip, _settings.Port, _activeTransfer.Token);
                        var sw = Stopwatch.StartNew(); _lastBytes = 0; _lastSample = DateTime.UtcNow;
                        bool receiverTrustedSender = await TransferProtocol.SendAsync(client.GetStream(), path,
                            new Progress<long>(v => UpdateProgress(v, info.Length)),
                            _activeTransfer.Token, 0, pairingSecret); // لا تضع سقفاً اصطناعياً لسرعة النقل
                        if (receiverTrustedSender)
                        {
                            _settings.OutgoingTrustedIps = _settings.OutgoingTrustedIps.Append(target).Distinct().ToArray();
                            SettingsStore.Save(_settings);
                        }
                        TransferHistory.Add(new(DateTime.Now, "Outgoing", info.Name, info.Length,
                            _settings.DeviceNames.GetValueOrDefault(target, target), target, "Success"));
                        AddActivity($"تم إرسال {info.Name} إلى {_settings.DeviceNames.GetValueOrDefault(target, target)}");
                        SetStatus($"تم إرسال {info.Name} إلى {_settings.DeviceNames.GetValueOrDefault(target, target)}");
                        totalSent++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        TransferHistory.Add(new(DateTime.Now, "Outgoing", info.Name, info.Length, target, target, "Failed", ex.Message));
                        AddActivity($"فشل إرسال {info.Name} إلى {target}: {ex.Message}");
                    }
                }
            }
            SetStatus($"اكتمل الإرسال. {totalSent} ملف إلى {targets.Length} جهاز/أجهزة.");
        }
        catch (OperationCanceledException) { SetStatus("تم إلغاء النقل."); }
        finally
        {
            _activeTransfer.Dispose(); _activeTransfer = null;
            if (temporaryArchive != null) try { File.Delete(temporaryArchive); } catch { }
        }
    }

    private void UpdateProgress(long done, long total)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { UI(() => UpdateProgress(done, total)); return; }
        _progress.Value = total <= 0 ? 0 : (int)Math.Clamp(done * 100 / total, 0, 100);
        var now = DateTime.UtcNow; var seconds = Math.Max(.001, (now - _lastSample).TotalSeconds); var speed = Math.Max(0, done - _lastBytes) / seconds;
        _speed.Text = $"السرعة: {FormatSize((long)speed)}/ث"; var remaining = speed > 0 ? TimeSpan.FromSeconds(Math.Max(0, total - done) / speed) : TimeSpan.Zero;
        _eta.Text = $"الوقت المتبقي: {(speed > 0 ? remaining.ToString(@"hh\:mm\:ss") : "يتم الحساب...")}";
        if (seconds >= .5) { _lastSample = now; _lastBytes = done; }
    }

    private async Task DiscoverTailscaleDevicesAsync()
    {
        try
        {
            var psi = new ProcessStartInfo("tailscale", "status --json") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi) ?? throw new IOException("Tailscale CLI not found."); string json = await p.StandardOutput.ReadToEndAsync(); await p.WaitForExitAsync();
            using var doc = JsonDocument.Parse(json); var peers = doc.RootElement.GetProperty("Peer");
            foreach (var peer in peers.EnumerateObject())
            {
                var v = peer.Value; if (!v.TryGetProperty("TailscaleIPs", out var ips) || ips.GetArrayLength() == 0) continue;
                string address = ips[0].GetString() ?? ""; if (!IPAddress.TryParse(address, out var a) || !IsTailscaleIp(a)) continue;
                if (_settings.PeerIps.Contains(address)) continue;
                string discoveredName = v.TryGetProperty("HostName", out var hn) ? hn.GetString() ?? address : address;
                var choice = MessageBox.Show($"تم العثور على جهاز جديد:\n{discoveredName}\n{address}\n\nهل تريد إضافته إلى قائمتك؟", "جهاز جديد", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (choice != DialogResult.Yes) continue;
                _settings.PeerIps = _settings.PeerIps.Append(address).ToArray();
                _settings.DeviceNames[address] = discoveredName;
            }
            SettingsStore.Save(_settings); LoadDevices(); SetStatus("تم تحديث قائمة الأجهزة.");
        }
        catch (Exception ex) { SetStatus("تعذر البحث عن الأجهزة: " + ex.Message); }
    }

    private void LoadDevices()
    {
        _devices.Items.Clear(); foreach (var ip in _settings.PeerIps) _devices.Items.Add($"{_settings.DeviceNames.GetValueOrDefault(ip, ip)}  |  {ip}");
        _devices.SelectionMode = SelectionMode.MultiExtended;
    }
    private void RemoveDevice()
    {
        var selected = _devices.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _settings.PeerIps.Length).Select(i => _settings.PeerIps[i]).ToHashSet();
        if (selected.Count == 0) return;
        _settings.PeerIps = _settings.PeerIps.Where(x => !selected.Contains(x)).ToArray();
        foreach (var ip in selected) _settings.DeviceNames.Remove(ip);
        _settings.TrustedIps = _settings.TrustedIps.Where(x => !selected.Contains(x)).ToArray();
        _settings.OutgoingTrustedIps = _settings.OutgoingTrustedIps.Where(x => !selected.Contains(x)).ToArray();
        SettingsStore.Save(_settings); LoadDevices();
    }
    private void BrowseReceive() { using var d = new FolderBrowserDialog(); if (d.ShowDialog() == DialogResult.OK) { _receive.Text = d.SelectedPath; _settings.ReceiveFolder = d.SelectedPath; SettingsStore.Save(_settings); } }
    private void OpenReceiveFolder() { Directory.CreateDirectory(_receive.Text); Process.Start(new ProcessStartInfo(_receive.Text) { UseShellExecute = true }); }
    private void ExportHistory()
    {
        if (!File.Exists(TransferHistory.LogPath)) { MessageBox.Show("لا يوجد سجل نقل بعد."); return; }
        using var d = new SaveFileDialog { Filter = "ملف CSV|*.csv", FileName = "سجل-النقل.csv" };
        if (d.ShowDialog() == DialogResult.OK) File.Copy(TransferHistory.LogPath, d.FileName, true);
    }
    private void AddActivity(string text) { if (IsDisposed) return; if (InvokeRequired) { UI(() => AddActivity(text)); return; } _activity.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}"); while (_activity.Items.Count > 500) _activity.Items.RemoveAt(_activity.Items.Count - 1); }
    private void UI(Action action) { if (IsDisposed || !IsHandleCreated) return; if (InvokeRequired) BeginInvoke(action); else action(); }
    private void SetStatus(string value) { UI(() => _status.Text = value); }
    private static string FormatSize(long b) => b >= 1024L * 1024 * 1024 ? $"{b / 1024d / 1024 / 1024:0.##} غيغابايت" : b >= 1024 * 1024 ? $"{b / 1024d / 1024:0.##} ميغابايت" : $"{b / 1024d:0.##} كيلوبايت";
    private static bool IsTailscaleIp(IPAddress ip) { var b = ip.GetAddressBytes(); return b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127; }
}
