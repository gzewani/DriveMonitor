using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DiskInfo
{
    class RenderModel
    {
        public DriveInfo Selected;
        public readonly List<DriveInfo> Others = new List<DriveInfo>();
        public readonly List<KeyValuePair<Severity, string>> Warnings = new List<KeyValuePair<Severity, string>>();
        public string Footer = "";
        public double Scale = 1.0;
        public bool Loading;
        // Есть накопитель, у которого не читается SMART: рамка и свечение красные
        public bool Danger;
        // Есть проблема уровня warning (но не critical): жёлтая рамка в мини-режиме
        public bool MinorAlert;
        public bool Mini;
        // Горизонтальная панель, приклеенная к полосе таск-бара
        public bool Taskbar;
    }

    // Единственный источникtruth по геометрии: и Measure, и Draw читают эти поля,
    // поэтому высота окна всегда совпадает с фактически нарисованным контентом.
    class Layout
    {
        public int Width;
        public int Height;
        public int Pad;
        public int HeaderY;
        public int HeaderH;
        public int TempY;
        public int TempH;
        public int DetailY;
        public int DetailH;
        public int SepY;
        public int RowsY;
        public int RowH;
        public int RowCount;
        public int WarnY;
        public int WarnLineH;
        public int FooterY;
        public int FooterH;
        public bool Mini;
        public int MiniSize;
        public readonly List<List<string>> WarnLines = new List<List<string>>();
    }

    static class WidgetRenderer
    {
        const int BaseWidth = 332;
        const float CornerRadius = 11f;

        static readonly Color BgColor = Color.FromArgb(255, 20, 22, 26);
        static readonly Color BorderColor = Color.FromArgb(64, 255, 255, 255);

        public static readonly Color TextPrimary = Color.FromArgb(236, 239, 243);
        public static readonly Color TextMuted = Color.FromArgb(148, 156, 166);
        public static readonly Color TextFaint = Color.FromArgb(112, 120, 130);
        public static readonly Color OkColor = Color.FromArgb(214, 222, 230);
        public static readonly Color InfoColor = Color.FromArgb(126, 178, 214);
        public static readonly Color WarnColor = Color.FromArgb(242, 193, 78);
        public static readonly Color CritColor = Color.FromArgb(255, 107, 107);

        // Шрифт задаём в пикселях: так размер не зависит от DPI битмапа
        static float Pt(double points, double scale)
        {
            return (float)(points * scale * 96.0 / 72.0);
        }

        public static int Width(double scale)
        {
            return (int)Math.Round(BaseWidth * scale);
        }

        public static Color ColorFor(Severity sev)
        {
            switch (sev)
            {
                case Severity.Critical: return CritColor;
                case Severity.Warning: return WarnColor;
                case Severity.Info: return InfoColor;
                default: return OkColor;
            }
        }

        static string DetailOf(RenderModel m)
        {
            return m.Selected == null ? "" : m.Selected.DetailLine();
        }

        static Layout Compute(RenderModel m)
        {
            double s = m.Scale;
            var l = new Layout();
            l.Pad = (int)Math.Round(14 * s);

            if (m.Mini)
            {
                l.Mini = true;
                l.MiniSize = (int)Math.Round(64 * s);
                l.Width = l.MiniSize;
                l.Height = l.MiniSize;
                return l;
            }

            if (m.Taskbar)
            {
                l.Width = (int)Math.Round(190 * s);
                l.Height = (int)Math.Round(40 * s);
                return l;
            }

            l.Width = Width(s);
            l.HeaderH = (int)Math.Round(15 * s);
            l.TempH = (int)Math.Round(36 * s);
            l.RowH = (int)Math.Round(17 * s);
            l.WarnLineH = (int)Math.Round(13.5 * s);
            l.FooterH = (int)Math.Round(13 * s);
            l.RowCount = m.Others.Count;

            string detail = DetailOf(m);
            l.DetailH = detail.Length > 0 ? (int)Math.Round(14 * s) : 0;

            using (var scratch = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(scratch))
            using (var fontWarn = NewFont("Segoe UI", 8.2, FontStyle.Regular, s))
            {
                float textWidth = l.Width - l.Pad * 2;
                foreach (KeyValuePair<Severity, string> w in m.Warnings)
                    l.WarnLines.Add(Wrap(g, fontWarn, w.Value, textWidth, 2));
            }

            int y = l.Pad;
            l.HeaderY = y;
            y += l.HeaderH + (int)Math.Round(3 * s);
            l.TempY = y;
            y += l.TempH;
            l.DetailY = y;
            y += l.DetailH;
            l.SepY = y;
            y += (int)Math.Round(9 * s) + 1 + (int)Math.Round(9 * s);
            l.RowsY = y;
            y += l.RowCount * l.RowH;

            int warnLines = 0;
            foreach (List<string> lines in l.WarnLines) warnLines += lines.Count;
            if (warnLines > 0)
            {
                l.WarnY = y + (int)Math.Round(7 * s);
                y = l.WarnY + warnLines * l.WarnLineH + (int)Math.Round(2 * s);
            }

            l.FooterY = y + (int)Math.Round(7 * s);
            y = l.FooterY + l.FooterH + l.Pad;
            l.Height = Math.Max(y, (int)Math.Round(90 * s));
            return l;
        }

        public static Size Measure(RenderModel m)
        {
            Layout l = Compute(m);
            return new Size(l.Width, l.Height);
        }

        public static void Draw(Bitmap bmp, RenderModel m)
        {
            double s = m.Scale;
            Layout l = Compute(m);
            int pad = l.Pad;
            int width = bmp.Width;

            using (var g = Graphics.FromImage(bmp))
            using (var fontHead = NewFont("Segoe UI", 9, FontStyle.Regular, s))
            using (var fontBig = NewFont("Segoe UI Semibold", 27, FontStyle.Regular, s))
            using (var fontUnit = NewFont("Segoe UI", 10, FontStyle.Regular, s))
            using (var fontDetail = NewFont("Segoe UI", 8, FontStyle.Regular, s))
            using (var fontRow = NewFont("Segoe UI", 8.3, FontStyle.Regular, s))
            using (var fontRowBold = NewFont("Segoe UI", 8.3, FontStyle.Bold, s))
            using (var fontWarn = NewFont("Segoe UI", 8.2, FontStyle.Regular, s))
            using (var fontFooter = NewFont("Segoe UI", 7.5, FontStyle.Regular, s))
            using (var pal = new Palette())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                var bounds = new RectangleF(0.5f, 0.5f, width - 1f, bmp.Height - 1f);
                float radius = (m.Mini ? 15f : CornerRadius) * (float)s;
                bool glow = m.Danger;

                using (var path = RoundedRect(bounds, radius))
                using (var bg = new SolidBrush(BgColor))
                {
                    g.FillPath(bg, path);
                }
                if (glow) DrawGlow(g, bounds, radius);
                bool minorRing = m.Mini && m.MinorAlert && !glow;
                Color borderColor = glow ? CritColor : minorRing ? WarnColor : BorderColor;
                float borderW = (glow || minorRing) ? 2f : 1f;
                using (var borderPath = RoundedRect(bounds, radius))
                using (var border = new Pen(borderColor, borderW))
                {
                    g.DrawPath(border, borderPath);
                }

                if (m.Mini)
                {
                    DrawMini(g, bmp, m, pal, s);
                    return;
                }

                if (m.Taskbar)
                {
                    DrawTaskbar(g, bmp, m, pal, s);
                    return;
                }

                DriveInfo sel = m.Selected;

                string headText;
                if (sel != null)
                {
                    headText = sel.Letters.Length > 0 ? sel.Letters + "   " + sel.Model : sel.Model;
                    if (headText.Length == 0) headText = sel.DevName;
                }
                else
                {
                    headText = m.Loading ? "Опрос SMART…" : "Накопители не найдены";
                }

                var headRect = new RectangleF(pad, l.HeaderY, width - pad * 2, l.HeaderH);
                using (var fmt = NoWrap())
                {
                    g.DrawString(Fit(g, fontHead, headText, headRect.Width), fontHead, pal.Muted, headRect, fmt);
                }

                Severity tempSeverity = Severity.Ok;
                string tempText;
                if (sel == null) tempText = m.Loading ? "…" : "—";
                else if (sel.Temperature.HasValue)
                {
                    tempText = sel.Temperature.Value.ToString();
                    tempSeverity = sel.Level;
                }
                else tempText = "—";

                var tempRect = new RectangleF(pad - (float)s, l.TempY - (float)(5 * s), width - pad, (float)(l.TempH + 4 * s));
                using (var fmt = CenterNear())
                {
                    g.DrawString(tempText, fontBig, pal.For(tempSeverity), tempRect, fmt);
                    float numWidth = MeasureWidth(g, fontBig, tempText);
                    var unitRect = new RectangleF(tempRect.Left + numWidth + (float)(3 * s), tempRect.Top,
                        Math.Max(1f, tempRect.Width - numWidth), tempRect.Height);
                    g.DrawString("°C", fontUnit, pal.Muted, unitRect, fmt);
                }

                if (l.DetailH > 0)
                {
                    var dRect = new RectangleF(pad, l.DetailY, width - pad * 2, l.DetailH);
                    using (var fmt = NoWrap())
                    {
                        g.DrawString(Fit(g, fontDetail, DetailOf(m), dRect.Width), fontDetail, pal.Faint, dRect, fmt);
                    }
                }

                using (var pen = new Pen(Color.FromArgb(38, 255, 255, 255), 1f))
                {
                    g.DrawLine(pen, pad, l.SepY, width - pad, l.SepY);
                }

                float dotD = (float)(6.5 * s);
                float tempW = (float)(52 * s);
                for (int i = 0; i < l.RowCount; i++)
                {
                    DriveInfo d = m.Others[i];
                    float rowTop = l.RowsY + i * l.RowH;
                    float cy = rowTop + l.RowH / 2f;
                    using (var dot = new SolidBrush(ColorFor(d.Level)))
                    {
                        g.FillEllipse(dot, pad, cy - dotD / 2f, dotD, dotD);
                    }

                    float labelX = pad + dotD + (float)(7 * s);
                    var labelRect = new RectangleF(labelX, rowTop, width - pad - tempW - labelX, l.RowH);
                    Brush labelBrush = d.Level >= Severity.Warning ? pal.For(d.Level) : pal.Primary;
                    using (var fmt = NoWrap())
                    {
                        g.DrawString(Fit(g, fontRow, d.ShortLabel(), labelRect.Width), fontRow, labelBrush, labelRect, fmt);
                    }

                    var rowTempRect = new RectangleF(width - pad - tempW, rowTop, tempW, l.RowH);
                    using (var fmt = CenterFar())
                    {
                        string t = d.Temperature.HasValue ? d.Temperature.Value + " °C" : "—";
                        g.DrawString(t, fontRowBold, pal.For(d.Level), rowTempRect, fmt);
                    }
                }

                int warnY = l.WarnY;
                for (int i = 0; i < l.WarnLines.Count; i++)
                {
                    Brush wb = pal.For(m.Warnings[i].Key);
                    foreach (string line in l.WarnLines[i])
                    {
                        var wRect = new RectangleF(pad, warnY, width - pad * 2, l.WarnLineH);
                        using (var fmt = NoWrap())
                        {
                            g.DrawString(line, fontWarn, wb, wRect, fmt);
                        }
                        warnY += l.WarnLineH;
                    }
                }

                var footRect = new RectangleF(pad, l.FooterY, width - pad * 2, l.FooterH);
                using (var fmt = NoWrap())
                {
                    g.DrawString(m.Footer, fontFooter, pal.Faint, footRect, fmt);
                }
            }
        }

        // Значок для системного трея: температура рисуется внутрь картинки,
        // потому что текст в трей Windows не показывает. 32x32 — с запасом,
        // Windows сам масштабирует под размер панели.
        public static Bitmap RenderTrayIcon(DriveInfo sel, bool loading)
        {
            var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);

                // Сплошной тёмный фон и жирные светлые цифры: значок уменьшается
                // до 16 px, и тонкие штрихи на этом масштабе перестают читаться
                var bounds = new RectangleF(1f, 1f, 30f, 30f);
                using (var path = RoundedRect(bounds, 7f))
                using (var bg = new SolidBrush(Color.FromArgb(255, 8, 9, 11)))
                using (var edge = new Pen(Color.FromArgb(120, 200, 205, 212), 1.5f))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(edge, path);
                }

                string text;
                Color color;
                if (sel == null) { text = loading ? "…" : "—"; color = Color.FromArgb(200, 205, 212); }
                else if (!sel.Online) { text = "!"; color = Color.FromArgb(255, 92, 92); }
                else if (sel.Temperature.HasValue)
                {
                    text = sel.Temperature.Value.ToString();
                    switch (sel.Level)
                    {
                        case Severity.Critical: color = Color.FromArgb(255, 92, 92); break;
                        case Severity.Warning: color = Color.FromArgb(255, 208, 92); break;
                        case Severity.Info: color = Color.FromArgb(140, 200, 255); break;
                        default: color = Color.White; break;
                    }
                }
                else { text = "—"; color = Color.FromArgb(255, 208, 92); }

                float size = text.Length >= 3 ? 16f : (text.Length == 2 ? 21f : 26f);
                using (var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fmt = CenterBoth())
                using (var brush = new SolidBrush(color))
                {
                    // Прямоугольник заведомо шире и выше битмапа: при rectangle впритык
                    // GDI+ умудряется терять вторую цифру, с запасом рисует обе
                    var drawBounds = new RectangleF(-20f, -20f, bmp.Width + 40f, bmp.Height + 40f);
                    g.DrawString(text, font, brush, drawBounds, fmt);
                }
            }
            return bmp;
        }

        // Горизонтальная строка для полосы таск-бара: температура слева,
        // короткая подпись диска справа
        static void DrawTaskbar(Graphics g, Bitmap bmp, RenderModel m, Palette pal, double s)
        {
            DriveInfo sel = m.Selected;
            string temp;
            Severity sev = Severity.Ok;

            if (sel == null) temp = m.Loading ? "…" : "—";
            else if (!sel.Online) { temp = "!"; sev = Severity.Critical; }
            else if (sel.Temperature.HasValue) { temp = sel.Temperature.Value.ToString(); sev = sel.Level; }
            else { temp = "—"; sev = Severity.Warning; }

            int pad = (int)Math.Round(10 * s);
            using (var fontNum = NewFont("Segoe UI Semibold", 13, FontStyle.Regular, s))
            using (var fontUnit = NewFont("Segoe UI", 8, FontStyle.Regular, s))
            using (var fontModel = NewFont("Segoe UI", 7.5, FontStyle.Regular, s))
            using (var fmt = NoWrap())
            {
                float numW = MeasureWidth(g, fontNum, temp);
                float unitW = MeasureWidth(g, fontUnit, "°C");

                // Прямоугольники с запасом по ширине и высоте: впритык GDI+
                // обрезает последний символ, с запасом печатает строку целиком
                var numRect = new RectangleF(pad, -20f, numW + 40f, bmp.Height + 40f);
                g.DrawString(temp, fontNum, pal.For(sev), numRect, fmt);

                float unitX = pad + numW + (float)(2 * s);
                var unitRect = new RectangleF(unitX, -20f, unitW + 40f, bmp.Height + 40f);
                g.DrawString("°C", fontUnit, pal.Muted, unitRect, fmt);

                string model = "";
                if (sel != null) model = sel.Letters.Length > 0 ? sel.Letters : sel.ShortName;
                if (model.Length > 0)
                {
                    float x = unitX + unitW + (float)(7 * s);
                    float avail = bmp.Width - x - pad;
                    if (avail > 0)
                    {
                        var modelRect = new RectangleF(x, -20f, avail + 40f, bmp.Height + 40f);
                        g.DrawString(Fit(g, fontModel, model, avail), fontModel, pal.Faint, modelRect, fmt);
                    }
                }
            }
        }

        static void DrawMini(Graphics g, Bitmap bmp, RenderModel m, Palette pal, double s)
        {
            DriveInfo sel = m.Selected;
            string txt;
            Severity sev = Severity.Ok;

            if (sel == null) txt = m.Loading ? "…" : "—";
            else if (!sel.Online) { txt = "!"; sev = Severity.Critical; }
            else if (sel.Temperature.HasValue) { txt = sel.Temperature.Value.ToString() + "°"; sev = sel.Level; }
            else { txt = "—"; sev = Severity.Warning; }

            using (var fontMini = NewFont("Segoe UI Semibold", 19, FontStyle.Regular, s))
            using (var fmt = CenterBoth())
            {
                var rect = new RectangleF(0, 0, bmp.Width, bmp.Height);
                g.DrawString(txt, fontMini, pal.For(sev), rect, fmt);
            }
        }

        // Красное «свечение» — несколько затухающих колец внутри рамки
        static void DrawGlow(Graphics g, RectangleF r, float radius)
        {
            for (int i = 0; i < 3; i++)
            {
                float inset = 2.5f + i * 2.5f;
                var inner = new RectangleF(r.Left + inset, r.Top + inset, r.Width - inset * 2, r.Height - inset * 2);
                float rad = Math.Max(1f, radius - inset);
                using (var p = RoundedRect(inner, rad))
                using (var pen = new Pen(Color.FromArgb(120 - i * 40, CritColor), 2f))
                {
                    g.DrawPath(pen, p);
                }
            }
        }

        static StringFormat CenterBoth()
        {
            var f = new StringFormat(StringFormatFlags.NoWrap);
            f.FormatFlags |= StringFormatFlags.NoClip;
            f.Alignment = StringAlignment.Center;
            f.LineAlignment = StringAlignment.Center;
            return f;
        }

        static Font NewFont(string family, double points, FontStyle style, double scale)
        {
            return new Font(family, Pt(points, scale), style, GraphicsUnit.Pixel);
        }

        static float MeasureWidth(Graphics g, Font font, string text)
        {
            return g.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic).Width;
        }

        static StringFormat NoWrap()
        {
            var f = new StringFormat(StringFormatFlags.NoWrap);
            f.FormatFlags |= StringFormatFlags.NoClip;
            f.LineAlignment = StringAlignment.Center;
            return f;
        }

        static StringFormat CenterNear()
        {
            var f = new StringFormat(StringFormatFlags.NoWrap);
            f.FormatFlags |= StringFormatFlags.NoClip;
            f.Alignment = StringAlignment.Near;
            f.LineAlignment = StringAlignment.Center;
            return f;
        }

        static StringFormat CenterFar()
        {
            var f = new StringFormat(StringFormatFlags.NoWrap);
            f.FormatFlags |= StringFormatFlags.NoClip;
            f.Alignment = StringAlignment.Far;
            f.LineAlignment = StringAlignment.Center;
            return f;
        }

        static string Fit(Graphics g, Font font, string text, float maxWidth)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (MeasureWidth(g, font, text) <= maxWidth) return text;

            const string ellipsis = "…";
            if (maxWidth <= MeasureWidth(g, font, ellipsis)) return ellipsis;

            for (int i = text.Length; i > 0; i--)
            {
                string candidate = text.Substring(0, i) + ellipsis;
                if (MeasureWidth(g, font, candidate) <= maxWidth) return candidate;
            }
            return ellipsis;
        }

        static List<string> Wrap(Graphics g, Font font, string text, float maxWidth, int maxLines)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text)) return lines;

            string[] words = text.Split(' ');
            string line = "";
            bool truncated = false;

            for (int i = 0; i < words.Length; i++)
            {
                string candidate = line.Length == 0 ? words[i] : line + " " + words[i];
                if (MeasureWidth(g, font, candidate) <= maxWidth)
                {
                    line = candidate;
                    continue;
                }

                if (line.Length > 0) lines.Add(line);
                line = words[i];

                if (lines.Count >= maxLines)
                {
                    truncated = true;
                    break;
                }
            }

            if (!truncated && line.Length > 0) lines.Add(line);
            if (truncated && lines.Count > 0)
            {
                int last = lines.Count - 1;
                lines[last] = Fit(g, font, lines[last] + " …", maxWidth);
            }

            while (lines.Count > maxLines) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    // Кисти создаются один раз на кадр: по SolidBrush на вызов DrawString
    // привело бы к утечке GDI-хендлов при опросе каждые пары минут.
    class Palette : IDisposable
    {
        public readonly SolidBrush Muted;
        public readonly SolidBrush Faint;
        public readonly SolidBrush Primary;
        public readonly SolidBrush Ok;
        public readonly SolidBrush Info;
        public readonly SolidBrush Warn;
        public readonly SolidBrush Crit;

        public Palette()
        {
            Muted = new SolidBrush(WidgetRenderer.TextMuted);
            Faint = new SolidBrush(WidgetRenderer.TextFaint);
            Primary = new SolidBrush(WidgetRenderer.TextPrimary);
            Ok = new SolidBrush(WidgetRenderer.OkColor);
            Info = new SolidBrush(WidgetRenderer.InfoColor);
            Warn = new SolidBrush(WidgetRenderer.WarnColor);
            Crit = new SolidBrush(WidgetRenderer.CritColor);
        }

        public SolidBrush For(Severity s)
        {
            switch (s)
            {
                case Severity.Critical: return Crit;
                case Severity.Warning: return Warn;
                case Severity.Info: return Info;
                default: return Ok;
            }
        }

        public void Dispose()
        {
            Muted.Dispose(); Faint.Dispose(); Primary.Dispose();
            Ok.Dispose(); Info.Dispose(); Warn.Dispose(); Crit.Dispose();
        }
    }
}