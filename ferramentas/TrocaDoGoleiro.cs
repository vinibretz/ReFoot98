using System.Collections.Generic;
using System.Reflection;
using Avalonia.Controls;
using RetroFoot.App;
using RetroFoot.Motor.Save;

// (nos soaks e no RetroFoot.App.Testes) A janela do goleiro expulso so fecha com o goleiro do banco em
// campo: escolhe o ultimo titular e um reserva e aperta o Substituir dela, em qualquer visual.
static class TrocaDoGoleiro
{
    const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;

    static object? Campo(object o, string nome) => o.GetType().GetField(nome, F)?.GetValue(o);

    // quem tem as listas: a propria janela (Classico) ou a do visual dentro dela
    static object Dentro(TelaSubstituicao t)
    {
        object o = t;
        while (o is ContentControl { Content: UserControl c } && Campo(c, "_tit") is List<Jogador>) o = c;
        return o;
    }

    // so com o goleiro expulso e um goleiro no banco; true se havia o que trocar
    public static bool Fazer(object? janela) => janela is TelaSubstituicao t && Campo(t, "_motivo") is 3 && Trocar(t, true);

    // goleiro: entra o goleiro do banco; senao, o primeiro jogador de linha
    public static bool Trocar(TelaSubstituicao t, bool goleiro)
    {
        var o = Dentro(t);
        var tit = (List<Jogador>)Campo(o, "_tit")!;
        var res = (List<Jogador>)Campo(o, "_res")!;
        int entra = res.FindIndex(p => (p.Posicao == 0) == goleiro), antes = res.Count;
        if (entra < 0 || tit.Count == 0 || (goleiro && tit.Exists(p => p.Posicao == 0))) return false;
        Escolher(o, "Tit", "_selT", tit.Count - 1);
        Escolher(o, "Res", "_selR", entra);
        o.GetType().GetMethod("Atualizar", F)!.Invoke(o, null);
        o.GetType().GetMethod("Substituir", F)!.Invoke(o, null);
        return res.Count < antes;
    }

    static void Escolher(object o, string lista, string sel, int i)
    {
        if (Campo(o, "_lista" + lista) is { } l) l.GetType().GetProperty("Sel")!.SetValue(l, i);
        else o.GetType().GetField(sel, F)!.SetValue(o, i);
    }
}
