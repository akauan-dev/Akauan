// Akauan · navegador leve para Windows
// Copyright (C) 2026 Os autores do Akauan
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pluma
{
    /// <summary>
    /// Gravações pequenas (sessão a cada 3 s depois de navegar, configurações) fora da thread da janela. O texto é
    /// montado na janela, e só a escrita no disco (com troca atômica do arquivo) vai para uma thread de fundo. Com o
    /// disco ocupado ou o antivírus olhando o arquivo, a janela não engasga mais. De cada arquivo, vale a versão
    /// mais nova; uma gravação velha nunca passa por cima de uma nova. Ao fechar o Akauan, Flush grava tudo na hora.
    /// </summary>
    static class SaveQueue
    {
        static readonly object Gate = new object();      // uma escrita por vez
        static readonly Dictionary<string, (long seq, string text)> Pending = new Dictionary<string, (long, string)>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, long> Written = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        static long _seq;
        static bool _draining;

        public static void Write(string path, string text)
        {
            lock (Pending)
            {
                Pending[path] = (++_seq, text);
                if (_draining) return;
                _draining = true;
            }
            Task.Run(() => Drain());
        }

        static void Drain()
        {
            while (true)
            {
                // Gate segurado desde antes de tirar o item da fila até ele estar no disco: um Flush (ao fechar o Akauan)
                // nunca encontra a fila vazia com uma gravação ainda a caminho. Antes, entre os dois passos, o Flush
                // voltava antes da hora e a última sessão podia não chegar ao disco.
                lock (Gate)
                {
                    string path, text;
                    long seq;
                    lock (Pending)
                    {
                        if (Pending.Count == 0) { _draining = false; return; }
                        var e = Pending.GetEnumerator();
                        e.MoveNext();
                        path = e.Current.Key;
                        (seq, text) = e.Current.Value;
                        Pending.Remove(path);
                    }
                    WriteIfNewer(path, seq, text);
                }
            }
        }

        /// <summary>
        /// O último texto gravado em cada arquivo. A sessão é pedida a cada página carregada e a cada troca de endereço
        /// (sites como o YouTube trocam sem recarregar), e muitas vezes nada mudou (recarregar, voltar à mesma página,
        /// título igual). Gravar o mesmo texto de novo custava a escrita, a troca atômica do arquivo e a leitura que o
        /// antivírus do Windows faz em todo arquivo novo: agora, igual ao que está no disco, não grava.
        /// </summary>
        static readonly Dictionary<string, string> LastText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static void WriteIfNewer(string path, long seq, string text)
        {
            lock (Gate)
            {
                if (Written.TryGetValue(path, out long done) && done >= seq) return; // já gravada uma versão mais nova
                if (!LastText.TryGetValue(path, out var last))
                {
                    // Primeira vez nesta abertura: compara com o que já está no arquivo (são arquivos pequenos).
                    try { last = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null; } catch { last = null; }
                }
                // (O arquivo pode ter sido apagado por fora, como a sessão ao fechar sem abas: aí grava de novo.)
                if (string.Equals(last, text, StringComparison.Ordinal) && System.IO.File.Exists(path)) { Written[path] = seq; LastText[path] = text; return; }
                try { MainForm.WriteAtomic(path, text); LastText[path] = text; }
                catch (Exception ex) { Log.Write("Gravar " + System.IO.Path.GetFileName(path) + ": " + ex.Message); LastText.Remove(path); }
                Written[path] = seq;
            }
        }

        /// <summary>Grava agora o que estiver esperando (o Akauan vai fechar ou precisa ler o arquivo em seguida).</summary>
        public static void Flush()
        {
            List<KeyValuePair<string, (long seq, string text)>> items;
            lock (Pending)
            {
                items = new List<KeyValuePair<string, (long, string)>>(Pending);
                Pending.Clear();
            }
            foreach (var kv in items) WriteIfNewer(kv.Key, kv.Value.seq, kv.Value.text);
            lock (Gate) { } // espera a escrita que a thread de fundo estiver fazendo
        }
    }
}
