using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace RetroFoot.Motor.Online;

// O projeto Firebase do RetroFoot (gratuito, plano Spark): o Realtime Database e a chave da Web
// API (nao e segredo; a protecao sao as regras do banco, docs/firebase-regras.json)
public static class ConfigFirebase
{
    public const string Banco = "https://retrofootapp-default-rtdb.firebaseio.com";
    public const string Chave = "AIzaSyAc5RNhR-6u0uxIXZBx6xII6Y1uhvAg15o";
}

// A identidade anonima do aparelho no Firebase Auth (sem login para o jogador): criada uma vez
// (accounts:signUp) e guardada no arquivo; o token de 1 hora e renovado com o refresh token
public sealed class IdentidadeFirebase
{
    readonly HttpClient _http;
    readonly string _chave;
    readonly string? _arquivo;
    readonly SemaphoreSlim _trava = new(1, 1);
    string? _refresh, _token;
    DateTime _expira;

    public string Uid { get; private set; } = "";

    public IdentidadeFirebase(HttpClient http, string? arquivo, string chave = ConfigFirebase.Chave)
    {
        _http = http; _arquivo = arquivo; _chave = chave;
        try
        {
            if (arquivo != null && File.Exists(arquivo) && JsonNode.Parse(File.ReadAllText(arquivo)) is JsonObject o)
            {
                Uid = (string?)o["uid"] ?? "";
                _refresh = (string?)o["refresh"];
            }
        }
        catch { }
    }

    public async Task<string> Token(CancellationToken ct = default)
    {
        await _trava.WaitAsync(ct);
        try
        {
            if (_token != null && DateTime.UtcNow < _expira) return _token;
            JsonObject r;
            if (_refresh != null)
            {
                // (so o servidor dizendo que a identidade nao existe mais faz uma nova. O prazo
                // esgotado, o 429, o 5xx ou uma resposta estranha (o portal de um Wi-Fi) sao falhas
                // passageiras: com outra identidade o jogador perdia a vaga e o time)
                try
                {
                    r = await Post($"https://securetoken.googleapis.com/v1/token?key={_chave}",
                        new FormUrlEncodedContent(new[] { KeyValuePair.Create("grant_type", "refresh_token"), KeyValuePair.Create("refresh_token", _refresh) }), ct);
                    _token = (string?)r["id_token"] ?? throw new InvalidOperationException("auth: resposta sem token");
                    _refresh = (string?)r["refresh_token"] ?? _refresh;
                    Uid = (string?)r["user_id"] ?? Uid;
                    _expira = DateTime.UtcNow.AddSeconds(int.Parse((string?)r["expires_in"] ?? "3600") - 300);
                    Guardar();
                    return _token;
                }
                catch (IdentidadeInvalida) { _refresh = null; }   // a identidade sumiu: uma nova
            }
            r = await Post($"https://identitytoolkit.googleapis.com/v1/accounts:signUp?key={_chave}",
                new StringContent("""{"returnSecureToken":true}""", Encoding.UTF8, "application/json"), ct);
            _token = (string?)r["idToken"] ?? throw new InvalidOperationException("auth: resposta sem token");
            _refresh = (string?)r["refreshToken"];
            Uid = (string?)r["localId"] ?? "";
            _expira = DateTime.UtcNow.AddSeconds(int.Parse((string?)r["expiresIn"] ?? "3600") - 300);
            Guardar();
            return _token;
        }
        finally { _trava.Release(); }
    }

    public void Esquecer() { _token = null; }

    sealed class IdentidadeInvalida(string m) : Exception(m);
    static readonly string[] Invalida = { "TOKEN_EXPIRED", "USER_NOT_FOUND", "USER_DISABLED", "INVALID_REFRESH_TOKEN" };

