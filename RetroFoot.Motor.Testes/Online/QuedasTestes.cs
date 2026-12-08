using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using RetroFoot.Motor.Base;
using RetroFoot.Motor.Ciclo;
using RetroFoot.Motor.Mercado;
using RetroFoot.Motor.Online;
using RetroFoot.Motor.Partida;
using RetroFoot.Motor.Rodada;
using RetroFoot.Motor.Save;
using Xunit;
using TRegras = RetroFoot.Motor.Regras.Regras;

namespace RetroFoot.Motor.Testes.Online;

// As quedas de rede do jogo online: ninguem perde a identidade, a vaga nem o time, e o jogo do
// host nao para por causa de uma oscilacao
public class QuedasTestes
{
    // o servidor do Firebase de mentira: cada pedido, uma resposta (ou um erro)
    sealed class Servidor(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public readonly List<string> Pedidos = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage p, CancellationToken ct)
        {
            lock (Pedidos) Pedidos.Add(p.RequestUri!.ToString());
            return Task.FromResult(f(p));
        }
        public int Conta(string parte) { lock (Pedidos) return Pedidos.Count(x => x.Contains(parte)); }
    }

    static HttpResponseMessage R(int codigo, string corpo) => new((HttpStatusCode)codigo) { Content = new StringContent(corpo, Encoding.UTF8, "application/json") };
    const string TokenOk = """{"id_token":"t","refresh_token":"r1","user_id":"antigo","expires_in":"3600"}""";
    const string NovaOk = """{"idToken":"t2","refreshToken":"r2","localId":"novo","expiresIn":"3600"}""";

    static string ArquivoDaIdentidade()
    {
        var arq = Path.Combine(Path.GetTempPath(), "retrofoot-id-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(arq, """{"uid":"antigo","refresh":"r1"}""");
        return arq;
    }

    [Theory]
    [InlineData(429, """{"error":{"message":"RESOURCE_EXHAUSTED"}}""")]
    [InlineData(503, "fora do ar")]
    [InlineData(400, """{"error":{"message":"API key not valid"}}""")]
    [InlineData(200, "<html>portal do wifi</html>")]
    [InlineData(200, "{}")]
    [InlineData(0, "")]   // o prazo esgotado
    public async Task FalhaAoRenovarNaoTrocaAIdentidade(int codigo, string corpo)
    {
        var arq = ArquivoDaIdentidade();
        try
        {
            bool falha = true;
            var srv = new Servidor(p => p.RequestUri!.Host.StartsWith("identitytoolkit") ? R(200, NovaOk)
                : !falha ? R(200, TokenOk) : codigo == 0 ? throw new TaskCanceledException() : R(codigo, corpo));
            var id = new IdentidadeFirebase(new HttpClient(srv), arq);
            await Assert.ThrowsAnyAsync<Exception>(() => id.Token());
            falha = false;
            Assert.Equal("t", await id.Token());
            Assert.Equal("antigo", id.Uid);
            Assert.Equal(0, srv.Conta("signUp"));
            Assert.Contains("antigo", File.ReadAllText(arq));
        }
        finally { File.Delete(arq); }
    }

    [Fact]
    public async Task IdentidadeApagadaNoServidorCriaOutra()
    {
        var arq = ArquivoDaIdentidade();
        try
        {
            var srv = new Servidor(p => p.RequestUri!.Host.StartsWith("identitytoolkit") ? R(200, NovaOk) : R(400, """{"error":{"message":"USER_NOT_FOUND"}}"""));
            var id = new IdentidadeFirebase(new HttpClient(srv), arq);
            Assert.Equal("t2", await id.Token());
            Assert.Equal("novo", id.Uid);
        }
        finally { File.Delete(arq); }
    }

    // a permissao negada nao e um token vencido: sem renovar o token nem repetir sem parar
    [Fact]
    public async Task PermissaoNegadaNaoPedeTokensSemParar()
    {
        var srv = new Servidor(p => p.RequestUri!.Host.StartsWith("banco") ? R(401, """{"error":"Permission denied"}""")
            : p.RequestUri.Host.StartsWith("identitytoolkit") ? R(200, NovaOk) : R(200, TokenOk));
        var http = new HttpClient(srv);
        var b = new BancoFirebase(http, new IdentidadeFirebase(http, null), "https://banco.teste");
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => b.Ler("salas/A/x"));
        using (b.Observar("salas/A/y", (_, _) => { })) await Task.Delay(700);
        Assert.Equal(1, srv.Conta("salas/A/y"));
        Assert.Equal(0, srv.Conta("securetoken"));
    }

    // uma ligacao ao vivo que morreu calada (a troca do Wi-Fi para o 4G) e refeita
    sealed class Muda : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) { await Task.Delay(-1, ct); return 0; }
        public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => ReadAsync(b.AsMemory(o, c), ct).AsTask();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) { }
        public override void Write(byte[] b, int o, int c) { }
    }

    [Fact]
    public async Task LigacaoMortaEReligada()
    {
        var srv = new Servidor(p => p.RequestUri!.Host.StartsWith("banco") ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Muda()) } : R(200, NovaOk));
        var http = new HttpClient(srv);
        var b = new BancoFirebase(http, new IdentidadeFirebase(http, null), "https://banco.teste") { PrazoSilencio = TimeSpan.FromMilliseconds(200) };
        using (b.Observar("salas/A/y", (_, _) => { }))
            for (int i = 0; i < 100 && srv.Conta("salas/A/y") < 2; i++) await Task.Delay(100);
        Assert.True(srv.Conta("salas/A/y") >= 2);
    }

    // uma ligacao so para varios caminhos, com os mesmos avisos de uma ligacao para cada um
    [Fact]
    public async Task UmaLigacaoParaVariosCaminhos()
    {
        var b = new BancoMemoria();
        await b.Gravar("s/rodada/aoVivo/inicio", JsonValue.Create(1));
        var um = new List<string>();
        var cada = new List<string>();
        string[] caminhos = { "aoVivo/inicio", "aoVivo/tique", "prazo" };
        using var junto = new Observacoes(b);
        foreach (var c in caminhos) junto.Em("s/rodada", c, (r, v) => um.Add(c + r + (v?.ToJsonString() ?? "null")));
        junto.Ligar();
        var soltos = caminhos.Select(c => b.Observar("s/rodada/" + c, (r, v) => cada.Add(c + r + (v?.ToJsonString() ?? "null")))).ToList();
        await b.Gravar("s/rodada/aoVivo", JsonNode.Parse("""{"inicio":2}"""));
        await b.Gravar("s/rodada/prazo", JsonNode.Parse("""{"segundos":3}"""));
        await b.Gravar("s/rodada/prazo/segundos", JsonValue.Create(4));
        await b.Gravar("s/rodada", null);
        Assert.Equal(cada, um);
        junto.Dispose();
        int n = um.Count;
        await b.Gravar("s/rodada/prazo", JsonValue.Create(9));
        Assert.Equal(n, um.Count);
        soltos.ForEach(x => x.Dispose());
    }

    // ---------------------------------------------------------------- a sala
    // um banco que falha quando mandam
    sealed class BancoInstavel(BancoMemoria b) : IBanco
    {
        public Func<string, string, bool> Falha = (_, _) => false;   // (operacao, caminho)
        public int Falhas;
        void Ver(string op, string c) { if (Falha(op, c)) { Interlocked.Increment(ref Falhas); throw new HttpRequestException("sem rede (teste)"); } }
        public Task<JsonNode?> Ler(string c, CancellationToken ct = default) { Ver("ler", c); return b.Ler(c, ct); }
        public Task Gravar(string c, JsonNode? v, CancellationToken ct = default) { Ver("gravar", c); return b.Gravar(c, v, ct); }
        public Task Atualizar(string c, JsonObject f, CancellationToken ct = default) { Ver("gravar", c); return b.Atualizar(c, f, ct); }
        public Task<string> Acrescentar(string c, JsonNode v, CancellationToken ct = default) { Ver("gravar", c); return b.Acrescentar(c, v, ct); }
        public Task<(JsonNode? Valor, string Etag)> LerComEtag(string c, CancellationToken ct = default) { Ver("ler", c); return b.LerComEtag(c, ct); }
        public Task<bool> GravarSe(string c, JsonNode? v, string e, CancellationToken ct = default) { Ver("gravar", c); return b.GravarSe(c, v, e, ct); }
        public IDisposable Observar(string c, Action<string, JsonNode?> m) => b.Observar(c, m);
    }

    [Theory]
    [InlineData(Fases.Criando)]
    [InlineData(Fases.Jogando)]
    [InlineData(Fases.Pausado)]
    public async Task SairDaSalaComTimeGuardaOLugar(string fase)
    {
        var b = new BancoMemoria();
        var sh = await Sala.Criar(b, "host", "Ana", "1");
        var sc = await Sala.Entrar(b, "cli", sh.Codigo, "Rui");
        await sh.MarcarFase(fase);
        await sh.DarEquipa("cli", 33);
        await sc.SairDaSala();
        await Sala.Entrar(b, "cli", sh.Codigo, "Rui");
        var j = (await sh.Jogadores()).Single(x => x.Uid == "cli");
        Assert.Equal((33, Estados.Preparando), (j.Equipa, j.Estado));
    }

    [Fact]
    public async Task SairDaSalaAntesDoJogoLiberaAVaga()
    {
        var b = new BancoMemoria();
        var sh = await Sala.Criar(b, "host", "Ana", "1");
        var sc = await Sala.Entrar(b, "cli", sh.Codigo, "Rui");
        await sc.SairDaSala();
        Assert.Single(await sh.Jogadores());
        // quem chega com o jogo sendo criado (ja sem lugar no sorteio) pede para entrar
        await sh.MarcarFase(Fases.Criando);
        sc = await Sala.Entrar(b, "cli", sh.Codigo, "Rui");
        Assert.Equal(Estados.Pedindo, (await sh.Jogadores()).Single(x => x.Uid == "cli").Estado);
        // (e desistir de pedir libera a vaga)
        await sc.SairDaSala();
        Assert.Single(await sh.Jogadores());
    }

    // a leitura do proprio lugar falhou ao voltar: um erro para tentar de novo, e nao o time zerado
    sealed class ErroDoServidor(BancoMemoria b) : DelegadoBanco(b)
    {
        public override Task<JsonNode?> Ler(string c, CancellationToken ct = default) =>
            c.Contains("/jogadores/") ? throw new InvalidOperationException("firebase 503") : base.Ler(c, ct);
    }

    class DelegadoBanco(BancoMemoria b) : IBanco
    {
        public virtual Task<JsonNode?> Ler(string c, CancellationToken ct = default) => b.Ler(c, ct);
        public Task Gravar(string c, JsonNode? v, CancellationToken ct = default) => b.Gravar(c, v, ct);
        public Task Atualizar(string c, JsonObject f, CancellationToken ct = default) => b.Atualizar(c, f, ct);
        public Task<string> Acrescentar(string c, JsonNode v, CancellationToken ct = default) => b.Acrescentar(c, v, ct);
        public Task<(JsonNode? Valor, string Etag)> LerComEtag(string c, CancellationToken ct = default) => b.LerComEtag(c, ct);
        public Task<bool> GravarSe(string c, JsonNode? v, string e, CancellationToken ct = default) => b.GravarSe(c, v, e, ct);
        public IDisposable Observar(string c, Action<string, JsonNode?> m) => b.Observar(c, m);
    }

    [Fact]
    public async Task VoltarComOServidorFalhandoNaoPerdeOTime()
    {
        var b = new BancoMemoria();
        var sh = await Sala.Criar(b, "host", "Ana", "1");
        await Sala.Entrar(b, "cli", sh.Codigo, "Rui");
        await sh.DarEquipa("cli", 33);
        await sh.MarcarFase(Fases.Jogando);
        await Assert.ThrowsAnyAsync<Exception>(() => Sala.Entrar(new ErroDoServidor(b), "cli", sh.Codigo, "Rui"));
        Assert.Equal(33, (await sh.Jogadores()).Single(x => x.Uid == "cli").Equipa);
    }

    // ---------------------------------------------------------------- o host
    static byte[] Entrada()
    {
        for (var d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            var f = Path.Combine(d, "Oraculo", "j3-entrada.e98");
            if (File.Exists(f)) return File.ReadAllBytes(f);
        }
        throw new FileNotFoundException("j3-entrada.e98");
    }

    static async Task<(Sala Host, Sala Cli, Jogo98 S, ushort Dele)> Preparar(IBanco doHost, BancoMemoria b)
    {
        var sh = await Sala.Criar(doHost, "host", "Ana", "1");
        var sc = await Sala.Entrar(b, "cli", sh.Codigo, "Rui");
        var s = Jogo98.Ler(Entrada());
        var minha = s.Equipas.First(e => MercadoJogo.HumanoAtivo(s.Treinadores.FirstOrDefault(t => t.ID == e.Treinador)));
        var dele = s.Equipas.First(e => e != minha && s.Divisoes[0].Equipas.Contains(e.ID));
        s.Treinadores.First(t => t.ID == dele.Treinador).Humano = 1;
        await sh.DarEquipa("host", minha.ID);
        await sh.DarEquipa("cli", dele.ID);
        return (sh, sc, s, dele.ID);
    }

    static void ProntoSempre(ClienteOnline cli, ushort time) => cli.NovoRetrato += (r, _, _, _) => _ = Task.Run(async () =>
    {
        var e = Jogo98.Ler(r.Save).Equipas.First(x => x.ID == time);
        Escalacao.Automatico(new Aleatorio(1), e);
        await cli.Pronto(new Preparo(e.Jogadores.Select(x => new Escalado(x.ID, Memoria.Escalacao(x))).ToList(), 20000, new(), 0));
    });

    // a rede falha em metade das leituras dos jogadores e das publicacoes: o jogo continua
    [Fact(Timeout = 120_000)]
    public async Task RedeInstavelNaoParaOJogoDoHost()
    {
        var b = new BancoMemoria();
        var ruim = new BancoInstavel(b);
        var (sh, sc, s, dele) = await Preparar(ruim, b);
        using var cli = new ClienteOnline(sc);
        ProntoSempre(cli, dele);
        int vez = 0, barreiras = 0, gravados = 0;
        HostOnline? host = null;
        var h = new Humano
        {
            Preparar = (_, e, jogo) =>
            {
                string antes = host!.Rodada;
                bool sair = host.Preparar(e, jogo);
                if (host.Rodada != antes) barreiras++;
                return sair || barreiras > 3;
            },
        };
        var jg = new JogoEmCurso(s, 99, Opcoes.Padrao with { Regras = TRegras.Launcher(8) }, h);
        ruim.Falha = (_, c) => (c.EndsWith("/jogadores") || c.EndsWith("/retrato")) && Interlocked.Increment(ref vez) % 2 == 1;
        host = new HostOnline(sh, jg);
        // (o jogo da rodada vai para o disco do host a cada preparacao)
        host.Publicando += r => { Assert.NotEmpty(Jogo98.Ler(r.Save).Equipas); gravados++; };
        Exception? erro = null;
        var motor = new Thread(() => { try { jg.Ciclo(); } catch (Exception ex) { erro = ex; } }) { IsBackground = true };
        motor.Start();
        Assert.True(await Task.Run(() => motor.Join(100_000)), "o motor travou");
        host.Dispose();
        Assert.Null(erro);
        Assert.True(ruim.Falhas > 3);
        Assert.Equal(4, barreiras);
        Assert.True(gravados >= 4);
        // (a partida que acabou nao fica no banco para quem reconecta na preparacao)
        Assert.Null(await b.Ler($"{sh.Raiz}/rodada/aoVivo/inicio"));
    }

    // outro assumiu enquanto o host estava sem rede: o motor daqui sai (como quem passa o host)
    [Fact(Timeout = 60_000)]
    public async Task HostQuePerdeuOPostoSaiSemErro()
    {
        var b = new BancoMemoria();
        var (sh, _, s, _) = await Preparar(b, b);
        HostOnline? host = null;
        bool saiu = false;
        string? passou = null;
        var h = new Humano { Preparar = (_, e, jogo) => saiu = host!.Preparar(e, jogo) };
        var jg = new JogoEmCurso(s, 99, Opcoes.Padrao with { Regras = TRegras.Launcher(8) }, h);
        host = new HostOnline(sh, jg);
        host.HostPassado += u => passou = u;
        var motor = new Thread(() => jg.Ciclo()) { IsBackground = true };
        motor.Start();
        for (int i = 0; i < 200 && await b.Ler($"{sh.Raiz}/retrato") == null; i++) await Task.Delay(50);
        await b.Gravar($"{sh.Raiz}/host", JsonValue.Create("cli"));
        Assert.True(await Task.Run(() => motor.Join(20_000)), "o motor nao saiu");
        host.Dispose();
        Assert.True(saiu && host.Passou);
        Assert.Equal("cli", passou);
    }
}
