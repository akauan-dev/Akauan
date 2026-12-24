// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Pluma
{
    /// <summary>
    /// Leitor e escritor de JSON para o que a abertura usa (configurações, abas, favoritos, lista de extensões e as opções
    /// do script das páginas). O do .NET (JavaScriptSerializer) mora no System.Web: o primeiro uso carrega o System.Web, o
    /// System.Configuration, o System.Xml e o webengine4.dll, e lê os arquivos de configuração do .NET, tudo no caminho da
    /// janela. Aqui só o comum é aceito; qualquer coisa fora disso (TryRead/TryWrite falsos) vai para o do .NET, como antes,
    /// e o resultado é o mesmo nos dois.
    /// </summary>
    static class JsonLite
    {
        sealed class NotCommon : Exception { }

        // ------------------------------------------------------------------ Leitura

        public static bool TryRead<T>(string json, out T value)
        {
            value = default(T);
            if (json == null) return false;
            try
            {
                var r = new Reader(json);
                var v = r.Read(typeof(T), 0);
                r.End();
                value = (T)v;
                return true;
            }
            catch (NotCommon) { return false; }
            catch (Exception) { return false; } // (texto estranho: quem decide é o leitor do .NET)
        }

        sealed class Reader
        {
            readonly string _s;
            int _i;
            readonly StringBuilder _b = new StringBuilder();
            public Reader(string s) { _s = s; }

            char Next()
            {
                while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\n' || _s[_i] == '\r' || _s[_i] == '\t')) _i++;
                if (_i >= _s.Length) throw new NotCommon();
                return _s[_i];
            }

            void Take(char c) { if (Next() != c) throw new NotCommon(); _i++; }

            public void End()
            {
                while (_i < _s.Length) { if (!char.IsWhiteSpace(_s[_i])) throw new NotCommon(); _i++; }
            }

            bool Word(string w)
            {
                if (string.CompareOrdinal(_s, _i, w, 0, w.Length) != 0) return false;
                if (_i + w.Length < _s.Length && char.IsLetterOrDigit(_s[_i + w.Length])) throw new NotCommon();
                _i += w.Length;
                return true;
            }

            public object Read(Type t, int depth)
            {
                if (depth > 100) throw new NotCommon();
                char c = Next();
                if (c == 'n' && Word("null"))
                {
                    if (t.IsValueType) throw new NotCommon();
                    return null;
                }
                if (t == typeof(string)) { if (c != '"' || Date()) throw new NotCommon(); return Str(); }
                if (t == typeof(bool))
                {
                    if (c == 't' && Word("true")) return true;
                    if (c == 'f' && Word("false")) return false;
                    throw new NotCommon();
                }
                if (t == typeof(int)) return Number(true);
                if (t == typeof(double)) return Number(false);
                if (t == typeof(DateTime)) return ReadDate();
                if (t.IsGenericType)
                {
                    var g = t.GetGenericTypeDefinition();
                    var a = t.GetGenericArguments();
                    if (g == typeof(List<>)) return List((IList)Activator.CreateInstance(t), a[0], depth);
                    if (g == typeof(Dictionary<,>) && a[0] == typeof(string)) return Map((IDictionary)Activator.CreateInstance(t), a[1], depth);
                    throw new NotCommon();
                }
                if (t.IsClass && t.Assembly == typeof(JsonLite).Assembly) return Obj(t, depth);
                throw new NotCommon();
            }

            object List(IList l, Type item, int depth)
            {
                Take('[');
                if (Next() == ']') { _i++; return l; }
                for (; ; )
                {
                    l.Add(Read(item, depth + 1));
                    char c = Next(); _i++;
                    if (c == ']') return l;
                    if (c != ',') throw new NotCommon();
                }
            }

            object Map(IDictionary d, Type item, int depth)
            {
                Take('{');
                if (Next() == '}') { _i++; return d; }
                for (; ; )
                {
                    if (Next() != '"') throw new NotCommon();
                    var k = Str();
                    // "__type": o leitor do .NET o trata de outro jeito.
                    if (k == "__type") throw new NotCommon();
                    Take(':');
                    d[k] = Read(item, depth + 1);
                    char c = Next(); _i++;
                    if (c == '}') return d;
                    if (c != ',') throw new NotCommon();
                }
            }

            object Obj(Type t, int depth)
            {
                var props = Props(t);
                var o = Activator.CreateInstance(t);
                Take('{');
                if (Next() == '}') { _i++; return o; }
                for (; ; )
                {
                    if (Next() != '"') throw new NotCommon();
                    var k = Str();
                    if (k == "__type") throw new NotCommon();
                    Take(':');
                    if (props.TryGetValue(k, out var p)) p.SetValue(o, Read(p.PropertyType, depth + 1), null);
                    else Skip(depth + 1); // opção de outra versão
                    char c = Next(); _i++;
                    if (c == '}') return o;
                    if (c != ',') throw new NotCommon();
                }
            }

            /// <summary>Um valor que ninguém vai usar: só confere que é JSON comum.</summary>
            void Skip(int depth)
            {
                if (depth > 100) throw new NotCommon();
                char c = Next();
                if (c == '"') { Str(); return; }
                if (c == 't') { if (!Word("true")) throw new NotCommon(); return; }
                if (c == 'f') { if (!Word("false")) throw new NotCommon(); return; }
                if (c == 'n') { if (!Word("null")) throw new NotCommon(); return; }
                if (c == '[')
                {
                    _i++;
                    if (Next() == ']') { _i++; return; }
                    for (; ; ) { Skip(depth + 1); c = Next(); _i++; if (c == ']') return; if (c != ',') throw new NotCommon(); }
                }
                if (c == '{')
                {
                    _i++;
                    if (Next() == '}') { _i++; return; }
                    for (; ; )
                    {
                        if (Next() != '"') throw new NotCommon();
                        if (Str() == "__type") throw new NotCommon();
                        Take(':');
                        Skip(depth + 1);
                        c = Next(); _i++;
                        if (c == '}') return;
                        if (c != ',') throw new NotCommon();
                    }
                }
                Number(false);
            }

            object Number(bool whole)
            {
                int a = _i, n = _s.Length;
                if (_i < n && _s[_i] == '-') _i++;
                int digits = _i;
                while (_i < n && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                if (_i == digits || (_s[digits] == '0' && _i > digits + 1)) throw new NotCommon(); // (007 não é número em JSON)
                bool real = false;
                if (_i < n && _s[_i] == '.')
                {
                    real = true;
                    int f = ++_i;
                    while (_i < n && _s[_i] >= '0' && _s[_i] <= '9') _i++;
                    if (_i == f) throw new NotCommon();
                }
                if (_i < n && (_s[_i] == 'e' || _s[_i] == 'E')) throw new NotCommon();
                if (_i < n && char.IsLetterOrDigit(_s[_i])) throw new NotCommon();
                var text = _s.Substring(a, _i - a);
                if (whole)
                {
                    if (real || !int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v)) throw new NotCommon();
                    return v;
                }
                if (text.Length > 25 || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) throw new NotCommon();
                return d;
            }

            bool Date() => string.CompareOrdinal(_s, _i, "\"\\/Date(", 0, 8) == 0;

            object ReadDate()
            {
                if (!Date()) throw new NotCommon();
                int a = _i + 8, e = a;
                if (e < _s.Length && _s[e] == '-') e++;
                while (e < _s.Length && _s[e] >= '0' && _s[e] <= '9') e++;
                if (e == a || string.CompareOrdinal(_s, e, ")\\/\"", 0, 4) != 0) throw new NotCommon();
                long ms = long.Parse(_s.Substring(a, e - a), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                _i = e + 4;
                return new DateTime(checked(ms * 10000 + new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks), DateTimeKind.Utc);
            }

            string Str()
            {
                int a = ++_i, n = _s.Length;
                // Quase todo texto vem sem nenhum escape: um pedaço só.
                while (_i < n && _s[_i] != '"' && _s[_i] != '\\') _i++;
                if (_i >= n) throw new NotCommon();
                if (_s[_i] == '"') return _s.Substring(a, _i++ - a);
                _b.Length = 0;
                _b.Append(_s, a, _i - a);
                while (_i < n)
                {
                    char c = _s[_i++];
                    if (c == '"') return _b.ToString();
                    if (c != '\\') { _b.Append(c); continue; }
                    if (_i >= n) break;
                    c = _s[_i++];
                    switch (c)
                    {
                        case '"': case '\\': case '/': case '\'': _b.Append(c); break;
                        case 'b': _b.Append('\b'); break;
                        case 'f': _b.Append('\f'); break;
                        case 'n': _b.Append('\n'); break;
                        case 'r': _b.Append('\r'); break;
                        case 't': _b.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > n || !int.TryParse(_s.Substring(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int u)) throw new NotCommon();
                            _b.Append((char)u);
                            _i += 4;
                            break;
                        default: throw new NotCommon();
                    }
                }
                throw new NotCommon();
            }
        }

        static readonly Dictionary<Type, Dictionary<string, PropertyInfo>> Known = new Dictionary<Type, Dictionary<string, PropertyInfo>>();

        static Dictionary<string, PropertyInfo> Props(Type t)
        {
            lock (Known)
            {
                if (Known.TryGetValue(t, out var d)) return d;
                d = new Dictionary<string, PropertyInfo>(StringComparer.OrdinalIgnoreCase); // (o do .NET também não liga para maiúsculas)
                foreach (var p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                    if (p.GetSetMethod() != null) d[p.Name] = p;
                return Known[t] = d;
            }
        }

        // ------------------------------------------------------------------ Escrita

        /// <summary>Textos, números, sim/não, listas e dicionários: o mesmo texto que o escritor do .NET faria.</summary>
        public static bool TryWrite(object o, out string json)
        {
            json = null;
            try
            {
                var b = new StringBuilder(1024);
                Write(b, o, 0);
                json = b.ToString();
                return true;
            }
            catch (NotCommon) { return false; }
        }

        static void Write(StringBuilder b, object o, int depth)
        {
            if (depth > 50) throw new NotCommon();
            switch (o)
            {
                case null: b.Append("null"); return;
                case string s: Text(b, s); return;
                case bool v: b.Append(v ? "true" : "false"); return;
                case int n: b.Append(n.ToString(CultureInfo.InvariantCulture)); return;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d)) throw new NotCommon();
                    b.Append(d.ToString("r", CultureInfo.InvariantCulture));
                    return;
                case Dictionary<string, object> m:
                    b.Append('{');
                    bool first = true;
                    foreach (var kv in m) { if (!first) b.Append(','); first = false; Text(b, kv.Key); b.Append(':'); Write(b, kv.Value, depth + 1); }
                    b.Append('}');
                    return;
                case Dictionary<string, double> m:
                    b.Append('{');
                    first = true;
                    foreach (var kv in m) { if (!first) b.Append(','); first = false; Text(b, kv.Key); b.Append(':'); Write(b, kv.Value, depth + 1); }
                    b.Append('}');
                    return;
                case string[] _: case List<string> _: case List<Dictionary<string, object>> _: case object[] _:
                    b.Append('[');
                    first = true;
                    foreach (var x in (IEnumerable)o) { if (!first) b.Append(','); first = false; Write(b, x, depth + 1); }
                    b.Append(']');
                    return;
                default: throw new NotCommon();
            }
        }

        static void Text(StringBuilder b, string s)
        {
            b.Append('"');
            int from = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                string e;
                switch (c)
                {
                    case '"': e = "\\\""; break;
                    case '\\': e = "\\\\"; break;
                    case '\r': e = "\\r"; break;
                    case '\n': e = "\\n"; break;
                    case '\t': e = "\\t"; break;
                    case '\b': e = "\\b"; break;
                    case '\f': e = "\\f"; break;
                    default:
                        if (c >= ' ' && c != '\'' && c != '<' && c != '>' && c != '&' && c != '\u0085' && c != '\u2028' && c != '\u2029') continue;
                        e = "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture);
                        break;
                }
                b.Append(s, from, i - from).Append(e);
                from = i + 1;
            }
            b.Append(s, from, s.Length - from).Append('"');
        }
    }
}