    // (com prazo: um pedido preso segurava todos os outros, que esperam o token)
    async Task<JsonObject> Post(string url, HttpContent corpo, CancellationToken ct)
    {
        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        prazo.CancelAfter(TimeSpan.FromSeconds(20));
        ct = prazo.Token;
        using var resp = await _http.PostAsync(url, corpo, ct);
        var txt = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode == HttpStatusCode.BadRequest && Array.Exists(Invalida, txt.Contains)) throw new IdentidadeInvalida(txt);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"auth {(int)resp.StatusCode}: {txt}");
        return JsonNode.Parse(txt) as JsonObject ?? throw new InvalidOperationException("auth: resposta vazia");
    }

    void Guardar()
    {
        if (_arquivo == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_arquivo)!);
            // (num arquivo ao lado e entao no lugar: o app morto a meio da escrita nao perde a identidade)
            File.WriteAllText(_arquivo + ".tmp", new JsonObject { ["uid"] = Uid, ["refresh"] = _refresh }.ToJsonString());
            File.Move(_arquivo + ".tmp", _arquivo, true);
        }
        catch { }
    }
}

// O banco da sala no Firebase Realtime Database, pela API REST (GET/PUT/PATCH/POST/DELETE em
// <caminho>.json?auth=<token>; ETag e if-match para a escrita condicional; text/event-stream
// para observar). Sem SDK: so HttpClient, igual no computador e no Android.
public sealed class BancoFirebase : IBanco
{
    readonly HttpClient _http;
    readonly IdentidadeFirebase _id;
    readonly string _url;

    public BancoFirebase(HttpClient http, IdentidadeFirebase id, string url = ConfigFirebase.Banco)
    {
        _http = http; _id = id; _url = url.TrimEnd('/');
    }

    public string Uid => _id.Uid;

    async Task<string> Url(string caminho, CancellationToken ct) =>
        $"{_url}/{caminho.Trim('/')}.json?auth={Uri.EscapeDataString(await _id.Token(ct))}";

    // o prazo de cada pedido (a ligacao ao vivo do Observar nao tem)
    public static TimeSpan PrazoPedido = TimeSpan.FromSeconds(30);

    // o Firebase responde 401 tanto para o token vencido como para as regras que recusam: so o
    // primeiro pede um token novo (renovar a cada recusa esgotava o limite do servidor)
    static async Task<bool> Negado(HttpResponseMessage r, CancellationToken ct) =>
        r.StatusCode == HttpStatusCode.Unauthorized && (await r.Content.ReadAsStringAsync(ct)).Contains("Permission denied", StringComparison.OrdinalIgnoreCase);

    async Task<HttpResponseMessage> Enviar(Func<string, HttpRequestMessage> pedido, string caminho, CancellationToken ct, bool aceitar412 = false)
    {
        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        prazo.CancelAfter(PrazoPedido);
        ct = prazo.Token;
        for (int tentativa = 0; ; tentativa++)
        {
            var resp = await _http.SendAsync(pedido(await Url(caminho, ct)), ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized && tentativa == 0 && !await Negado(resp, ct)) { resp.Dispose(); _id.Esquecer(); continue; }
            if (resp.IsSuccessStatusCode || (aceitar412 && resp.StatusCode == HttpStatusCode.PreconditionFailed)) return resp;
            var txt = await resp.Content.ReadAsStringAsync(ct);
            resp.Dispose();
            throw new InvalidOperationException($"firebase {(int)resp.StatusCode} em {caminho}: {txt}");
        }
    }

    static StringContent Json(JsonNode? n) => new(n?.ToJsonString() ?? "null", Encoding.UTF8, "application/json");

