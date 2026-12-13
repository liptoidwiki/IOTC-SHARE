using System.Net;
using IOTC_Share.Services;
using IOTC_Share.Storage;
using IOTC_Share.Network;
using System.Net.Sockets;

namespace IOTC_Share.Forms;

public sealed class ToolsForm : Form
{
    private readonly AppSettings _settings;
    private readonly ListBox _devices = new() { Dock = DockStyle.Fill };
    private readonly Label _summary = new() { Dock = DockStyle.Bottom, Height = 36, TextAlign = ContentAlignment.MiddleLeft };
    public ToolsForm(AppSettings settings)
    {
        _settings = settings; Text = "إعدادات وأدوات مشاركة الملفات"; Width = 780; Height = 540; StartPosition = FormStartPosition.CenterParent; RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 105, Padding = new Padding(8) };
        Add("سجل الاستلام", () => { new IncomingFilesForm().Show(this); return Task.CompletedTask; });
        Add("سجل النقل والإحصائيات", () => { new HistoryDashboardForm().Show(this); return Task.CompletedTask; });
        Add("إعداد رمز الاقتران", () => { MessageBox.Show("افتح صفحة الإعدادات الرئيسية ثم اختر (تعيين رمز الاقتران). يجب استخدام الرمز نفسه على الجهازين.", "إعداد رمز الاقتران", MessageBoxButtons.OK, MessageBoxIcon.Information); return Task.CompletedTask; });
        Add("إنشاء ملف ZIP", () => { CreateZip(); return Task.CompletedTask; });
        Add("إرسال إلى كل الأجهزة", SendToAll);
        Add("فحص الأجهزة", async () => await PingDevices());
        Add("تحديد مجلد الاستلام", () => { SetDeviceFolder(); return Task.CompletedTask; });
        Add("بصمة هوية الجهاز", () => { ShowIdentity(); return Task.CompletedTask; });
        Controls.Add(_devices); Controls.Add(_summary); Controls.Add(bar);
        foreach (var ip in _settings.PeerIps) _devices.Items.Add($"{_settings.DeviceNames.GetValueOrDefault(ip, ip)} | {ip} | لم يتم الفحص");
        void Add(string text, Func<Task> action)
        {
            var b = new Button { Text = text, Width = 145, Height = 38, Margin = new Padding(5) };
            b.Click += async (_, _) =>
            {
                b.Enabled = false;
                try { await action(); }
                catch (Exception ex) { MessageBox.Show(ex.Message, text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
                finally { if (!IsDisposed) b.Enabled = true; }
            };
            bar.Controls.Add(b);
        }
    }

    private async Task SendToAll()
    {
        if (_settings.PeerIps.Length == 0) { MessageBox.Show("أضف جهازاً واحداً على الأقل أولاً."); return; }
        using var pick = new OpenFileDialog { Multiselect = true, Title = "اختر الملفات لإرسالها إلى كل الأجهزة" };
        if (pick.ShowDialog() != DialogResult.OK) return;
        var targets = _settings.PeerIps.ToArray();
        var results = await Task.WhenAll(targets.Select(async ip =>
        {
            int sent = 0; var errors = new List<string>();
            string? pairingSecret = _settings.OutgoingTrustedIps.Contains(ip) ? null : PromptPairingSecret(ip);
            if (!_settings.OutgoingTrustedIps.Contains(ip) && string.IsNullOrEmpty(pairingSecret))
                return $"{ip}: تم تخطي الجهاز لعدم إدخال رمز الاقتران.";
            foreach (var file in pick.FileNames)
            {
                try
                {
                    using var client = new TcpClient { SendBufferSize = 1024 * 1024, ReceiveBufferSize = 1024 * 1024, NoDelay = true }; await client.ConnectAsync(IPAddress.Parse(ip), _settings.Port);
                    var info = new FileInfo(file);
                    bool receiverTrustedSender = await TransferProtocol.SendAsync(client.GetStream(), file, null, CancellationToken.None, _settings.TransferLimitMbps, pairingSecret);
                    if (receiverTrustedSender)
                    {
                        _settings.OutgoingTrustedIps = _settings.OutgoingTrustedIps.Append(ip).Distinct().ToArray();
                        SettingsStore.Save(_settings);
                    }
                    TransferHistory.Add(new(DateTime.Now, "Outgoing", info.Name, info.Length, _settings.DeviceNames.GetValueOrDefault(ip, ip), ip, "Success")); sent++;
                }
                catch (Exception ex) { errors.Add(Path.GetFileName(file) + ": " + ex.Message); TransferHistory.Add(new(DateTime.Now, "Outgoing", Path.GetFileName(file), File.Exists(file) ? new FileInfo(file).Length : 0, ip, ip, "Failed", ex.Message)); }
            }
            return $"{_settings.DeviceNames.GetValueOrDefault(ip, ip)} ({ip}): {sent}/{pick.FileNames.Length} ملف تم إرساله" + (errors.Count > 0 ? "\n" + string.Join("\n", errors) : "");
        }));
        MessageBox.Show(string.Join("\n\n", results), "نتائج الإرسال إلى الأجهزة");
    }


    private string? PromptPairingSecret(string ip)
    {
        using var form = new Form { Text = "رمز اقتران الجهاز", Width = 400, Height = 165, StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, RightToLeft = RightToLeft.Yes, RightToLeftLayout = true };
        var input = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true, Font = new Font("Segoe UI", 13) };
        var label = new Label { Dock = DockStyle.Top, Height = 48, TextAlign = ContentAlignment.MiddleCenter, Text = $"أدخل رمز الجهاز {ip}" };
        var ok = new Button { Text = "متابعة", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 38 };
        form.Controls.Add(input); form.Controls.Add(label); form.Controls.Add(ok); form.AcceptButton = ok;
        if (form.ShowDialog(this) != DialogResult.OK || !PairingService.IsValidSecret(input.Text)) return null;
        return input.Text;
    }

