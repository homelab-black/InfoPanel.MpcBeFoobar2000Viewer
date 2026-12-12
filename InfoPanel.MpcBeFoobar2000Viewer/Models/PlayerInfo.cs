using InfoPanel.MpcBeFoobar2000Viewer.Servcies;
using Serilog;

namespace InfoPanel.MpcBeFoobar2000Viewer.Models
{
    internal class PlayerInfo
    {
        ILogger Logger = Serilog.Log.ForContext<MpcBeFoobar2000ViewerPlugin>();
        protected readonly ILogger PluginLogger;


        internal string PlayerName { get; set; } = string.Empty;
        internal string Host { get; set; } = string.Empty;
        internal int Port { get; set; } = 0;
        internal string ProcessName { get; set; } = string.Empty;
        internal uint PoolingInterval { get; set; } = 3;
        internal int PlaybackState { get; set; } = (int)Models.PlaybackState.Stopped;
        internal bool IsChangedMusic { get; set; } = true;
        internal bool IsUpdatePlaybackState { get; set; } = true;
        internal long Position { get; set; }
        internal int CurrentLyricIndex { get; set; } = -1;
        internal int CurrentCueIndex { get; set; } = -1;
        internal bool IsPlayingCue { get; set; } = false;
        internal int? TrackInCue { get; set; } = null;
        internal long LastGetPositionTime { get; set; } = 0;

        internal PlayerInfo(string playerName, string host, int port, string processName, uint poolingInterval)
        {
            PluginLogger = new DynamicLogLevelFilter(Logger);
            PluginLogger.VerboseWithMethod();

            PlayerName = playerName;
            Host = host;
            Port = port;
            ProcessName = processName;
            PoolingInterval = poolingInterval - 1;  // InfoPanel からのポーリング間隔が1秒のため、待機時間は1秒短くする必要がある
            Logger.Debug("PlayerInfo created: {PlayerName}, {Host}, {Port}, {ProcessName} {PoolingInterval}", playerName, host, port, processName, poolingInterval);
        }
    }
}
