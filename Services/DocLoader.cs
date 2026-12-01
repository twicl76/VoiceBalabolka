using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UglyToad.PdfPig;
using VoiceBalabolka.Models;

namespace VoiceBalabolka.Services;

public static class DocLoader
{
    public static (string Text, string DetectedEncoding) DecodeBytesAuto(byte[] raw, string encoding = "auto")
    {
        if (!string.Equals(encoding, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var enc = Encoding.GetEncoding(encoding);
            return (enc.GetString(raw), encoding.ToUpperInvariant());
        }

        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return (Encoding.UTF8.GetString(raw, 3, raw.Length - 3), "UTF-8-BOM");
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return (Encoding.Unicode.GetString(raw, 2, raw.Length - 2), "UTF-16 LE");
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            return (Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2), "UTF-16 BE");

        var strictUtf8 = new UTF8Encoding(false, true);
        try
        {
            return (strictUtf8.GetString(raw), "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            // Try CP949 / EUC-KR
        }

        foreach (var codePageName in new[] { "cp949", "euc-kr" })
        {
            try
            {
                var enc = Encoding.GetEncoding(codePageName, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                return (enc.GetString(raw), codePageName.ToUpperInvariant());
            }
            catch (DecoderFallbackException)
            {
            }
            catch (ArgumentException)
            {
            }
        }

        return (Encoding.GetEncoding(949).GetString(raw), "CP949");
    }

    private static string ExtractDocx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("DOCX 내부에 word/document.xml이 없습니다.");
        using var stream = entry.Open();
        var doc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var paragraphs = new List<string>();
        foreach (var p in doc.Descendants(w + "p"))
        {
            var line = string.Concat(p.Descendants(w + "t").Select(t => t.Value)).Trim();
            if (!string.IsNullOrEmpty(line))
                paragraphs.Add(line);
        }
        return string.Join("\n\n", paragraphs);
    }

    private static string StripHtml(string htmlText)
    {
        var text = Regex.Replace(htmlText, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"</(p|div|h[1-6]|li|tr|blockquote|section|article)>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<[^>]+>", "");
        text = WebUtility.HtmlDecode(text);
        text = text.Replace('\u00A0', ' ');
        text = Regex.Replace(text, @"[ \t]+\n", "\n");
        return text;
    }

    private static string ExtractEpub(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entryMap = zip.Entries.ToDictionary(e => e.FullName, e => e, StringComparer.OrdinalIgnoreCase);

        string? opfPath = null;
        if (entryMap.TryGetValue("META-INF/container.xml", out var containerEntry))
        {
            using var s = containerEntry.Open();
            var cdoc = XDocument.Load(s);
            opfPath = cdoc.Descendants()
                .FirstOrDefault(x => x.Name.LocalName == "rootfile")
                ?.Attribute("full-path")?.Value;
        }

        var spineFiles = new List<string>();
        if (!string.IsNullOrEmpty(opfPath) && entryMap.TryGetValue(opfPath, out var opfEntry))
        {
            var opfDir = Path.GetDirectoryName(opfPath)?.Replace('\\', '/') ?? "";
            using var s = opfEntry.Open();
            var odoc = XDocument.Load(s);
            var manifest = odoc.Descendants()
                .Where(x => x.Name.LocalName == "item")
                .ToDictionary(
                    x => x.Attribute("id")?.Value ?? "",
                    x => x.Attribute("href")?.Value ?? ""
                );

            foreach (var itemref in odoc.Descendants().Where(x => x.Name.LocalName == "itemref"))
            {
                var idref = itemref.Attribute("idref")?.Value ?? "";
                if (manifest.TryGetValue(idref, out var href) && !string.IsNullOrEmpty(href))
                {
                    var full = string.IsNullOrEmpty(opfDir) ? href : $"{opfDir}/{href}".TrimStart('/');
                    if (entryMap.ContainsKey(full))
                        spineFiles.Add(full);
                }
            }
        }

        if (spineFiles.Count == 0)
        {
            spineFiles = zip.Entries
                .Select(e => e.FullName)
                .Where(n => n.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase)
                         || n.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                         || n.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var parts = new List<string>();
        foreach (var fname in spineFiles)
        {
            if (!entryMap.TryGetValue(fname, out var entry)) continue;
            using var ms = new MemoryStream();
            using (var es = entry.Open()) es.CopyTo(ms);
            var (htmlStr, _) = DecodeBytesAuto(ms.ToArray(), "auto");
            var clean = StripHtml(htmlStr);
            var lines = clean.Split('\n')
                .Select(ln => ln.Trim())
                .Where(ln => !string.IsNullOrEmpty(ln))
                .ToList();
            if (lines.Count > 0)
                parts.Add(string.Join("\n", lines));
        }

        return string.Join("\n\n", parts);
    }

    private static string ExtractPdf(string path)
    {
        using var document = PdfDocument.Open(path);
        var pages = new List<string>();
        foreach (var page in document.GetPages())
        {
            var txt = (page.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(txt))
                pages.Add(txt);
        }
        return string.Join("\n\n", pages);
    }

    public static (string Text, string DetectedEncoding) LoadDocumentFile(string filePath, string encoding = "auto")
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".docx" => (ExtractDocx(filePath), "DOCX"),
            ".epub" => (ExtractEpub(filePath), "EPUB"),
            ".pdf" => (ExtractPdf(filePath), "PDF"),
            _ => DecodeBytesAuto(File.ReadAllBytes(filePath), encoding)
        };
    }

