using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace RetroFoot.Android;

// O host de um jogo online no celular (docs/multiplayer-online.md): o jogo roda neste aparelho e
// os outros esperam por ele. Sem isto o Android para o app em segundo plano (ou com a tela
// apagada) e a rodada de todos trava. O convidado tambem: sem isto, trocar de app ou apagar a tela
// o desconectava da sala. Um servico em primeiro plano com a notificacao "jogo online
// em andamento" e um WakeLock parcial (a CPU continua) enquanto a sala esta aberta.
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class ServicoOnline : Service
{
    const string Canal = "online";
    const int Id = 4242;
    PowerManager.WakeLock? _trava;

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var nm = (NotificationManager)GetSystemService(NotificationService)!;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            nm.CreateNotificationChannel(new NotificationChannel(Canal, "Jogo online", NotificationImportance.Low));
        var abrir = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var n = (Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(this, Canal) : new Notification.Builder(this))
            .SetContentTitle(RetroFoot.App.TelaAcerca.Nome)!
            .SetContentText(_host ? "Jogo online em andamento (você é o host)" : "Jogo online em andamento")!
            .SetSmallIcon(Resource.Drawable.Icon)!
            .SetOngoing(true)!
            .SetContentIntent(abrir)!
            .Build()!;
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q) StartForeground(Id, n, ForegroundService.TypeDataSync);
            else StartForeground(Id, n);
        }
        // (as 6 h do dia ja usadas, ou o app em segundo plano)
        catch (System.Exception ex) { RetroFoot.App.App.Anotar("servico", ex); StopSelf(); return StartCommandResult.NotSticky; }
        if (_trava == null)
        {
            var pm = (PowerManager)GetSystemService(PowerService)!;
            _trava = pm.NewWakeLock(WakeLockFlags.Partial, "retrofoot:online");
            _trava!.Acquire();
        }
        // (sem o jogo, o app recriado pelo Android nao tem o que manter)
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        if (_trava is { IsHeld: true }) _trava.Release();
        _trava = null;
        base.OnDestroy();
    }

    // o Android 15 limita este tipo de servico a 6 h por dia: acabou, ele tem de parar (senao o
    // sistema fecha o app); o jogo continua enquanto o app estiver aberto
    public override void OnTimeout(int startId, ForegroundService fgsType) => StopSelf();

    // o convidado fechou o app (nos recentes): sai mesmo, em vez de parecer conectado
    public override void OnTaskRemoved(Intent? rootIntent)
    {
        AppFechado(this);
        base.OnTaskRemoved(rootIntent);
    }

    internal static void AppFechado(Context ctx)
    {
        if (!_ligado || _host) return;
        _ligado = false;
        ctx.StopService(new Intent(ctx, typeof(ServicoOnline)));
        Process.KillProcess(Process.MyPid());
    }

    static bool _ligado, _host;

    // ligar/desligar (de RetroFoot.App: Online.ManterVivo)
    public static void Manter(Context ctx, bool ligado, bool host)
    {
        _ligado = ligado;
        var i = new Intent(ctx, typeof(ServicoOnline));
        if (!ligado)
        {
            // (um pouco depois: parar o servico antes de ele acabar de comecar fecha o app; e quem
            // passa o host continua na sala, com ele ligado)
            new Handler(Looper.MainLooper!).PostDelayed(() => { if (!_ligado) ctx.StopService(i); }, 3000);
            return;
        }
        _host = host;
        try
        {
            // Android 13+: a notificacao precisa da permissao (sem ela o servico roda, sem aparecer)
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu && MainActivity.Atual is { } a
                && a.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) != Permission.Granted)
                a.RequestPermissions(new[] { global::Android.Manifest.Permission.PostNotifications }, 7);
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O) ctx.StartForegroundService(i);
            else ctx.StartService(i);
        }
        // (com o app em segundo plano o Android pode recusar: o jogo segue sem o servico)
        catch (System.Exception ex) { RetroFoot.App.App.Anotar("servico", ex); }
    }
}
