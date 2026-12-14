using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.Reporting;

public sealed class ReportData
{
    public SystemSnapshot? Snapshot { get; set; }
    public ScanResult? Scan { get; set; }
    public ScanResult? PreviousScan { get; set; }
    public IReadOnlyList<HistoryEntry> Changes { get; set; } = Array.Empty<HistoryEntry>();
    public IReadOnlyList<BenchmarkResult> Benchmarks { get; set; } = Array.Empty<BenchmarkResult>();
    public string Title { get; set; } = "Relatório de diagnóstico do computador";
    public string? TechnicianName { get; set; }
    public string? ClientName { get; set; }
    public bool Anonymize { get; set; } = true;
    /// <summary>Identificador anônimo do computador (hash), útil para técnicos com vários computadores por cliente.</summary>
    public string? MachineId { get; set; }
    /// <summary>Logotipo (PNG/JPG até 1 MB) incorporado no relatório HTML — edição Technician.</summary>
    public string? LogoPath { get; set; }

    public static string? LogoDataUri(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var mime = ext switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", _ => null };
        if (mime == null || new FileInfo(path).Length > 1024 * 1024) return null;
        return $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
    }
}

/// <summary>Gera relatórios profissionais em HTML, PDF, TXT, CSV e JSON, com opção de anonimização.</summary>
public static class ReportGenerator
{
    public static string Generate(ReportData d, string format, string folder)
    {
        Directory.CreateDirectory(folder);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var path = Path.Combine(folder, $"PXOptimize-relatorio-{stamp}.{format.ToLowerInvariant()}");
        switch (format.ToUpperInvariant())
        {
            case "HTML": File.WriteAllText(path, Html(d), Encoding.UTF8); break;
            case "TXT": File.WriteAllText(path, Text(d), Encoding.UTF8); break;
            case "JSON": File.WriteAllText(path, Json(d), Encoding.UTF8); break;
            case "CSV": File.WriteAllText(path, Csv(d), new UTF8Encoding(true)); break;
            case "PDF": SimplePdf.Write(path, d.Title, Text(d)); break;
            default: throw new ArgumentException("Formato não suportado.");
        }
        return path;
    }

    private static string A(ReportData d, string s) => d.Anonymize ? Anonymizer.Apply(s) : s;