    private static List<string> SplitLongClause(string text, int maxChars)
    {
        if (text.Length <= maxChars)
            return new List<string> { text };

        var clauses = Regex.Split(text, @"(?<=[,;:\u3001])\s+");
        var output = new List<string>();
        var cur = "";

        foreach (var ch in clauses)
        {
            if (ch.Length > maxChars)
            {
                if (!string.IsNullOrEmpty(cur))
                {
                    output.Add(cur);
                    cur = "";
                }

                var words = ch.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var wbuf = "";
                foreach (var w in words)
                {
                    if (w.Length > maxChars)
                    {
                        if (!string.IsNullOrEmpty(wbuf))
                        {
                            output.Add(wbuf);
                            wbuf = "";
                        }
                        for (int k = 0; k < w.Length; k += maxChars)
                        {
                            var len = Math.Min(maxChars, w.Length - k);
                            var piece = w.Substring(k, len);
                            if (piece.Length == maxChars)
                                output.Add(piece);
                            else
                                wbuf = piece;
                        }
                    }
                    else if (!string.IsNullOrEmpty(wbuf) && wbuf.Length + w.Length + 1 > maxChars)
                    {
                        output.Add(wbuf);
                        wbuf = w;
                    }
                    else
                    {
                        wbuf = string.IsNullOrEmpty(wbuf) ? w : $"{wbuf} {w}".Trim();
                    }
                }
                if (!string.IsNullOrEmpty(wbuf))
                    cur = wbuf;
            }
            else if (!string.IsNullOrEmpty(cur) && cur.Length + ch.Length + 1 > maxChars)
            {
                output.Add(cur);
                cur = ch;
            }
            else
            {
                cur = string.IsNullOrEmpty(cur) ? ch : $"{cur} {ch}".Trim();
            }
        }

        if (!string.IsNullOrEmpty(cur))
            output.Add(cur);

        return output;
    }

    public static List<TextSegment> SplitIntoSegments(
        string text,
        int minMergeChars = 12,
        int maxSegmentChars = 90)
    {
        var paragraphs = Regex.Split(text, @"\r?\n+")
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrEmpty(p))
            .ToList();

        var segments = new List<TextSegment>();
        var sentenceRegex = new Regex(@"[^.!?。！？]+[.!?。！？""”'’)]*");

        foreach (var para in paragraphs)
        {
            var matches = sentenceRegex.Matches(para);
            var rawParts = matches.Count > 0
                ? matches.Select(m => m.Value).ToList()
                : new List<string> { para };

            var mergedPara = new List<string>();
            var buf = "";
            foreach (var part in rawParts)
            {
                var s = part.Trim();
                if (string.IsNullOrEmpty(s))
                    continue;
                if (!string.IsNullOrEmpty(buf))
                {
                    var candidate = $"{buf} {s}";
                    if (buf.Length < minMergeChars && candidate.Length <= maxSegmentChars)
                        buf = candidate;
                    else
                    {
                        mergedPara.Add(buf);
                        buf = s;
                    }
                }
                else
                {
                    buf = s;
                }
            }
            if (!string.IsNullOrEmpty(buf))
                mergedPara.Add(buf);

            var finalPara = new List<string>();
            foreach (var item in mergedPara)
                finalPara.AddRange(SplitLongClause(item, maxSegmentChars));

            for (int i = 0; i < finalPara.Count; i++)
            {
                segments.Add(new TextSegment(
                    Index: segments.Count,
                    Text: finalPara[i],
                    IsParagraphEnd: i == finalPara.Count - 1
                ));
            }
        }

        return segments;
    }
}
