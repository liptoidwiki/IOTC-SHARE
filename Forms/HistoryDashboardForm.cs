using System.IO.Compression;
using System.Text;
using System.Xml;
using IOTC_Share.Storage;
using IOTC_Share.Services;

namespace IOTC_Share.Forms;

public sealed class HistoryDashboardForm : Form
{
    private readonly DataGridView _grid = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
    private readonly TextBox _search = new() { Width = 220, PlaceholderText = "ابحث عن ملف أو جهاز أو عنوان شبكة..." };
    private readonly ComboBox _direction = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _status = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly List<TransferRecord> _records = new();
    private readonly Label _stats = new() { AutoSize = true, Padding = new Padding(10) };
    public HistoryDashboardForm()
    {
        Text = "سجل النقل والإحصائيات - IOTC"; Width = 1050; Height = 650; StartPosition = FormStartPosition.CenterParent;
        _direction.Items.AddRange(new object[] { "الكل", "استلام", "إرسال" }); _direction.SelectedIndex = 0;
        _status.Items.AddRange(new object[] { "كل الحالات", "ناجح", "فشل", "مرفوض" }); _status.SelectedIndex = 0;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8) };
        var csv = new Button { Text = "تصدير CSV" }; csv.Click += (_, _) => ExportCsv();
        var xlsx = new Button { Text = "تصدير Excel" }; xlsx.Click += (_, _) => ExportXlsx();
        var pdf = new Button { Text = "تصدير PDF" }; pdf.Click += (_, _) => ExportPdf();
        top.Controls.AddRange(new Control[] { _search, _direction, _status, csv, xlsx, pdf });
        Controls.Add(_grid); Controls.Add(_stats); Controls.Add(top); RightToLeft = RightToLeft.Yes; RightToLeftLayout = true;
        _search.TextChanged += (_, _) => RefreshRows(); _direction.SelectedIndexChanged += (_, _) => RefreshRows(); _status.SelectedIndexChanged += (_, _) => RefreshRows();
        LoadRecords(); RefreshRows();
    }
    private void LoadRecords()
    {
        var path = TransferHistory.LogPath; if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            try { var c = ParseCsv(line); if (c.Count < 7) continue; _records.Add(new(DateTime.Parse(c[0]), c[1], c[2], long.Parse(c[3]), c[4], c[5], c[6], c.Count > 7 ? c[7] : "")); } catch { }
        }
    }
    private void RefreshRows()
    {
        var q = _search.Text.Trim();
        var rows = _records.Where(r => (_direction.SelectedIndex == 0 || (_direction.SelectedIndex == 1 ? r.Direction == "Incoming" : r.Direction == "Outgoing")) &&
            (_status.SelectedIndex == 0 || (_status.SelectedIndex == 1 ? r.Status == "Success" : _status.SelectedIndex == 2 ? r.Status == "Failed" : r.Status == "Rejected")) &&
            (q.Length == 0 || $"{r.FileName} {r.Device} {r.Ip} {r.Details}".Contains(q, StringComparison.OrdinalIgnoreCase))).OrderByDescending(r => r.Time).ToList();
        _grid.DataSource = rows.Select(r => new { الوقت = r.Time, النوع = r.Direction == "Incoming" ? "استلام" : "إرسال", الملف = r.FileName,
            الحجم_ميغابايت = Math.Round(r.Bytes / 1024d / 1024, 2), الجهاز = r.Device, عنوان_الشبكة = r.Ip,
            الحالة = r.Status == "Success" ? "ناجح" : r.Status == "Failed" ? "فشل" : r.Status == "Rejected" ? "مرفوض" : r.Status, التفاصيل = r.Details }).ToList();
        _stats.Text = $"الإجمالي: {_records.Count}   ·   المعروض: {rows.Count}   ·   الناجح: {_records.Count(x => x.Status == "Success")}   ·   الفاشل: {_records.Count(x => x.Status == "Failed")}   ·   البيانات: {_records.Sum(x => x.Bytes) / 1024d / 1024:0.##} ميغابايت";
    }
    private static List<string> ParseCsv(string line)
    {
        var result = new List<string>(); var sb = new StringBuilder(); bool quote = false;
        for (int i = 0; i < line.Length; i++) { char c = line[i]; if (c == '"' && quote && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else if (c == '"') quote = !quote; else if (c == ',' && !quote) { result.Add(sb.ToString()); sb.Clear(); } else sb.Append(c); } result.Add(sb.ToString()); return result;
    }
    private void ExportCsv() { if (!File.Exists(TransferHistory.LogPath)) { MessageBox.Show("لا يوجد سجل نقل بعد."); return; } using var d = new SaveFileDialog { Filter = "ملف CSV|*.csv", FileName = "سجل-النقل.csv" }; if (d.ShowDialog() != DialogResult.OK) return; File.Copy(TransferHistory.LogPath, d.FileName, true); }
    private void ExportXlsx()
    {
        using var d = new SaveFileDialog { Filter = "ملف Excel|*.xlsx", FileName = "سجل-النقل.xlsx" }; if (d.ShowDialog() != DialogResult.OK) return;
        using var fs = File.Create(d.FileName); using var z = new ZipArchive(fs, ZipArchiveMode.Create);
        Add(z, "[Content_Types].xml", "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
        Add(z, "_rels/.rels", "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add(z, "xl/workbook.xml", "<?xml version=\"1.0\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"السجل\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        Add(z, "xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
        var sb = new StringBuilder("<?xml version=\"1.0\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        string[] headers = ["الوقت", "الاتجاه", "اسم الملف", "الحجم بالبايت", "الجهاز", "عنوان الشبكة", "الحالة", "التفاصيل"]; Row(1, headers);
        int n = 2; foreach (var r in _records) Row(n++, [r.Time.ToString("O"), r.Direction, r.FileName, r.Bytes.ToString(), r.Device, r.Ip, r.Status, r.Details]); sb.Append("</sheetData></worksheet>"); Add(z, "xl/worksheets/sheet1.xml", sb.ToString());
        void Row(int index, string[] values) { sb.Append($"<row r=\"{index}\">"); for (int i = 0; i < values.Length; i++) { string cell = ((char)('A' + i)).ToString() + index; sb.Append($"<c r=\"{cell}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{XmlEscape(values[i])}</t></is></c>"); } sb.Append("</row>"); }
    }
    private static string XmlEscape(string s) => System.Security.SecurityElement.Escape(s) ?? "";
    private static void Add(ZipArchive z, string name, string content) { using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false)); w.Write(content); }
    private void ExportPdf()
    {
        using var d = new SaveFileDialog { Filter = "ملف PDF|*.pdf", FileName = "سجل-النقل.pdf" }; if (d.ShowDialog() != DialogResult.OK) return;
        var lines = new List<string> { "سجل نقل الملفات - IOTC SHARE", $"تاريخ الإنشاء: {DateTime.Now:g}", $"عدد السجلات: {_records.Count}", "" };
        lines.AddRange(_records.OrderByDescending(x => x.Time).Take(500).Select(x => $"{x.Time:g} | {(x.Direction == "Incoming" ? "استلام" : "إرسال")} | {x.FileName} | {x.Bytes} بايت | {x.Device} | {x.Status}"));
        MinimalPdf.Write(d.FileName, lines);
    }
}