    public async Task<JsonNode?> Ler(string caminho, CancellationToken ct = default)
    {
        using var r = await Enviar(u => new HttpRequestMessage(HttpMethod.Get, u), caminho, ct);
        return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct));
    }

    public async Task Gravar(string caminho, JsonNode? valor, CancellationToken ct = default)
    {
        if (valor == null) { using var d = await Enviar(u => new HttpRequestMessage(HttpMethod.Delete, u), caminho, ct); return; }
        using var r = await Enviar(u => new HttpRequestMessage(HttpMethod.Put, u) { Content = Json(valor) }, caminho, ct);
    }

    public async Task Atualizar(string caminho, JsonObject filhos, CancellationToken ct = default)
    {
        using var r = await Enviar(u => new HttpRequestMessage(HttpMethod.Patch, u) { Content = Json(filhos) }, caminho, ct);
    }

    public async Task<string> Acrescentar(string caminho, JsonNode valor, CancellationToken ct = default)
    {
        using var r = await Enviar(u => new HttpRequestMessage(HttpMethod.Post, u) { Content = Json(valor) }, caminho, ct);
        return (string?)JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))?["name"] ?? "";
    }

    public async Task<(JsonNode? Valor, string Etag)> LerComEtag(string caminho, CancellationToken ct = default)
    {
        using var r = await Enviar(u =>
        {
            var m = new HttpRequestMessage(HttpMethod.Get, u);
            m.Headers.Add("X-Firebase-ETag", "true");
            return m;
        }, caminho, ct);
        string etag = r.Headers.TryGetValues("ETag", out var v) ? string.Join("", v) : "";
        return (JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)), etag);
    }

    public async Task<bool> GravarSe(string caminho, JsonNode? valor, string etag, CancellationToken ct = default)
    {
        using var r = await Enviar(u =>
        {
            var m = new HttpRequestMessage(valor == null ? HttpMethod.Delete : HttpMethod.Put, u);
            if (valor != null) m.Content = Json(valor);
            m.Headers.TryAddWithoutValidation("if-match", etag);
            return m;
        }, caminho, ct, aceitar412: true);
        return r.StatusCode != HttpStatusCode.PreconditionFailed;
    }

    // o Firebase manda um "keep-alive" a cada 30 s: sem nada por este tempo, a ligacao morreu calada
    // (o celular trocou de rede ou ficou suspenso) e e refeita
    public TimeSpan PrazoSilencio = TimeSpan.FromSeconds(70);

    // o SSE do Firebase: "put" (troca o no do caminho) e "patch" (troca filhos); "keep-alive";
    // "cancel" (regras): de novo, depois de um tempo; "auth_revoked" (token vencido): com um token novo. Caiu a
    // ligacao: de novo depois de um tempo (o "put" inicial manda o no inteiro outra vez)
    public IDisposable Observar(string caminho, Action<string, JsonNode?> mudou)
    {
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            int espera = 1000;
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var pedido = new HttpRequestMessage(HttpMethod.Get, await Url(caminho, cts.Token));
                    pedido.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    using var resp = await _http.SendAsync(pedido, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    if (resp.StatusCode == HttpStatusCode.Unauthorized && !await Negado(resp, cts.Token)) _id.Esquecer();
                    resp.EnsureSuccessStatusCode();
                    using var leitor = new StreamReader(await resp.Content.ReadAsStreamAsync(cts.Token));
                    string? evento = null;
                    using var silencio = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    while (!cts.IsCancellationRequested)
                    {
                        silencio.CancelAfter(PrazoSilencio);
                        if (await leitor.ReadLineAsync(silencio.Token) is not { } linha) break;
                        if (linha.StartsWith("event:")) { evento = linha[6..].Trim(); continue; }
                        if (!linha.StartsWith("data:")) continue;
                        var dados = linha[5..].Trim();
                        if (evento == "auth_revoked") { _id.Esquecer(); break; }
                        if (evento == "cancel") break;
                        if (evento is not ("put" or "patch") || JsonNode.Parse(dados) is not JsonObject o) continue;
                        espera = 1000;
                        var p = (string?)o["path"] ?? "/";
                        var d = o["data"]?.DeepClone();
                        if (evento == "put") mudou(p, d);
                        else if (d is JsonObject filhos)
                            foreach (var (k, v) in filhos) mudou(p.TrimEnd('/') + "/" + k, v?.DeepClone());
                    }
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch { }
                try { await Task.Delay(espera, cts.Token); } catch { return; }
                espera = Math.Min(espera * 2, 15000);
            }
        });
        return new Saida(cts);
    }

    // (pode ser chamado mais de uma vez: uma tela que sai e volta e sai de novo da arvore; o Cancel
    // de um CancellationTokenSource ja descartado derrubava o app)
    sealed class Saida(CancellationTokenSource cts) : IDisposable
    {
        int _feito;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _feito, 1) != 0) return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }
}
