using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace RetroFoot.Motor.Online;

// As observacoes de um aparelho, encerradas de uma vez (Dispose: nenhum aviso depois). Os caminhos
// debaixo do mesmo no vao numa ligacao so, com os mesmos avisos que teriam numa ligacao cada um:
// cada ligacao ao vivo e uma conexao aberta com o Firebase (o plano gratuito aceita 100 ao todo)
public sealed class Observacoes(IBanco b) : IDisposable
{
    readonly Dictionary<string, List<(string Filho, Action<string, JsonNode?> Mudou)>> _nos = new();
    readonly List<IDisposable> _ligadas = new();
    volatile bool _fim;

    // no: o caminho da ligacao; filho: o que interessa debaixo dele ("" = o proprio no)
    public void Em(string no, string filho, Action<string, JsonNode?> mudou)
    {
        if (!_nos.TryGetValue(no, out var l)) _nos[no] = l = new();
        l.Add((filho.Length == 0 ? "" : "/" + filho, mudou));
    }

    public void Ligar()
    {
        foreach (var (no, l) in _nos)
        {
            var d = b.Observar(no, (c, v) => { foreach (var (filho, mudou) in l) Avisar(c == "/" ? "" : c, v, filho, mudou); });
            lock (_ligadas) if (!_fim) { _ligadas.Add(d); continue; }
            d.Dispose();
        }
    }

    void Avisar(string mudado, JsonNode? v, string filho, Action<string, JsonNode?> mudou)
    {
        if (_fim) return;
        // a mudanca no filho ou debaixo dele; ou acima dele: o filho inteiro
        if (mudado == filho || mudado.StartsWith(filho + "/", StringComparison.Ordinal))
            mudou(mudado.Length == filho.Length ? "/" : mudado[filho.Length..], v?.DeepClone());
        else if (filho.StartsWith(mudado + "/", StringComparison.Ordinal))
        {
            foreach (var p in filho[mudado.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries)) v = (v as JsonObject)?[p];
            mudou("/", v?.DeepClone());
        }
    }

    public void Dispose()
    {
        _fim = true;
        List<IDisposable> l;
        lock (_ligadas) { l = _ligadas.ToList(); _ligadas.Clear(); }
        foreach (var d in l) d.Dispose();
    }
}
