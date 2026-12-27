using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Kutuva.Application.Invoicing;

namespace Kutuva.Infrastructure.Invoicing;

// Built-in deterministic e-Arsiv / e-Fatura simulator with minimal valid PDF 1.4 output (zero external dependencies).
public sealed class SimulatorInvoiceProvider : IInvoiceProvider
{
    readonly ConcurrentDictionary<string, InvoiceResult> issued = new(StringComparer.Ordinal);

    public string Name => "simulator";

    public Task<InvoiceResult> IssueAsync(InvoiceDraft draft, CancellationToken ct)
    {
        var result = issued.GetOrAdd(draft.DedupKey, _ =>
        {
            var shortId = draft.InvoiceId.ToString("N")[..6].ToUpperInvariant();
            var number = $"KTV{DateTime.UtcNow:yyyyMMdd}{shortId}";
            var pref = $"SIM-INV-{draft.InvoiceId:N}"[..20];
            return new InvoiceResult(pref, number, "issued");
        });
        return Task.FromResult(result);
    }

    public Task<InvoiceResult?> FindAsync(string dedupKey, CancellationToken ct) =>
        Task.FromResult(issued.TryGetValue(dedupKey, out var found) ? found : null);

    public Task<byte[]> GetPdfAsync(InvoiceDraft draft, string providerRef, string invoiceNumber, CancellationToken ct)
    {
        var lines = new List<string>
        {
            "KUTUVA E-ARSIV / E-FATURA (SIMULATOR)",
            $"Fatura No: {CleanPdf(invoiceNumber)}",
            $"Referans: {CleanPdf(providerRef)}",
            $"Siparis No: {draft.OrderId}",
            $"Tur: {(draft.Kind == "commission" ? "Pazaryeri Komisyon Faturasi" : "Satis Faturasi")}",
            $"Duzenleyen: {CleanPdf(draft.IssuerSellerId)}",
            "------------------------------------------------------------"
        };
        foreach (var l in draft.Lines)
        {
            var lineTotal = (l.UnitPriceKurus * l.Quantity) / 100m;
            var vatPct = l.VatBps / 100m;
            lines.Add($"{CleanPdf(l.Name)} x{l.Quantity} (KDV %{vatPct:F0}) = {lineTotal.ToString("F2", CultureInfo.InvariantCulture)} TL");
        }
        lines.Add("------------------------------------------------------------");
        lines.Add($"GENEL TOPLAM (KDV DAHIL): {(draft.TotalKurus / 100m).ToString("F2", CultureInfo.InvariantCulture)} TL");
        return Task.FromResult(BuildMinimalPdf(lines));
    }

    static string CleanPdf(string text)
    {
        if (string.IsNullOrEmpty(text)) return "-";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            var mapped = ch switch
            {
                'ğ' => 'g', 'Ğ' => 'G', 'ü' => 'u', 'Ü' => 'U',
                'ş' => 's', 'Ş' => 'S', 'ı' => 'i', 'İ' => 'I',
                'ö' => 'o', 'Ö' => 'O', 'ç' => 'c', 'Ç' => 'C',
                '(' or ')' or '\\' => ' ',
                _ => ch is >= (char)32 and <= (char)126 ? ch : ' '
            };
            sb.Append(mapped);
        }
        return sb.ToString();
    }

    static byte[] BuildMinimalPdf(IReadOnlyList<string> textLines)
    {
        var content = new StringBuilder();
        content.AppendLine("BT");
        content.AppendLine("/F1 11 Tf");
        content.AppendLine("48 770 Td");
        content.AppendLine("16 TL");
        foreach (var line in textLines)
        {
            var trimmed = line.Length > 84 ? line[..84] : line;
            content.AppendLine($"({trimmed}) Tj T*");
        }
        content.AppendLine("ET");
        var streamBytes = Encoding.ASCII.GetBytes(content.ToString());

        using var ms = new MemoryStream();
        var offsets = new List<long> { 0 };
        void WriteAscii(string s) => ms.Write(Encoding.ASCII.GetBytes(s));

        WriteAscii("%PDF-1.4\n");

        offsets.Add(ms.Position);
        WriteAscii("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n");

        offsets.Add(ms.Position);
        WriteAscii("2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n");

        offsets.Add(ms.Position);
        WriteAscii("3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >> endobj\n");

        offsets.Add(ms.Position);
        WriteAscii("4 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Courier >> endobj\n");

        offsets.Add(ms.Position);
        WriteAscii($"5 0 obj << /Length {streamBytes.Length} >> stream\n");
        ms.Write(streamBytes);
        WriteAscii("\nendstream endobj\n");

        var xrefPos = ms.Position;
        WriteAscii($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");

        WriteAscii($"trailer << /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }
}
