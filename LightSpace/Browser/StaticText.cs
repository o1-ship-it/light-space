using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading;

namespace LightSpace
{
    // A bounded text extractor, not a DOM. It never instantiates a browser, resolves links,
    // interprets CSS, or evaluates markup. The extracted article is still untrusted input.
    internal sealed class StaticText
    {
        internal enum Style { Body, Heading, Title }
        internal readonly List<KeyValuePair<Style, string>> Blocks = new List<KeyValuePair<Style, string>>();
        internal bool Truncated { get; private set; }

        private const int MaxText = 120000, MaxBlocks = 3000;
        private readonly StringBuilder run = new StringBuilder();
        private int total;
        private Style style;
        private bool space;

        private void Break()
        {
            if (run.Length > 0)
            {
                Blocks.Add(new KeyValuePair<Style, string>(style, run.ToString()));
                run.Clear();
            }
            space = false;
            style = Style.Body;
        }

        private void Append(string source)
        {
            // Decode only after tokenization. Encoded text that looks like HTML stays literal.
            string text = WebUtility.HtmlDecode(source);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (Char.IsWhiteSpace(c)) { space = run.Length > 0; continue; }
                if (Char.IsControl(c) || c == '\uFEFF' || c >= '\u202A' && c <= '\u202E' ||
                    c >= '\u2066' && c <= '\u2069') continue;
                int size = Char.IsSurrogatePair(text, i) ? 2 : 1;
                if (size == 1 && Char.IsSurrogate(c)) continue;
                int required = size + (space ? 1 : 0);
                if (total + required > MaxText || Blocks.Count >= MaxBlocks) { Truncated = true; return; }
                total += required;
                if (space) run.Append(' ');
                space = false;
                run.Append(text, i, size);
                i += size - 1;
            }
        }

        private static bool At(string s, int pos, string token)
        {
            return pos + token.Length <= s.Length &&
                String.Compare(s, pos, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static bool NameChar(char c)
        {
            return Letter(c) || c >= '0' && c <= '9' || c == '-' || c == '_' || c == ':';
        }

        private static bool Letter(char c) { return c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z'; }

        // Advance over attributes, respecting quoted '>'. Only a hidden flag is consumed.
        private static bool EndTag(string s, ref int i, out bool hidden)
        {
            hidden = false;
            while (i < s.Length)
            {
                if (s[i] == '>') { i++; return true; }
                if (!NameChar(s[i])) { i++; continue; }
                int start = i;
                while (i < s.Length && NameChar(s[i])) i++;
                if (i - start == 6 && At(s, start, "hidden")) hidden = true;
                bool aria = i - start == 11 && At(s, start, "aria-hidden");
                while (i < s.Length && Char.IsWhiteSpace(s[i])) i++;
                if (i == s.Length || s[i] != '=') continue;
                i++;
                while (i < s.Length && Char.IsWhiteSpace(s[i])) i++;
                if (i == s.Length) break;
                char quote = s[i] == '\'' || s[i] == '"' ? s[i++] : '\0';
                start = i;
                if (quote != '\0')
                {
                    while (i < s.Length && s[i] != quote) i++;
                }
                else while (i < s.Length && s[i] != '>' && !Char.IsWhiteSpace(s[i])) i++;
                if (aria && i - start == 4 && At(s, start, "true")) hidden = true;
                if (i < s.Length && quote != '\0') i++;
            }
            return false;
        }

        private static int SkipRaw(string s, int start, string name)
        {
            string end = "</" + name;
            int index;
            while ((index = s.IndexOf(end, start, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                start = index + end.Length;
                if (start < s.Length && (s[start] == '>' || s[start] == '/' || Char.IsWhiteSpace(s[start])))
                {
                    bool ignored;
                    EndTag(s, ref start, out ignored);
                    return start;
                }
            }
            return s.Length;
        }

        internal StaticText(string html, CancellationToken cancellation)
        {
            var excluded = new Stack<string>();
            int i = 0;
            while (i < html.Length && !Truncated)
            {
                cancellation.ThrowIfCancellationRequested();
                int next = html.IndexOf('<', i);
                if (next < 0) next = html.Length;
                if (next > i && excluded.Count == 0) Append(html.Substring(i, next - i));
                if (next == html.Length || Truncated) break;
                i = next + 1;
                if (At(html, i, "!--"))
                {
                    int end = html.IndexOf("-->", i + 3, StringComparison.Ordinal);
                    if (end < 0) break;
                    i = end + 3;
                    continue;
                }
                bool closing = At(html, i, "/");
                if (closing) i++;
                if (i == html.Length || !Letter(html[i]))
                {
                    if (i < html.Length && (html[i] == '!' || html[i] == '?'))
                    {
                        bool ignored;
                        EndTag(html, ref i, out ignored);
                    }
                    else if (excluded.Count == 0) Append(closing ? "</" : "<");
                    continue;
                }
                int start = i;
                while (i < html.Length && NameChar(html[i])) i++;
                string name = i - start > 32 ? "" : html.Substring(start, i - start).ToLowerInvariant();
                bool hidden;
                if (!EndTag(html, ref i, out hidden)) break;
                if (!closing)
                {
                    switch (name)
                    {
                        case "script": case "style": case "title": case "textarea": case "iframe": case "noembed":
                            i = SkipRaw(html, i, name);
                            continue;
                        case "img": case "input": case "meta": case "link": case "hr": case "area": case "base":
                        case "col": case "embed": case "param": case "source": case "track": case "wbr":
                            continue;
                        case "head": case "nav": case "noscript": case "footer": case "form": case "svg":
                        case "aside": case "template": case "object": case "button": case "select": case "canvas":
                            hidden = true;
                            break;
                    }
                    if (name != "br" && (hidden || excluded.Count > 0 && excluded.Peek() == name))
                    {
                        if (excluded.Count == 64) { Truncated = true; break; }
                        excluded.Push(name);
                        continue;
                    }
                }
                if (excluded.Count > 0)
                {
                    if (closing && excluded.Peek() == name) excluded.Pop();
                    continue;
                }
                switch (name)
                {
                    case "h1": case "h2": case "h3": case "h4":
                        Break();
                        if (!closing) style = name == "h1" ? Style.Title : Style.Heading;
                        break;
                    case "article": case "main": case "section": case "div": case "p": case "pre": case "br":
                    case "blockquote": case "li": case "tr": case "dt": case "dd":
                        Break();
                        break;
                    case "td": case "th":
                        space = run.Length > 0;
                        break;
                }
            }
            Break();
            cancellation.ThrowIfCancellationRequested();
            if (Blocks.Count == 0) throw new ReaderFailure("empty");
        }
    }
}
