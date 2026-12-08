using System;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RetroFoot.App;
using RetroFoot.Motor.Ciclo;
using RetroFoot.Motor.Online;
using RetroFoot.Motor.Save;
using Xunit;

namespace RetroFoot.App.Testes;

// O convidado que reconecta ou sai e volta (o JogoRemoto de verdade, no banco da memoria): a
// partida que ja passou nao abre por cima do time, e o jogo de antes nao mexe mais na tela
public class OnlineQuedasTestes
{
    const BindingFlags Priv = BindingFlags.Instance | BindingFlags.NonPublic;

    static bool Ate(Func<bool> cond, int ms = 10_000)
    {
        var fim = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < fim)
        {
            Dispatcher.UIThread.RunJobs();
            if (cond()) return true;
            Thread.Sleep(10);
        }
        return cond();
    }

    static object? Campo(object o, string nome) => o.GetType().GetField(nome, Priv)!.GetValue(o);

    sealed class Mesa : IDisposable
    {
        public readonly BancoMemoria Banco = new();
        public readonly Sala Host, Cli;
        public readonly Border Raiz;
        readonly Window _janela;
        readonly JogoEmCurso _jogo;
        readonly Equipa _time;
        public int Voltou;

        public Mesa()
        {
            Perfil.Classico43.Aplicar();
            var save = Ui.JogoNovo();
            _jogo = new JogoEmCurso(save, 77, new Configuracoes { Modificada = true }.OpcoesDoJogo(save, Ui.Dados), new Humano());
            _time = save.Equipas.First(e => save.Treinadores.Any(t => t.ID == e.Treinador && t.Humano != 0));
            Host = Sala.Criar(Banco, "host", "Juan", "teste", "Sala dos testes").GetAwaiter().GetResult();
            Cli = Sala.Entrar(Banco, "cli", Host.Codigo, "João").GetAwaiter().GetResult();
            Host.DarEquipa("cli", _time.ID).GetAwaiter().GetResult();
            Host.MarcarFase(Fases.Jogando).GetAwaiter().GetResult();
            _janela = new Window { Width = 1024, Height = 768, Content = new Border() };
            _janela.Show();
            Raiz = (Border)_janela.Content!;
        }

        public (JogoRemoto, ClienteOnline) Entrar()
        {
            var cli = new ClienteOnline(Cli);
            var r = new JogoRemoto(c => Raiz.Child = c, () => Voltou++, Cli, cli);
            typeof(JogoRemoto).GetField("_viuSorteio", Priv)!.SetValue(r, true);
            return (r, cli);
        }

        public void Publicar(string rodada, int versao) =>
            Banco.Gravar($"{Host.Raiz}/retrato", new JsonObject
            {
                ["rodada"] = rodada, ["versao"] = versao, ["host"] = "h1",
                ["dados"] = Convert.ToBase64String(_jogo.Fotografar(_time, _jogo.M.S.Jogos.First(j => j.Casa == _time.ID || j.Fora == _time.ID)).Bytes()),
            }).GetAwaiter().GetResult();

        public void Partida(string rodada) =>
            Banco.Gravar($"{Host.Raiz}/rodada/aoVivo", new JsonObject
            {
                ["rodada"] = rodada,
                ["inicio"] = new JsonObject
                {
                    ["rodada"] = rodada, ["host"] = "h1", ["titulo"] = Convert.ToBase64String(new byte[] { 65, 66 }), ["taca"] = false, ["save"] = AoVivo.Comprimir(_jogo.M.S.Gravar()),
                },
            }).GetAwaiter().GetResult();

        public bool Time => Raiz.GetVisualDescendants().OfType<TelaEquipa>().Any();
        public bool Jogando => Raiz.GetVisualDescendants().OfType<TelaJornada>().Any();

        public void Dispose() { TelaJornada.SoTime = null; _janela.Close(); }
    }

    [Fact]
    public void ReconectarNaPreparacaoNaoAbreAPartidaQuePassou() => Ui.Rodar(() =>
    {
        using var m = new Mesa();
        var (r, cli) = m.Entrar();
        try
        {
            m.Publicar("2026-1-L", 1);
            Assert.True(Ate(() => m.Time), "a tela do time nao abriu");
            m.Partida("2026-1-L");
            Assert.True(Ate(() => m.Jogando), "a partida nao abriu");
            // (a reconexao no meio da partida: a mesma tela, sem voltar ao minuto 0)
            var antes = Campo(r, "_jornada");
            m.Partida("2026-1-L");
            Ate(() => false, 300);
            Assert.Same(antes, Campo(r, "_jornada"));
            // a preparacao da rodada seguinte e, nela, a reconexao
            m.Publicar("2026-2-L", 2);
            Assert.True(Ate(() => m.Time && !m.Jogando), "a tela do time nao voltou");
            m.Partida("2026-1-L");
            Ate(() => false, 400);
            Assert.True(m.Time && !m.Jogando, "a partida velha abriu por cima do time");
            Assert.False((bool)Campo(r, "_pronto")!);
        }
        finally { ((DispatcherTimer)Campo(r, "_vigia")!).Stop(); cli.Dispose(); }
    });

    [Fact]
    public void QuemSaiuNaoVoltaParaATelaSozinho() => Ui.Rodar(() =>
    {
        using var m = new Mesa();
        var (r, cli) = m.Entrar();
        try
        {
            m.Publicar("2026-1-L", 1);
            Assert.True(Ate(() => m.Time), "a tela do time nao abriu");
            typeof(JogoRemoto).GetMethod("SairPorAgora", Priv)!.Invoke(r, null);
            Assert.True(Ate(() => m.Voltou == 1));
            var inicio = new Border();
            m.Raiz.Child = inicio;
            // o jogo segue na sala: nada disso aparece para quem saiu
            m.Partida("2026-1-L");
            m.Banco.Gravar($"{m.Host.Raiz}/host", JsonValue.Create("cli")).GetAwaiter().GetResult();
            m.Banco.Gravar(m.Host.Raiz, null).GetAwaiter().GetResult();
            Ate(() => false, 400);
            Assert.Same(inicio, m.Raiz.Child);
        }
        finally { ((DispatcherTimer)Campo(r, "_vigia")!).Stop(); cli.Dispose(); }
    });

    // o jogo gravado no aparelho do host a cada retrato: continua na mesma preparacao; no jogar com um
    // amigo, sem os amigos (o save volta a ser so do host)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OHostGravaOJogoACadaPreparacao(bool amigo) => Ui.Rodar(() =>
    {
        Perfil.Classico43.Aplicar();
        var arq = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrofoot-" + Guid.NewGuid().ToString("N") + ".e98");
        try
        {
            var save = Ui.JogoNovo();
            var op = new Configuracoes { Modificada = true }.OpcoesDoJogo(save, Ui.Dados) with { GravarQuando = 1 };
            var sessao = new Sessao(save, _ => { }, op, arq);
            int Humanos(Jogo98 j) => j.Treinadores.Count(t => t.Humano != 0);
            int antes = Humanos(save);
            var banco = new BancoMemoria();
            var sh = Sala.Criar(banco, "host", "Juan", "teste").GetAwaiter().GetResult();
            Sala.Entrar(banco, "cli", sh.Codigo, "Rui").GetAwaiter().GetResult();
            var time = save.Equipas.First(e => save.Treinadores.Any(t => t.ID == e.Treinador && t.Humano != 0));
            sh.DarEquipa("host", time.ID).GetAwaiter().GetResult();
            using var host = new HostOnline(sh, sessao.J) { ModoAmigo = amigo };
            host.ComecarModoAmigo();
            Assert.Equal(amigo ? antes + 1 : antes, Humanos(save));
            var r = sessao.J.Fotografar(time, save.Jogos.First(j => j.Casa == time.ID || j.Fora == time.ID));
            typeof(Sessao).GetMethod("GravarOnline", Priv)!.Invoke(sessao, new object[] { host, r });

            var gravado = Jogo98.Ler(System.IO.File.ReadAllBytes(arq));
            Assert.False(System.IO.File.Exists(arq + ".tmp"));
            Assert.Equal(antes, Humanos(gravado));
            (int Jornada, ushort Time)? parou = null;
            var volta = new JogoEmCurso(gravado, 5, op, new Humano { Preparar = (j, e, _) => { parou ??= (j.M.Jornada, e.ID); return true; } });
            var motor = new Thread(() => volta.Ciclo()) { IsBackground = true };
            motor.Start();
            Assert.True(motor.Join(20_000), "o jogo gravado nao continua");
            Assert.Equal((sessao.J.M.Jornada, time.ID), parou);
        }
        finally { System.IO.File.Delete(arq); TelaJornada.SoTime = null; }
    });
}
