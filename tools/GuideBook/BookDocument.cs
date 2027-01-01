using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace GuideBook
{
    /// <summary>
    /// Lays out one guide book (A4, printable in black and white): cover, contents with page numbers and an
    /// "I want to..." list, one part divider per part, the chapters (running header = chapter title,
    /// page numbers in the footer, every feature kept on one page), and an index of terms with pages.
    /// One colour only: the program's dark green, readable as dark grey on a black-and-white printer.
    /// </summary>
    public sealed class BookDocument
    {
        private const string Green = "#057A55";       // the program's BrandText green
        private const string GreenSoft = "#E2F5EC";   // the program's soft green (prints as a light grey)
        private const string Ink = "#1F2A26";
        private const string Grey = "#5B6660";
        private const float ImageMaxHeight = 260;
        private const float ImageMaxWidth = 460;

        private readonly Book _b;
        private readonly string _imgDir;
        private readonly string _version;
        private readonly string _logo;
        public List<string> MissingImages = new List<string>();

        public BookDocument(Book b, string imageDir, string version, string logoPath)
        {
            _b = b; _imgDir = imageDir; _version = version; _logo = logoPath;
        }

        private string T(string s) => _b.Rtl ? Bidi.Rtl(s ?? "") : (s ?? "");

        public void Write(string path)
        {
            Fonts.Register();
            Document.Create(c =>
            {
                Cover(c);
                Contents(c);
                foreach (var part in _b.Parts)
                {
                    PartPage(c, part);
                    foreach (var ch in part.Chapters) ChapterPages(c, ch);
                }
                IndexPages(c);
            }).GeneratePdf(path);
        }

        private void Setup(PageDescriptor p)
        {
            p.Size(PageSizes.A4);
            p.MarginTop(42); p.MarginBottom(36); p.MarginHorizontal(50);
            p.DefaultTextStyle(t => t.FontFamily(Fonts.Family).FontSize(10.5f).FontColor(Ink).LineHeight(1.3f));
            if (_b.Rtl) p.ContentFromRightToLeft();
        }

        private void Footer(PageDescriptor p)
        {
            p.Footer().PaddingTop(6).BorderTop(0.5f).BorderColor("#C9D3CE").Row(r =>
            {
                // an Arabic line must start with an Arabic word: the shaper takes the direction of the whole line from its first letter
                r.RelativeItem().Text(T(_b.Rtl ? _b.W("title") + " · OptiPaie PRO " + _version : "OptiPaie PRO " + _version + " · " + _b.W("title"))).FontSize(8).FontColor(Grey);
                r.ConstantItem(60).AlignRight().Text(t => { t.DefaultTextStyle(s => s.FontSize(9).Bold()); t.CurrentPageNumber(); });
            });
        }

        // ---------------------------------------------------------------- cover
        private void Cover(IDocumentContainer c)
        {
            c.Page(p =>
            {
                Setup(p);
                p.Content().Column(col =>
                {
                    col.Item().Height(90);
                    col.Item().AlignCenter().Width(120).Height(120).Image(File.ReadAllBytes(_logo), ImageScaling.FitArea);
                    col.Item().Height(28);
                    col.Item().AlignCenter().Text("OptiPaie PRO").FontSize(40).Bold().FontColor(Green);
                    col.Item().Height(8);
                    col.Item().AlignCenter().Text(T(_b.W("title"))).FontSize(22).SemiBold();
                    col.Item().Height(6);
                    col.Item().AlignCenter().Text(T(_b.W("subtitle"))).FontSize(12).FontColor(Grey);
                    col.Item().Height(60);
                    col.Item().AlignCenter().Width(260).BorderTop(2).BorderColor(Green);
                    col.Item().Height(18);
                    col.Item().AlignCenter().Text(T(_b.W("version-label") + " " + _version)).FontSize(13).SemiBold();
                    col.Item().AlignCenter().Text(T(_b.W("year-label") + " " + DateTime.Now.Year)).FontSize(12);
                    col.Item().AlignCenter().Text(T(_b.W("language"))).FontSize(12).FontColor(Grey);
                    col.Item().Height(140);
                    col.Item().AlignCenter().Text(T(_b.W("cover-note"))).FontSize(9).FontColor(Grey);
                });
            });
        }

        // ---------------------------------------------------------------- contents
        private void Contents(IDocumentContainer c)
        {
            c.Page(p =>
            {
                Setup(p);
                p.Header().PaddingBottom(8).Text(T(_b.W("toc"))).FontSize(9).FontColor(Grey);
                Footer(p);
                p.Content().Column(col =>
                {
                    col.Item().Text(T(_b.W("want-title"))).FontSize(18).Bold().FontColor(Green);
                    col.Item().Height(6);
                    col.Item().Background(GreenSoft).Padding(10).Column(w =>
                    {
                        w.Spacing(3);
                        foreach (var kv in _b.Wants)
                            w.Item().SectionLink(kv.Value).Row(r =>
                            {
                                r.RelativeItem().Text(T(kv.Key));
                                r.ConstantItem(40).AlignRight().Text(t => { t.DefaultTextStyle(s => s.Bold()); t.BeginPageNumberOfSection(kv.Value); });
                            });
                    });
                    col.Item().Height(18);
                    col.Item().Text(T(_b.W("toc"))).FontSize(18).Bold().FontColor(Green);
                    col.Item().Height(6);
                    foreach (var part in _b.Parts)
                    {
                        col.Item().PaddingTop(8).BorderBottom(1).BorderColor(Green).PaddingBottom(2)
                           .Text(T(part.Title + " — " + part.Subtitle)).FontSize(11.5f).Bold().FontColor(Green);
                        foreach (var ch in part.Chapters)
                        {
                            col.Item().PaddingTop(4).SectionLink(ch.Id).Row(r =>
                            {
                                r.RelativeItem().Text(T(ch.Title)).SemiBold();
                                r.ConstantItem(40).AlignRight().Text(t => { t.DefaultTextStyle(s => s.SemiBold()); t.BeginPageNumberOfSection(ch.Id); });
                            });
                            foreach (var f in ch.Features.Where(f => f.Id != ch.Id))
                                col.Item().PaddingHorizontal(14).SectionLink(f.Id).Row(r =>
                                {
                                    r.RelativeItem().Text(T(f.Title)).FontSize(9.5f).FontColor(Grey);
                                    r.ConstantItem(40).AlignRight().Text(t => { t.DefaultTextStyle(s => s.FontSize(9.5f).FontColor(Grey)); t.BeginPageNumberOfSection(f.Id); });
                                });
                        }
                    }
                    col.Item().PaddingTop(10).SectionLink("index").Row(r =>
                    {
                        r.RelativeItem().Text(T(_b.W("index-title"))).SemiBold();
                        r.ConstantItem(40).AlignRight().Text(t => { t.DefaultTextStyle(s => s.SemiBold()); t.BeginPageNumberOfSection("index"); });
                    });
                    col.Item().PageBreak();
                    // how to read this guide
                    col.Item().Text(T(_b.W("howto-title"))).FontSize(18).Bold().FontColor(Green);
                    col.Item().Height(8);
                    foreach (string k in new[] { "howto-1", "howto-2", "howto-3", "howto-4" })
                        if (_b.Words.ContainsKey(k)) col.Item().PaddingBottom(6).Text(T(_b.W(k)));
                    col.Item().Height(6);
                    col.Item().Element(e => Watch(e, _b.W("howto-watch")));
                });
            });
        }

        // ---------------------------------------------------------------- part divider
        private void PartPage(IDocumentContainer c, Part part)
        {
            c.Page(p =>
            {
                Setup(p);
                Footer(p);
                p.Content().Column(col =>
                {
                    col.Item().Height(part.Chapters.Count > 8 ? 110 : 220); // a long part (14 chapters) must keep its list on the same page
                    col.Item().Background(Green).Padding(26).Column(x =>
                    {
                        x.Item().Text(T(part.Title)).FontSize(16).FontColor(Colors.White);
                        x.Item().Text(T(part.Subtitle)).FontSize(28).Bold().FontColor(Colors.White);
                    });
                    col.Item().Height(18);
                    foreach (var ch in part.Chapters)
                        col.Item().PaddingBottom(4).Row(r =>
                        {
                            r.RelativeItem().Text(T(ch.Title)).FontSize(12);
                            r.ConstantItem(40).AlignRight().Text(t => { t.DefaultTextStyle(s => s.FontSize(12)); t.BeginPageNumberOfSection(ch.Id); });
                        });
                });
            });
        }

        // ---------------------------------------------------------------- chapters
        private void ChapterPages(IDocumentContainer c, Chapter ch)
        {
            c.Page(p =>
            {
                Setup(p);
                p.Header().PaddingBottom(10).BorderBottom(0.5f).BorderColor("#C9D3CE").Row(r =>
                {
                    r.RelativeItem().Text(T(ch.Title)).FontSize(9).SemiBold().FontColor(Green);
                    r.ConstantItem(120).AlignRight().Text("OptiPaie PRO").FontSize(9).FontColor(Grey);
                });
                Footer(p);
                p.Content().Column(col =>
                {
                    col.Item().Section(ch.Id).PaddingBottom(10).Text(T(ch.Title)).FontSize(20).Bold().FontColor(Green);
                    bool first = true;
                    foreach (var f in ch.Features)
                    {
                        if (!first) col.Item().Height(14);
                        first = false;
                        col.Item().EnsureSpace(260).Section(f.Id).Element(e => FeatureBlock(e, f));
                    }
                });
            });
        }

        private void FeatureBlock(IContainer e, Feature f)
        {
            e.Column(col =>
            {
                col.Spacing(6);
                col.Item().BorderBottom(1.5f).BorderColor(Green).PaddingBottom(3).Text(T(f.Title)).FontSize(14).Bold().FontColor(Green);
                if (!string.IsNullOrEmpty(f.What)) col.Item().Text(t => { t.Span(T(_b.W("what-label")) + "  ").Bold(); t.Span(T(f.What)); });
                if (!string.IsNullOrEmpty(f.Why))
                    col.Item().Background(GreenSoft).BorderLeft(_b.Rtl ? 0 : 3).BorderRight(_b.Rtl ? 3 : 0).BorderColor(Green).Padding(7)
                       .Text(t => { t.Span(T(_b.W("why-label")) + "  ").Bold().FontColor(Green); t.Span(T(f.Why)); });
                foreach (var blk in f.Blocks) col.Item().Element(x => BlockView(x, blk));
            });
        }

        private void BlockView(IContainer e, Block blk)
        {
            switch (blk.Kind)
            {
                case "text":
                    e.Text(T(blk.Text)); break;
                case "watch":
                    Watch(e.ShowEntire(), blk.Text); break; // a watch box is never cut in two
                case "fix":
                    // 1.73.0: « Si ça ne marche pas : » — what to do when the steps did not work; a thin green rule at the start
                    (_b.Rtl ? e.ShowEntire().BorderRight(3).BorderColor(Green).PaddingRight(8) : e.ShowEntire().BorderLeft(3).BorderColor(Green).PaddingLeft(8))
                     .PaddingVertical(2).Text(t =>
                    {
                        t.Span(T(_b.W("fix-label")) + "  ").Bold().FontColor(Green);
                        t.Span(T(blk.Text));
                    });
                    break;
                case "steps":
                    e.Column(col =>
                    {
                        col.Item().Text(T(_b.W("how-label"))).Bold();
                        col.Spacing(3);
                        foreach (var s in blk.Rows)
                            col.Item().Row(r =>
                            {
                                r.ConstantItem(22).AlignCenter().Width(17).Height(17).Background(Green).AlignCenter().AlignMiddle()
                                 .Text(s[0]).FontSize(9).Bold().FontColor(Colors.White).LineHeight(1);
                                r.ConstantItem(6);
                                r.RelativeItem().Text(T(s[1]));
                            });
                    });
                    break;
                case "img":
                    string path = Path.Combine(_imgDir, blk.Text + ".png");
                    if (!File.Exists(path)) { MissingImages.Add(blk.Text); e.Border(1).BorderColor(Colors.Red.Medium).Padding(10).Text("MISSING PICTURE " + blk.Text).FontColor(Colors.Red.Medium); break; }
                    // the picture and its caption stay on the same page (a caption alone at the top of the next page read as a stray line)
                    e.ShowEntire().Column(col =>
                    {
                        // fixed size from the picture's own proportions: it never shrinks, it moves to the next page instead
                        byte[] png = File.ReadAllBytes(path);
                        float pw = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
                        float ph = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
                        float w = ImageMaxWidth, h = w * ph / pw;
                        if (h > ImageMaxHeight) { h = ImageMaxHeight; w = h * pw / ph; }
                        col.Item().AlignCenter().Width(w + 1).Height(h + 1).Border(0.5f).BorderColor("#B8C2BD").Image(png, ImageScaling.FitArea);
                        if (!string.IsNullOrEmpty(blk.Caption)) col.Item().AlignCenter().Text(T(blk.Caption)).FontSize(8.5f).Italic().FontColor(Grey);
                    });
                    break;
                case "table":
                    e.Table(t =>
                    {
                        int n = blk.Rows.Max(r => r.Count);
                        t.ColumnsDefinition(cd => { for (int i = 0; i < n; i++) cd.RelativeColumn(i == 0 ? 1.3f : 2f); });
                        bool head = true;
                        foreach (var row in blk.Rows)
                        {
                            for (int i = 0; i < n; i++)
                            {
                                string v = i < row.Count ? row[i] : "";
                                var cell = t.Cell().BorderBottom(0.5f).BorderColor("#B8C2BD").Padding(4);
                                if (head) cell.Background(GreenSoft).Text(T(v)).Bold().FontSize(9.5f);
                                else cell.Text(T(v)).FontSize(9.5f);
                            }
                            head = false;
                        }
                    });
                    break;
                case "qa":
                    e.PaddingBottom(2).Column(col =>
                    {
                        col.Item().Text(T(blk.Text)).Bold().FontColor(Green);
                        foreach (var a in blk.Rows) col.Item().Text(T(a[0]));
                    });
                    break;
            }
        }

        private void Watch(IContainer e, string text)
        {
            // looks different from body text even on a black-and-white printer: thick dark frame, grey ground
            // a black "!" square instead of a warning sign glyph: the book's font has no such glyph
            e.Border(1.5f).BorderColor(Ink).Background("#F1F1EF").Padding(7).Row(r =>
            {
                r.ConstantItem(18).Height(18).Background(Ink).AlignCenter().AlignMiddle().Text("!").FontColor(Colors.White).Bold().FontSize(11).LineHeight(1);
                r.ConstantItem(8);
                r.RelativeItem().Text(t =>
                {
                    t.Span(T(_b.W("watch-label")) + "  ").Bold();
                    t.Span(T(text));
                });
            });
        }

        // ---------------------------------------------------------------- index
        private void IndexPages(IDocumentContainer c)
        {
            var entries = new SortedDictionary<string, List<string>>(StringComparer.Create(
                _b.Rtl ? new System.Globalization.CultureInfo("ar-DZ") : new System.Globalization.CultureInfo("fr-FR"), true));
            foreach (var f in _b.AllFeatures())
                foreach (string term in f.Terms)
                {
                    if (!entries.TryGetValue(term, out var list)) entries[term] = list = new List<string>();
                    if (!list.Contains(f.Id)) list.Add(f.Id);
                }
            c.Page(p =>
            {
                Setup(p);
                p.Header().PaddingBottom(10).BorderBottom(0.5f).BorderColor("#C9D3CE").Text(T(_b.W("index-title"))).FontSize(9).SemiBold().FontColor(Green);
                Footer(p);
                p.Content().Column(col =>
                {
                    col.Item().Section("index").PaddingBottom(10).Text(T(_b.W("index-title"))).FontSize(20).Bold().FontColor(Green);
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(cd => { cd.RelativeColumn(3); cd.RelativeColumn(1); cd.ConstantColumn(24); cd.RelativeColumn(3); cd.RelativeColumn(1); });
                        var list = entries.ToList();
                        int half = (list.Count + 1) / 2;
                        for (int i = 0; i < half; i++)
                        {
                            IndexCell(t, list[i]);
                            t.Cell();
                            if (i + half < list.Count) IndexCell(t, list[i + half]); else { t.Cell(); t.Cell(); }
                        }
                    });
                });
            });
        }

        private void IndexCell(TableDescriptor t, KeyValuePair<string, List<string>> kv)
        {
            t.Cell().PaddingVertical(1.5f).Text(T(kv.Key)).FontSize(9.5f);
            t.Cell().PaddingVertical(1.5f).AlignRight().Text(x =>
            {
                x.DefaultTextStyle(s => s.FontSize(9.5f).SemiBold());
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    if (i > 0) x.Span(", ");
                    x.BeginPageNumberOfSection(kv.Value[i]);
                }
            });
        }
    }
}