    private void SetDeviceFolder()
    {
        if (_devices.SelectedIndex < 0 || _devices.SelectedIndex >= _settings.PeerIps.Length) { MessageBox.Show("اختر جهازاً من القائمة أولاً."); return; }
        string ip = _settings.PeerIps[_devices.SelectedIndex];
        using var folder = new FolderBrowserDialog { Description = "اختر مجلد الاستلام على هذا الجهاز" };
        if (folder.ShowDialog() != DialogResult.OK) return;
        _settings.DeviceReceiveFolders[ip] = folder.SelectedPath; SettingsStore.Save(_settings);
        MessageBox.Show($"تم حفظ مجلد الاستلام للجهاز {ip}. هذا الإعداد محلي على هذا الجهاز، ويجب ضبط مجلد الاستلام على الجهاز الآخر بشكل مستقل.");
    }

    private void CreateZip()
    {
        using var pick = new OpenFileDialog { Multiselect = true, Title = "اختر الملفات لضغطها" }; if (pick.ShowDialog() != DialogResult.OK) return;
        using var save = new SaveFileDialog { Filter = "ملف ZIP|*.zip", FileName = "iotc-transfer.zip" }; if (save.ShowDialog() != DialogResult.OK) return;
        CompressionService.CreateArchive(pick.FileNames, save.FileName, System.IO.Compression.CompressionLevel.Optimal); MessageBox.Show("تم إنشاء ملف ZIP.");
    }
    private async Task PingDevices()
    {
        _devices.Items.Clear(); foreach (var ip in _settings.PeerIps)
        {
            var state = await DeviceMonitor.PingAsync(ip); var name = _settings.DeviceNames.GetValueOrDefault(ip, ip);
            _devices.Items.Add($"{name} | {ip} | {(state.Online ? $"متصل · {state.RoundtripMs} مللي ثانية" : "غير متصل أو الفحص محجوب")}");
        }
        _summary.Text = $"آخر فحص: {DateTime.Now:g} · قد تمنع إعدادات الشبكة فحص الاتصال.";
    }
    private void ShowIdentity()
    {
        using var cert = TlsIdentity.LoadOrCreate(); MessageBox.Show($"تم إنشاء أو تحميل شهادة الجهاز.\nبصمة SHA-256:\n{TlsIdentity.Fingerprint(cert)}\n\nتنبيه: عرض البصمة لا يعني أن الاتصال الحالي مشفر. يلزم تفعيل التشفير على الجهازين.", "هوية الجهاز");
    }
}