    public static string Text(ReportData d)
    {
        var sb = new StringBuilder();
        var s = d.Snapshot;
        sb.AppendLine(d.Title.ToUpperInvariant());
        sb.AppendLine($"Gerado em {DateTime.Now:dd/MM/yyyy HH:mm} pelo PX Optimize");
        if (!string.IsNullOrWhiteSpace(d.ClientName)) sb.AppendLine($"Cliente: {d.ClientName}");
        if (!string.IsNullOrWhiteSpace(d.TechnicianName)) sb.AppendLine($"Técnico: {d.TechnicianName}");
        sb.AppendLine();
        sb.AppendLine("1. IDENTIFICAÇÃO DO COMPUTADOR");
        if (s != null)
        {
            sb.AppendLine($"Computador: {s.Os.ComputerName}");
            if (!string.IsNullOrEmpty(d.MachineId)) sb.AppendLine($"Identificador do computador: {d.MachineId}");
            sb.AppendLine($"Fabricante/modelo: {s.Os.Manufacturer} {s.Os.Model}");
            sb.AppendLine($"Sistema: {s.Os.Caption} {s.Os.DisplayVersion} (build {s.Os.Build}), {s.Os.Architecture}");
        }
        sb.AppendLine();
        sb.AppendLine("2. RESUMO EXECUTIVO");
        if (d.Scan != null)
        {
            sb.AppendLine($"Pontuação de saúde: {d.Scan.Health.Score}/100 — {d.Scan.Health.ClassText} ({d.Scan.Mode.Text()} em {d.Scan.FinishedAt:dd/MM/yyyy HH:mm}).");
            sb.AppendLine($"Itens encontrados: {d.Scan.Issues.Count} (críticos/altos: {d.Scan.Issues.Count(i => i.Severity >= Severity.Alta)}).");
            if (d.PreviousScan != null) sb.AppendLine($"Comparação com a análise anterior ({d.PreviousScan.FinishedAt:dd/MM/yyyy}): pontuação {d.PreviousScan.Health.Score} → {d.Scan.Health.Score}; itens {d.PreviousScan.Issues.Count} → {d.Scan.Issues.Count}.");
        }
        else sb.AppendLine("Nenhuma análise realizada ainda.");
        sb.AppendLine();
        sb.AppendLine("3. CONFIGURAÇÃO DE HARDWARE");
        if (s != null)
        {
            sb.AppendLine($"Processador: {s.Cpu.Name} — {s.Cpu.Cores} núcleos / {s.Cpu.Threads} threads, {s.Cpu.MaxClockMhz} MHz");
            foreach (var g in s.Gpus) sb.AppendLine($"Vídeo: {g.Name} — {(g.VramBytes.HasValue ? Fmt.Bytes(g.VramBytes.Value) : NA.Text)} VRAM, driver {g.DriverVersion} ({g.DriverDate})");
            sb.AppendLine($"Memória: {Fmt.Bytes(s.Memory.TotalBytes)} {s.Memory.Type} — {s.Memory.SlotsUsed} de {s.Memory.SlotsTotal?.ToString() ?? "?"} slots");
            sb.AppendLine($"Placa-mãe: {s.Board.Manufacturer} {s.Board.Product}; BIOS {s.Board.BiosVersion} ({s.Board.BiosDate}); {s.Board.FirmwareType}; Secure Boot: {s.Board.SecureBoot}");
            foreach (var x in s.Disks) sb.AppendLine($"Disco: {x.Model} — {x.KindText}, {Fmt.Bytes(x.SizeBytes)}, saúde {x.HealthStatus}");
            foreach (var v in s.Volumes) sb.AppendLine($"Volume {v.Letter}: {Fmt.Bytes(v.FreeBytes)} livres de {Fmt.Bytes(v.TotalBytes)} ({v.FreePercent:0.#}%)");
            if (s.Battery.Present) sb.AppendLine($"Bateria: {s.Battery.ChargePercent}% — desgaste {(s.Battery.WearPercent.HasValue ? $"{s.Battery.WearPercent:0.#}%" : NA.Text)}");
        }
        sb.AppendLine();
        sb.AppendLine("4. ESTADO DO SISTEMA (FATORES DA PONTUAÇÃO)");
        if (d.Scan != null) foreach (var f in d.Scan.Health.Factors) sb.AppendLine($"- {f.Name}: {f.PointsText} — {f.Explanation}");
        sb.AppendLine();
        sb.AppendLine("5. PROBLEMAS ENCONTRADOS E EVIDÊNCIAS");
        if (d.Scan != null)
            foreach (var i in d.Scan.Issues)
            {
                sb.AppendLine($"[{i.SeverityText}] {i.Title} ({i.ConfidenceText})");
                sb.AppendLine($"  {i.Description}");
                foreach (var e in i.Evidence.Where(e => !string.IsNullOrWhiteSpace(e))) sb.AppendLine($"  • {e}");
                sb.AppendLine($"  Recomendação: {i.Recommendation}");
            }
        sb.AppendLine();
        sb.AppendLine("6. SOLUÇÕES APLICADAS (HISTÓRICO)");
        foreach (var h in d.Changes.Take(50)) sb.AppendLine($"{h.Timestamp:dd/MM/yyyy HH:mm} — {h.Category}: {h.Action} — {h.Details} [{h.Result}]");
        if (d.Changes.Count == 0) sb.AppendLine("Nenhuma alteração registrada.");
        sb.AppendLine();
        sb.AppendLine("7. BENCHMARKS");
        foreach (var b in d.Benchmarks.Take(20)) sb.AppendLine($"{b.Timestamp:dd/MM/yyyy} — {b.Test}: {b.Value.ToString("0.##", Fmt.PtBr)} {b.Unit} ({b.Methodology})");
        if (d.Benchmarks.Count == 0) sb.AppendLine("Nenhum benchmark executado.");
        sb.AppendLine();
        sb.AppendLine("8. RECOMENDAÇÕES");
        if (d.Scan != null) foreach (var r in d.Scan.Issues.Where(i => i.Severity >= Severity.Media).Select(i => i.Recommendation).Distinct()) sb.AppendLine($"- {r}");
        sb.AppendLine("- Mantenha o Windows e os drivers atualizados e faça backups regulares.");
        return A(d, sb.ToString());
    }

    public static string Html(ReportData d)
    {
        string E(string s) => WebUtility.HtmlEncode(A(d, s));
        var s = d.Snapshot;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>").Append(E(d.Title)).Append("</title><style>")
          .Append("body{font-family:'Segoe UI',Arial,sans-serif;background:#f5f7fb;color:#0f172a;margin:0;padding:32px}main{max-width:960px;margin:auto;background:#fff;border-radius:12px;padding:32px;box-shadow:0 2px 12px rgba(0,0,0,.06)}")
          .Append("h1{color:#1d4ed8;margin:0 0 4px}h2{border-bottom:2px solid #e2e8f0;padding-bottom:6px;margin-top:32px;color:#111827}table{width:100%;border-collapse:collapse;margin:8px 0}td,th{border-bottom:1px solid #e5e7eb;padding:6px 8px;text-align:left;vertical-align:top;font-size:14px}")
          .Append(".score{font-size:48px;font-weight:700}.sev-Critica,.sev-Alta{color:#dc2626}.sev-Media{color:#d97706}.sev-Baixa{color:#2563eb}.sev-Informativo{color:#64748b}.muted{color:#64748b;font-size:13px}.ev{margin:0;padding-left:18px;color:#334155;font-size:13px}")
          .Append("@media print{body{background:#fff;padding:0}main{box-shadow:none}}</style></head><body><main>");
        if (ReportData.LogoDataUri(d.LogoPath) is { } logo) sb.Append($"<img src=\"{logo}\" alt=\"Logotipo\" style=\"max-height:72px;max-width:260px;float:right\">");
        sb.Append($"<h1>{E(d.Title)}</h1><p class=\"muted\">Gerado em {DateTime.Now:dd/MM/yyyy HH:mm} pelo PX Optimize{(d.Anonymize ? " — dados pessoais anonimizados" : "")}</p>");
        if (!string.IsNullOrWhiteSpace(d.ClientName) || !string.IsNullOrWhiteSpace(d.TechnicianName))
            sb.Append($"<p>Cliente: <b>{E(d.ClientName ?? "—")}</b> · Técnico: <b>{E(d.TechnicianName ?? "—")}</b></p>");
        sb.Append("<h2>Identificação do computador</h2><table>");
        if (s != null)
        {
            Row("Computador", s.Os.ComputerName); if (!string.IsNullOrEmpty(d.MachineId)) Row("Identificador do computador", d.MachineId); Row("Fabricante/modelo", $"{s.Os.Manufacturer} {s.Os.Model}"); Row("Sistema", $"{s.Os.Caption} {s.Os.DisplayVersion} (build {s.Os.Build})");
        }
        sb.Append("</table><h2>Resumo executivo</h2>");
        if (d.Scan != null)
        {
            sb.Append($"<p><span class=\"score\">{d.Scan.Health.Score}</span>/100 — <b>{E(d.Scan.Health.ClassText)}</b><br><span class=\"muted\">{E(d.Scan.Mode.Text())} em {d.Scan.FinishedAt:dd/MM/yyyy HH:mm}. {d.Scan.Issues.Count} item(ns) encontrados.</span></p>");
            if (d.PreviousScan != null) sb.Append($"<p>Antes e depois: pontuação <b>{d.PreviousScan.Health.Score} → {d.Scan.Health.Score}</b>; itens {d.PreviousScan.Issues.Count} → {d.Scan.Issues.Count}.</p>");
            sb.Append("<table><tr><th>Fator</th><th>Pontos</th><th>Critério e valor medido</th></tr>");
            foreach (var f in d.Scan.Health.Factors) sb.Append($"<tr><td>{E(f.Name)}</td><td>{E(f.PointsText)}</td><td>{E(f.Explanation)}</td></tr>");
            sb.Append("</table>");
        }
        else sb.Append("<p>Nenhuma análise realizada.</p>");
        sb.Append("<h2>Configuração de hardware</h2><table>");
        if (s != null)
        {
            Row("Processador", $"{s.Cpu.Name} — {s.Cpu.Cores} núcleos / {s.Cpu.Threads} threads");
            foreach (var g in s.Gpus) Row("Placa de vídeo", $"{g.Name} — {(g.VramBytes.HasValue ? Fmt.Bytes(g.VramBytes.Value) : NA.Text)} VRAM — driver {g.DriverVersion} ({g.DriverDate})");
            Row("Memória", $"{Fmt.Bytes(s.Memory.TotalBytes)} {s.Memory.Type} — {s.Memory.SlotsUsed}/{s.Memory.SlotsTotal?.ToString() ?? "?"} slots");
            Row("Placa-mãe", $"{s.Board.Manufacturer} {s.Board.Product} — BIOS {s.Board.BiosVersion} ({s.Board.BiosDate}), {s.Board.FirmwareType}");
            foreach (var x in s.Disks) Row("Disco", $"{x.Model} — {x.KindText}, {Fmt.Bytes(x.SizeBytes)}, saúde: {x.HealthStatus}");
            foreach (var v in s.Volumes) Row($"Volume {v.Letter}", $"{Fmt.Bytes(v.FreeBytes)} livres de {Fmt.Bytes(v.TotalBytes)} ({v.FreePercent:0.#}%)");
        }
        sb.Append("</table><h2>Problemas encontrados</h2>");
        if (d.Scan != null && d.Scan.Issues.Count > 0)
        {
            sb.Append("<table><tr><th>Gravidade</th><th>Problema e evidências</th><th>Recomendação</th></tr>");
            foreach (var i in d.Scan.Issues)
            {
                sb.Append($"<tr><td class=\"sev-{i.Severity}\"><b>{E(i.SeverityText)}</b><br><span class=\"muted\">{E(i.ConfidenceText)}</span></td><td><b>{E(i.Title)}</b><br>{E(i.Description)}<ul class=\"ev\">");
                foreach (var e in i.Evidence.Where(e => !string.IsNullOrWhiteSpace(e))) sb.Append($"<li>{E(e)}</li>");
                sb.Append($"</ul></td><td>{E(i.Recommendation)}</td></tr>");
            }
            sb.Append("</table>");
        }
        else sb.Append("<p>Nenhum problema registrado.</p>");
        sb.Append("<h2>Soluções aplicadas</h2><table><tr><th>Data</th><th>Ação</th><th>Detalhes</th><th>Resultado</th></tr>");
        foreach (var h in d.Changes.Take(50)) sb.Append($"<tr><td>{h.Timestamp:dd/MM/yyyy HH:mm}</td><td>{E(h.Category + ": " + h.Action)}</td><td>{E(h.Details)}</td><td>{E(h.Result)}</td></tr>");
        sb.Append("</table><h2>Benchmarks</h2><table><tr><th>Data</th><th>Teste</th><th>Resultado</th><th>Metodologia</th></tr>");
        foreach (var b in d.Benchmarks.Take(20)) sb.Append($"<tr><td>{b.Timestamp:dd/MM/yyyy}</td><td>{E(b.Test)}</td><td>{b.Value.ToString("0.##", Fmt.PtBr)} {E(b.Unit)}</td><td>{E(b.Methodology)}</td></tr>");
        sb.Append("</table><p class=\"muted\">Relatório gerado localmente. O PX Optimize não substitui um antivírus nem diagnóstico presencial de hardware.</p></main></body></html>");
        return sb.ToString();

        void Row(string k, string v) => sb.Append($"<tr><th style=\"width:200px\">{E(k)}</th><td>{E(v)}</td></tr>");
    }

    public static string Json(ReportData d)
    {
        var json = JsonSerializer.Serialize(new { d.Title, geradoEm = DateTime.Now, d.ClientName, d.TechnicianName, sistema = d.Snapshot, analise = d.Scan, analiseAnterior = d.PreviousScan, alteracoes = d.Changes, benchmarks = d.Benchmarks },
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return A(d, json);
    }

    public static string Csv(ReportData d)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Gravidade;Confiança;Categoria;Problema;Descrição;Evidências;Recomendação;Reversível\r\n");
        if (d.Scan != null)
            foreach (var i in d.Scan.Issues)
                sb.Append(string.Join(";", Q(i.SeverityText), Q(i.ConfidenceText), Q(i.Category), Q(i.Title), Q(i.Description), Q(string.Join(" | ", i.Evidence)), Q(i.Recommendation), Q(i.ReversibleText))).Append("\r\n");
        return A(d, sb.ToString());
    }
}

/// <summary>Gerador de PDF mínimo (texto, fonte Helvetica, codificação WinAnsi com acentos do português), sem dependências externas.</summary>
public static class SimplePdf
{
    public static void Write(string path, string title, string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = Encoding.GetEncoding(1252);
        var lines = new List<string>();
        foreach (var raw in text.Replace("\r", "").Split('\n')) lines.AddRange(Wrap(raw, 95));
        const int perPage = 60;
        var pages = lines.Chunk(perPage).ToList();
        if (pages.Count == 0) pages.Add(Array.Empty<string>());

        var objects = new List<byte[]>();
        var pageIds = new List<int>();
        // 1: catálogo, 2: páginas, 3: fonte; depois pares (conteúdo, página)
        var firstPageObj = 4;
        for (var i = 0; i < pages.Count; i++) pageIds.Add(firstPageObj + i * 2 + 1);
        objects.Add(enc.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"));
        objects.Add(enc.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", pageIds.Select(p => $"{p} 0 R"))}] /Count {pages.Count} >>"));
        objects.Add(enc.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
        for (var i = 0; i < pages.Count; i++)
        {
            var content = new StringBuilder("BT /F1 9 Tf 12 TL 40 800 Td\n");
            content.Append($"({Esc($"{title} — página {i + 1} de {pages.Count}")}) Tj T* T*\n");
            foreach (var l in pages[i]) content.Append($"({Esc(l)}) Tj T*\n");
            content.Append("ET");
            var bytes = enc.GetBytes(content.ToString());
            var stream = new List<byte>();
            stream.AddRange(enc.GetBytes($"<< /Length {bytes.Length} >>\nstream\n"));
            stream.AddRange(bytes);
            stream.AddRange(enc.GetBytes("\nendstream"));
            objects.Add(stream.ToArray());
            objects.Add(enc.GetBytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {firstPageObj + i * 2} 0 R >>"));
        }
        using var fs = new FileStream(path, FileMode.Create);
        void W(string s) { var b = enc.GetBytes(s); fs.Write(b); }
        W("%PDF-1.4\n%âãÏÓ\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(fs.Position);
            W($"{i + 1} 0 obj\n"); fs.Write(objects[i]); W("\nendobj\n");
        }
        var xref = fs.Position;
        W($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o.ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");
        W($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
    }

    private static string Esc(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)").Replace("•", "-").Replace("—", "-").Replace("→", "->").Replace("✔", "OK").Replace("⚠", "!");

    private static IEnumerable<string> Wrap(string line, int width)
    {
        if (line.Length <= width) { yield return line; yield break; }
        var words = line.Split(' ');
        var cur = new StringBuilder();
        foreach (var w in words)
        {
            if (cur.Length + w.Length + 1 > width && cur.Length > 0) { yield return cur.ToString(); cur.Clear().Append("   "); }
            cur.Append(w).Append(' ');
        }
        if (cur.Length > 0) yield return cur.ToString().TrimEnd();
    }
}
