namespace Apap.Windows;

// 官网云游戏的会话阶段。取值来自注入脚本 __apapCloudState，名字与 CloudState.js 一一对应。
public enum CloudPhase
{
    Unknown,
    Outside,
    Lobby,
    Loading,
    Resume,
    Start,
    Login,
    Queue,
    Error,
    Ended,
    Play,
}

public sealed record CloudSurface(double Stamp, double X, double Y, double Width, double Height, int VideoWidth, int VideoHeight)
{
    public long? TotalVideoFrames { get; init; }
    public long? DroppedVideoFrames { get; init; }
    public bool NativeVideo { get; init; }

    public bool Matches(CloudSurface other) =>
        Stamp == other.Stamp && VideoWidth == other.VideoWidth && VideoHeight == other.VideoHeight &&
        Math.Abs(X - other.X) < 0.5 && Math.Abs(Y - other.Y) < 0.5 &&
        Math.Abs(Width - other.Width) < 0.5 && Math.Abs(Height - other.Height) < 0.5;
}

public static class CloudBrowser
{
    public const string LobbyUrl = "https://azurpromilia.manjuu.com/cloudgame";
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(8);

    public static CloudPhase Parse(string? phase) => phase switch
    {
        "outside" => CloudPhase.Outside,
        "lobby" => CloudPhase.Lobby,
        "loading" => CloudPhase.Loading,
        "resume" => CloudPhase.Resume,
        "start" => CloudPhase.Start,
        "login" => CloudPhase.Login,
        "queue" => CloudPhase.Queue,
        "error" => CloudPhase.Error,
        "ended" => CloudPhase.Ended,
        "play" => CloudPhase.Play,
        _ => CloudPhase.Unknown,
    };

    // 阶段对应的文案键。中文只在 web/src/*zh*.json 里写，C# 侧只用键。
    public static string Key(CloudPhase phase) => phase switch
    {
        CloudPhase.Login => "cloud.phase.login",
        CloudPhase.Queue => "cloud.phase.queue",
        CloudPhase.Error => "cloud.phase.error",
        CloudPhase.Ended => "cloud.phase.ended",
        CloudPhase.Play => "cloud.phase.play",
        CloudPhase.Lobby or CloudPhase.Loading or CloudPhase.Resume or CloudPhase.Start => "cloud.phase.lobby",
        CloudPhase.Outside => "cloud.phase.outside",
        _ => "cloud.phase.unknown",
    };
}
