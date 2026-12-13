namespace IOTC_Share.Forms;

public sealed class IncomingFilesForm : Form
{
    private readonly ListView _items = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true };
    public IncomingFilesForm()
    {
        Text = "سجل الملفات المستلمة"; Width = 850; Height = 430; StartPosition = FormStartPosition.CenterParent;
        RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        _items.Columns.Add("الملف", 240); _items.Columns.Add("المرسل", 150); _items.Columns.Add("عنوان الشبكة", 120); _items.Columns.Add("الحجم", 100); _items.Columns.Add("وقت الوصول", 140); _items.Columns.Add("الحالة", 90);
        var note = new Label { Dock = DockStyle.Top, Height = 34, Text = "الملفات التي وصلت إلى هذا الجهاز", TextAlign = ContentAlignment.MiddleCenter, Padding = new Padding(8) };
        Controls.Add(_items); Controls.Add(note);
        _items.CreateControl(); _ = Handle;
    }
    public void AddRequest(string file, string sender, string ip, long bytes, string status)
    {
        if (InvokeRequired) { BeginInvoke(new Action(() => AddRequest(file, sender, ip, bytes, status))); return; }
        string translated = status switch
        {
            "Awaiting approval" => "بانتظار الموافقة", "Accepted" => "تم القبول", "Rejected" => "مرفوض",
            "Received" => "تم الاستلام", "Success" => "ناجح", "Failed" => "فشل", _ => status
        };
        _items.Items.Insert(0, new ListViewItem(new[] { file, sender, ip, $"{bytes / 1024d / 1024:0.##} ميغابايت", DateTime.Now.ToString("g"), translated }));
    }
}
