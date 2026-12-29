using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DeepSignalLauncher
{
    /// <summary>Shows release notes: headings, lists, bold, code and links. Pictures and HTML are left out.</summary>
    internal static class Markdown
    {
        static readonly Brush Ink = Freeze(0xE6, 0xF0, 0xEA, 0xDD), Quiet = Freeze(0xB0, 0xF0, 0xEA, 0xDD), Gold = Freeze(0xFF, 0xF2, 0xC7, 0x5C), Bright = Freeze(0xFF, 0xFB, 0xF6, 0xEB);

        static Brush Freeze(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }

        public static void Show(StackPanel to, string text)
        {
            to.Children.Clear();
            text = Regex.Replace(text.Replace("\r", ""), "<!--.*?-->", "", RegexOptions.Singleline);
            text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]*\)|</?[A-Za-z][^>]*>", "");
            bool skip = false; TextBlock paragraph = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim(); Match m;
                if (line.Length == 0 || Regex.IsMatch(line, @"^([-*_]\s*){3,}$")) { paragraph = null; continue; }
                if ((m = Regex.Match(line, @"^#{1,6}\s+(.*?)\s*#*$")).Success)
                {
                    // The part on unpacking by hand: the launcher does exactly that.
                    skip = Regex.IsMatch(m.Groups[1].Value, "^(Як запустити|Як встановити|How to (run|start|install)|Installation)", RegexOptions.IgnoreCase);
                    if (!skip) to.Children.Add(Block(m.Groups[1].Value, 17, Gold, new Thickness(0, to.Children.Count == 0 ? 0 : 16, 0, 6)));
                    paragraph = null; continue;
                }
                if (skip) continue;
                if ((m = Regex.Match(raw, @"^(\s*)([-*+]|\d{1,3}[.)])\s+(.*)$")).Success)
                {
                    string mark = m.Groups[2].Value; bool number = char.IsDigit(mark[0]);
                    var row = new DockPanel { Margin = new Thickness(Math.Min(m.Groups[1].Length / 2, 3) * 14, 0, 0, 6) };
                    row.Children.Add(new TextBlock { Text = number ? mark : "•", Width = number ? 22 : 14, FontSize = 14, LineHeight = 20, Foreground = Gold });
                    paragraph = Block(m.Groups[3].Value, 14, Ink, new Thickness());
                    row.Children.Add(paragraph); to.Children.Add(row);
                    continue;
                }
                line = Regex.Replace(line, @"^>\s?", "");
                if (paragraph != null) { paragraph.Inlines.Add(new Run(" ")); Inline(paragraph, line); continue; }
                paragraph = Block(line, 14, Ink, new Thickness(0, 0, 0, 8));
                to.Children.Add(paragraph);
            }
            if (to.Children.Count == 0) to.Children.Add(Block(T.NoNotes, 14, Quiet, new Thickness()));
        }

        static TextBlock Block(string text, double size, Brush color, Thickness margin)
        {
            var t = new TextBlock { FontSize = size, Foreground = color, Margin = margin, TextWrapping = TextWrapping.Wrap, LineHeight = size == 14 ? 20 : double.NaN };
            Inline(t, text); return t;
        }

        static void Inline(TextBlock to, string text)
        {
            int at = 0;
            foreach (Match m in Regex.Matches(text, @"\*\*(.+?)\*\*|__(.+?)__|`([^`]+)`|\[([^\]]+)\]\((https://[^)\s]+)\)"))
            {
                if (m.Index > at) to.Inlines.Add(new Run(text.Substring(at, m.Index - at)));
                at = m.Index + m.Length;
                if (m.Groups[1].Success || m.Groups[2].Success) to.Inlines.Add(new Run(m.Groups[1].Value + m.Groups[2].Value) { Foreground = Bright, FontWeight = FontWeights.SemiBold });
                else if (m.Groups[3].Success) to.Inlines.Add(new Run(m.Groups[3].Value) { FontFamily = new FontFamily("Consolas"), Foreground = Bright });
                else
                {
                    string url = m.Groups[5].Value;
                    var link = new Hyperlink(new Run(m.Groups[4].Value)) { Foreground = Gold, ToolTip = url };
                    link.Click += delegate { Shell.Open(url); };
                    to.Inlines.Add(link);
                }
            }
            if (at < text.Length) to.Inlines.Add(new Run(text.Substring(at)));
        }
    }
}
