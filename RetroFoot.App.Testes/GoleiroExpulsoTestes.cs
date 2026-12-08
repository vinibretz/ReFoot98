using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RetroFoot.App;
using RetroFoot.Motor.Online;
using RetroFoot.Motor.Partida;
using Xunit;

namespace RetroFoot.App.Testes;

// O goleiro expulso: com um goleiro no banco e substituicoes, a janela so fecha com ele em campo
// (nem o Voltar, nem o Enter, nem o Esc); sem troca possivel, fecha normalmente
public class GoleiroExpulsoTestes
{
    static void NaJanela(string perfil, System.Action<RetroFoot.Motor.Save.Equipa>? preparar, System.Action<TelaSubstituicao, System.Func<bool>> a) => Ui.Rodar(() =>
    {
        using var c = new Cena(Perfil.De(perfil), Opcoes4.Tudo.Cfg());
        var t = c.GoleiroExpulso(preparar);
        bool fechou = false;
        t.Fechou += () => fechou = true;
        Ui.Assentar(c.Janela);
        // tenta sair de todos os jeitos: o Enter, o Esc e o Voltar do Android
        a(t, () =>
        {
            t.Focus();
            foreach (var (k, f) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Escape, PhysicalKey.Escape) })
            {
                c.Janela.KeyPress(k, RawInputModifiers.None, f, null);
                c.Janela.KeyRelease(k, RawInputModifiers.None, f, null);
            }
            if (c.P.NoCelular) CUi.Folha.Voltar();
            Ui.Assentar(c.Janela);
            return fechou;
        });
    });

    [Theory]
    [MemberData(nameof(Perfil.Nomes), MemberType = typeof(Perfil))]
    public void SoFechaComOGoleiroDoBancoEmCampo(string perfil) => NaJanela(perfil, null, (t, sair) =>
    {
        Assert.False(sair());
        // (nem gastando as substituicoes com jogadores de linha)
        Assert.False(TrocaDoGoleiro.Trocar(t, false));
        Assert.True(TrocaDoGoleiro.Fazer(t));
        Assert.True(sair());
    });

    [Theory]
    [MemberData(nameof(Perfil.Nomes), MemberType = typeof(Perfil))]
    public void SemGoleiroNoBancoFecha(string perfil) => NaJanela(perfil, e =>
    {
        foreach (var p in e.Jogadores.Where(p => p.Posicao == 0)) Memoria.MudarEscalacao(p, Memoria.EscFora);
    }, (_, sair) => Assert.True(sair()));

    [Theory]
    [MemberData(nameof(Perfil.Nomes), MemberType = typeof(Perfil))]
    public void SemSubstituicoesFecha(string perfil) =>
        NaJanela(perfil, e => Memoria.MudarSubstituicoes(e, 0), (_, sair) => Assert.True(sair()));

    // no online, acabou o prazo sem a troca (do host ou de um convidado): entra o goleiro do banco,
    // no lugar de um jogador de linha; sem goleiro no banco, nada muda
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void OnlineSemRespostaEntraOGoleiroDoBanco(bool timeDoHost, bool comGoleiro) => Ui.Rodar(() =>
    {
        using var c = new Cena(Perfil.Classico43, Opcoes4.Tudo.Cfg());
        var (jg, lado) = LigacaoPartida.JogoDemo(c.S);
        var e = jg.Equipa[lado]!;
        var expulso = e.Jogadores.First(p => p.Posicao == 0 && Memoria.Escalacao(p) == Memoria.EscTitular);
        Memoria.MudarEscalacao(expulso, Memoria.EscFora);
        if (!comGoleiro) foreach (var p in e.Jogadores.Where(p => p.Posicao == 0)) Memoria.MudarEscalacao(p, Memoria.EscFora);

        var banco = new BancoMemoria();
        var sh = Sala.Criar(banco, "host", "Juan", "teste", "Sala dos testes").GetAwaiter().GetResult();
        Sala.Entrar(banco, "cli", sh.Codigo, "João").GetAwaiter().GetResult();
        sh.DarEquipa(timeDoHost ? "host" : "cli", e.ID).GetAwaiter().GetResult();
        using var host = new HostOnline(sh, c.S.J);
        typeof(HostOnline).GetMethod("AtualizarJogadores", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(host, null);
        Assert.Equal(!timeDoHost, host.Remota(e));
        c.S.LigarOnline(host);

        var (pergunta, pausa) = (HostOnline.PrazoPergunta, HostOnline.PrazoPausa);
        HostOnline.PrazoPergunta = HostOnline.PrazoPausa = TimeSpan.FromMilliseconds(500);
        try
        {
            // (o gancho na thread do motor; aqui, a da interface)
            var t = Task.Run(() => c.S.J.H.Substituicao!(jg, lado, expulso, 3));
            var fim = DateTime.UtcNow.AddSeconds(20);
            while (!t.IsCompleted && DateTime.UtcNow < fim) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            Assert.True(t.IsCompleted, "o jogo ficou parado");
            t.GetAwaiter().GetResult();
        }
        finally { (HostOnline.PrazoPergunta, HostOnline.PrazoPausa) = (pergunta, pausa); }

        var tit = e.Jogadores.Where(p => Memoria.Escalacao(p) == Memoria.EscTitular).ToList();
        Assert.Equal(10, tit.Count);
        Assert.Equal(comGoleiro ? 1 : 0, tit.Count(p => p.Posicao == 0));
        Assert.Equal(comGoleiro ? 2 : 3, Memoria.Substituicoes(e));
    });
}
