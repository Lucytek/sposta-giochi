using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SpostaGiochi.Core
{
    /// <summary>Un nodo dei file di configurazione di Steam (.vdf, .acf).</summary>
    public class VNode
    {
        public string Key { get; set; }
        public string Value { get; set; }
        public List<VNode> Children { get; set; }

        public bool IsObject => Children != null;

        public VNode Get(string key) =>
            Children?.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

        public string Str(string key) => Get(key)?.Value;

        public void Remove(string key) =>
            Children?.RemoveAll(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

        public void Set(string key, string value)
        {
            var n = Get(key);
            if (n != null) { n.Value = value; n.Children = null; }
            else Children.Add(new VNode { Key = key, Value = value });
        }
    }

    /// <summary>Lettura e scrittura del formato KeyValues di Steam.</summary>
    public static class Vdf
    {
        public static VNode Parse(string text)
        {
            int i = 0;
            var root = new VNode { Key = "", Children = new List<VNode>() };
            ParseInto(root, text, ref i, true);
            return root;
        }

        static void ParseInto(VNode parent, string t, ref int i, bool top)
        {
            while (true)
            {
                var key = Next(t, ref i, out bool keyQuoted);
                if (key == null) { if (!top) throw new FormatException("File VDF incompleto"); return; }
                if (key == "}" && !keyQuoted) { if (top) throw new FormatException("Parentesi in più nel file VDF"); return; }
                var val = Next(t, ref i, out bool valQuoted);
                if (val == null) throw new FormatException("File VDF incompleto");
                if (val == "{" && !valQuoted)
                {
                    var node = new VNode { Key = key, Children = new List<VNode>() };
                    parent.Children.Add(node);
                    ParseInto(node, t, ref i, false);
                }
                else parent.Children.Add(new VNode { Key = key, Value = val });
            }
        }

        static string Next(string t, ref int i, out bool quoted)
        {
            quoted = false;
            while (i < t.Length)
            {
                char c = t[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < t.Length && t[i + 1] == '/')
                {
                    while (i < t.Length && t[i] != '\n') i++;
                    continue;
                }
                break;
            }
            if (i >= t.Length) return null;
            if (t[i] == '{' || t[i] == '}') return t[i++].ToString();
            var sb = new StringBuilder();
            if (t[i] == '"')
            {
                quoted = true; i++;
                while (i < t.Length && t[i] != '"')
                {
                    if (t[i] == '\\' && i + 1 < t.Length)
                    {
                        char n = t[i + 1];
                        sb.Append(n == 'n' ? '\n' : n == 't' ? '\t' : n);
                        i += 2; continue;
                    }
                    sb.Append(t[i++]);
                }
                i++; // virgolette finali
                return sb.ToString();
            }
            while (i < t.Length && !char.IsWhiteSpace(t[i]) && t[i] != '{' && t[i] != '}' && t[i] != '"')
                sb.Append(t[i++]);
            return sb.ToString();
        }

        public static string Write(VNode root)
        {
            var sb = new StringBuilder();
            foreach (var c in root.Children) WriteNode(sb, c, 0);
            return sb.ToString();
        }

        static void WriteNode(StringBuilder sb, VNode n, int depth)
        {
            var tabs = new string('\t', depth);
            if (n.IsObject)
            {
                sb.Append(tabs).Append('"').Append(Esc(n.Key)).Append("\"\n");
                sb.Append(tabs).Append("{\n");
                foreach (var c in n.Children) WriteNode(sb, c, depth + 1);
                sb.Append(tabs).Append("}\n");
            }
            else
            {
                sb.Append(tabs).Append('"').Append(Esc(n.Key)).Append("\"\t\t\"")
                  .Append(Esc(n.Value)).Append("\"\n");
            }
        }

        static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
