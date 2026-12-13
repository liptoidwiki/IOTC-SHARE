using System.Text;

namespace IOTC_Share.Services;

// Small dependency-free PDF text report writer. Uses Helvetica and replaces unsupported glyphs safely.
public static class MinimalPdf
{
    public static void Write(string path, IEnumerable<string> source)
    {
        var lines = source.Select(s => new string(s.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray())).ToArray();
        var pages = lines.Chunk(48).ToArray(); var objects = new List<byte[]>();
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(Encoding.ASCII.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages.Length).Select(i => $"{4 + i * 2} 0 R"))}] /Count {pages.Length} >>"));
        objects.Add(Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        for (int i = 0; i < pages.Length; i++)
        {
            objects.Add(Encoding.ASCII.GetBytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>"));
            var content = new StringBuilder("BT /F1 9 Tf 35 560 Td 12 TL ");
            foreach (var line in pages[i]) content.Append('(').Append(line.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")).Append(") Tj T*");
            content.Append(" ET"); var bytes = Encoding.ASCII.GetBytes(content.ToString());
            objects.Add(Encoding.ASCII.GetBytes($"<< /Length {bytes.Length} >>\nstream\n{Encoding.ASCII.GetString(bytes)}\nendstream"));
        }
        using var fs = File.Create(path); WriteAscii(fs, "%PDF-1.4\n"); var offsets = new List<long> { 0 };
        for (int i = 0; i < objects.Count; i++) { offsets.Add(fs.Position); WriteAscii(fs, $"{i + 1} 0 obj\n"); fs.Write(objects[i]); WriteAscii(fs, "\nendobj\n"); }
        long xref = fs.Position; WriteAscii(fs, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"); foreach (var o in offsets.Skip(1)) WriteAscii(fs, $"{o:0000000000} 00000 n \n"); WriteAscii(fs, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
    }
    private static void WriteAscii(Stream s, string text) { var b = Encoding.ASCII.GetBytes(text); s.Write(b); }
}
