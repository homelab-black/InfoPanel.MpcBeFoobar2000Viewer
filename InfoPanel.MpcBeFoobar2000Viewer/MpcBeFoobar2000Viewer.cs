using InfoPanel.MpcBeFoobar2000Viewer.Models;
using InfoPanel.MpcBeFoobar2000Viewer.Servcies;
using InfoPanel.Plugins;
using InfoPanel.Plugins.Graphics;
using Serilog;
using SkiaSharp;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace InfoPanel.MpcBeFoobar2000Viewer
{
    public class MpcBeFoobar2000ViewerPlugin : BasePlugin, IPluginConfigurable, IPluginImageProvider
    {
        private static readonly ILogger Logger = Serilog.Log.ForContext<MpcBeFoobar2000ViewerPlugin>();
        private static readonly ILogger PluginLogger = new DynamicLogLevelFilter(Logger);

        public MpcBeFoobar2000ViewerPlugin() : base("mpcbe_foobar2000-viewer", "MPC-BE/foobar2000 Viewer", "Provides MPC-BE/foobar2000 and lyrics information")
        {
            PluginLogger.VerboseWithMethod();
        }
        private PluginText Title { get; set; } = new("Title", "-");
        private PluginText Artist { get; set; } = new("Artist", "-");
        private PluginText Album { get; set; } = new("Album", "-");
        private PluginText Audio { get; set; } = new("Audio", "-");
        private PluginText Length { get; set; } = new("Length", "-");
        private PluginText Position { get; set; } = new("Position", "-");
        private PluginSensor PositionProgress { get; set; } = new("PositionProgress", 0, "%");
        private PluginText LyricsOrInfo { get; set; } = new("Lyrics/Information", "-");
        public IReadOnlyList<PluginImageDescriptor> ImageDescriptors { get; } =
        [
            new PluginImageDescriptor("cover-image", "Cover Iamge", 320, 320)
        ];
        private IPluginImageWriter? _coverImage;

        private static string DefaultPicturePath { get; } = "Assets";
        private string _configPngPath = Path.Combine(Path.GetDirectoryName(typeof(MpcBeFoobar2000ViewerPlugin).Assembly.Location)!, DefaultPicturePath);
        private string _configLyricsShowFirst = "Show First";
        private bool IsLyricsShowFirst { get; set; } = true;
        private string _configMpcBeHost = "127.0.0.1";
        private int _configMpcBePort = 13579;
        private uint _poolingIntervalMpcBeSecond = 4;
        private string _configFoobar2000Host = "127.0.0.1";
        private int _configFoobar2000Port = 8880;
        private string _configTargetPlayer = "MPC-BE";
        private uint _poolingIntervalFoobar2000Second = 2;
        private string _logLevel = "Information";

        private bool? IsRemoteHost { get; set; } = null;

        // シーク発生の検出時間
        private long SeekDetectionSeconds { get; set; } = 3;
        private long LastPositionMilliseconds { get; set; } = 0;
        private bool _isDeepCheck = true;
        private bool IsFirstInformation { get; set; } = true;
        private PlayerInfo? PlayerInfo { get; set; } = null;
        private LoadPlayerInfo? LoadPlayerInfo { get; set; } = null;
        private string Information { get; set; } = string.Empty;
        private GsmtcSessionControl? _gsmtcSessionControl;

        private float _updateIntervalMilliseconds = (int)UpdateTimespan.NormalSpan;

        public override TimeSpan UpdateInterval => TimeSpan.FromMilliseconds(_updateIntervalMilliseconds);

        private ulong LastCoverHash = 0;
        private string LastAudioFilePath = "";
        private int LastTrackInCue = -1;

        public override void Initialize()
        {
            PluginLogger.VerboseWithMethod();
        }

        public override void Load(List<IPluginContainer> containers)
        {
            PluginLogger.VerboseWithMethod();
            var container = new PluginContainer("Audio");
            container.Entries.AddRange([Title, Artist, Album, Audio, Length, Position, PositionProgress, LyricsOrInfo]);
            containers.Add(container);
            LyricsOrInfo.Value = Information;
        }

        public override async Task UpdateAsync(CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            if (PlayerInfo == null)
            {
                switch (_configTargetPlayer)
                {
                    case "MPC-BE":
                        PlayerInfo = new PlayerInfo("MPC-BE", _configMpcBeHost, _configMpcBePort, "mpc-be64.exe", _poolingIntervalMpcBeSecond);
                        LoadPlayerInfo = new LoadMpcBeInfo(PlayerInfo);
                        break;
                    case "foobar2000":
                        PlayerInfo = new PlayerInfo("foobar2000", _configFoobar2000Host, _configFoobar2000Port, "foobar2000.exe", _poolingIntervalFoobar2000Second);
                        LoadPlayerInfo = new LoadFoobar2000Info(PlayerInfo);
                        break;
                    default:
                        // GUIでプレイヤーを選択しているのでここには入らない。プレイヤーを追加するならここの見直しが必要
                        return;
                }
                if (_gsmtcSessionControl != null)
                {
                    _gsmtcSessionControl.Dispose();
                    _gsmtcSessionControl = null;
                }
                _gsmtcSessionControl = new GsmtcSessionControl();
            }

            if (_gsmtcSessionControl == null) return;

            if (await IsPlayerRunning(PlayerInfo, cancellationToken))
            {
                if (IsRemoteHost is null) return;
                if (IsRemoteHost == false)
                {
                    if (_gsmtcSessionControl!.CurrentSession == null)
                    {
                        await _gsmtcSessionControl.InitializeAsync(PlayerInfo, cancellationToken);
                    }
                    else
                    {
                        await _gsmtcSessionControl.EvaluateSession(cancellationToken);
                    }
                }

                if (LoadPlayerInfo == null) return;
                if (PlayerInfo.IsChangedMusic || PlayerInfo.IsUpdatePlaybackState)
                {

                    await LoadPlayerInfo.GetPlayerVariables(cancellationToken);

                }
                if (LoadPlayerInfo.AudiofileInfo == null)
                {
                    return;

                }
                if (PlayerInfo.PlaybackState == (int)PlaybackState.Closed)
                {
                    // MPC-BE の曲の切り替え時に一度Closedの状態なる。このタイミングの状態を取得した場合後続の処理が実施できないため
                    return;
                }
                else
                {
                    PlayerInfo.IsUpdatePlaybackState = false;
                    if (LastAudioFilePath != LoadPlayerInfo.AudiofileInfo.FilePath)
                    {
                        PlayerInfo.IsChangedMusic = true;
                        LastAudioFilePath = LoadPlayerInfo.AudiofileInfo.FilePath;
                        PluginLogger.Debug("Filepath was changed. {path}", LastAudioFilePath);
                    }
                    if (LoadPlayerInfo is LoadFoobar2000Info loadFoobar2000Info)
                    {
                        if (LastTrackInCue != loadFoobar2000Info.LastTrackInCue)
                        {
                            PlayerInfo.IsChangedMusic = true;
                            LastTrackInCue = loadFoobar2000Info.LastTrackInCue;
                            PluginLogger.Debug("Track was changed. {track}", LastTrackInCue);
                        }
                    }
                }
                if (LoadPlayerInfo.AudiofileInfo != null && PlayerInfo.IsChangedMusic)
                {
                    PluginLogger.Verbose("The track has changed.");
                    await LoadPlayerInfo.GetCueInfo(cancellationToken);

                    if (string.Equals(Path.GetExtension(LoadPlayerInfo.AudiofileInfo.FilePath), ".cue", StringComparison.OrdinalIgnoreCase) && LoadPlayerInfo is LoadFoobar2000Info loadFoobar2000Info && LoadPlayerInfo.AudiofileInfo.OrderCueTrack.Count > 0)
                    {
                        await LoadPlayerInfo.GetMediaInfo(IsLyricsShowFirst, cancellationToken,
                            LoadPlayerInfo.AudiofileInfo.CueTrack[LoadPlayerInfo.AudiofileInfo.CueTrackPointer[loadFoobar2000Info.LastTrackInCue]]["File"]);
                    }
                    else
                    {
                        await LoadPlayerInfo.GetMediaInfo(IsLyricsShowFirst, cancellationToken);
                    }

                    if (_coverImage is not null)
                    {
                        using SKBitmap? image = await LoadPlayerInfo.GetCoverImage(_configPngPath, cancellationToken);

                        if (image == null)
                        {
                            PluginLogger.Warning("Cannot load image.");
                        }
                        else
                        {
                            using (var canvas = new SKCanvas(_coverImage.Bitmap))
                            {
                                canvas.DrawBitmap(image, 0, 0);
                            }

                            if (LastCoverHash != LoadPlayerInfo.CoverHash)
                            {
                                PluginLogger.Debug("[MpcBeFoobar2000Viewer] Cover hash value has been was changed. ({old}, {new})", LastCoverHash, LoadPlayerInfo.CoverHash);
                                _coverImage.Invalidate();
                                LastCoverHash = LoadPlayerInfo.CoverHash;
                            }
                            else
                            {
                                PluginLogger.Debug("[MpcBeFoobar2000Viewer] Cover hash value has not been was changed.");
                            }
                        }
                    }
                    IsFirstInformation = true;
                    PlayerInfo.IsChangedMusic = false;
                }
                else if (PlayerInfo.PlaybackState == (int)PlaybackState.Playing)
                {
                    _updateIntervalMilliseconds = (int)UpdateTimespan.NormalSpan;
                    long currentTime = Stopwatch.GetTimestamp();
                    long elapsedTime = (long)Stopwatch.GetElapsedTime(PlayerInfo.LastGetPositionTime, currentTime).TotalMilliseconds;
                    if (elapsedTime > PlayerInfo.PoolingInterval * 1000)
                    {
                        // 再生情報を推定ではなく実際の情報を取得するかどうかの判断（シークの検出可能時間の最大値）
                        PlayerInfo.IsUpdatePlaybackState = true;
                    }
                    long estimatePosition = (PlayerInfo.Position + elapsedTime);
                    if (LoadPlayerInfo.AudiofileInfo != null)
                    {
                        if (estimatePosition > LoadPlayerInfo.AudiofileInfo.Length)
                        {
                            estimatePosition = LoadPlayerInfo.AudiofileInfo.Length;
                        }
                        PositionProgress.Value = (float)(estimatePosition) / (float)LoadPlayerInfo.AudiofileInfo.Length * 100;
                        var (min, sec) = Math.DivRem((long)(Math.Round((double)estimatePosition / 1000)), 60);
                        Position.Value = $"{min.ToString().PadLeft(2, '0')}:{sec.ToString().PadLeft(2, '0')}";

                        // シークが発生したかをチェックし、発生していた場合は次回ポーリング時に実際の情報を取得するようにする
                        // 歌詞や Cue ファイルのインデックスを初期化する
                        if (Math.Abs(estimatePosition - LastPositionMilliseconds) > SeekDetectionSeconds * 1000)
                        {
                            PluginLogger.Verbose("A seek operation occurred.");
                            PlayerInfo.IsUpdatePlaybackState = true;
                            PlayerInfo.CurrentLyricIndex = -1;
                            PlayerInfo.CurrentCueIndex = -1;
                            IsFirstInformation = true;
                        }
                        if (LoadPlayerInfo.AudiofileInfo.OrderCueTrack.Count > 0)
                        {
                            if (LoadPlayerInfo.AudiofileInfo.FileExtension != "cue" || LoadPlayerInfo is LoadMpcBeInfo)
                            {
                                var orderCueTrack = LoadPlayerInfo.AudiofileInfo.OrderCueTrack;
                                if (PlayerInfo.CurrentCueIndex == -1)
                                {
                                    PlayerInfo.CurrentCueIndex = orderCueTrack.Count - 1;
                                    while (estimatePosition < orderCueTrack[PlayerInfo.CurrentCueIndex])
                                    {
                                        PlayerInfo.CurrentCueIndex--;
                                        if (PlayerInfo.CurrentCueIndex == 0)
                                        {
                                            break;
                                        }
                                    }
                                }
                                PluginLogger.Debug("Found cue index : {index}", PlayerInfo.CurrentCueIndex);
                                int nextCueIndex = PlayerInfo.CurrentCueIndex == orderCueTrack.Count - 1 ? PlayerInfo.CurrentCueIndex : PlayerInfo.CurrentCueIndex + 1;
                                if (orderCueTrack[nextCueIndex] <= estimatePosition)
                                {
                                    PlayerInfo.CurrentCueIndex = nextCueIndex;
                                }
                                Dictionary<string, string> cueTrackMpcBe = LoadPlayerInfo.AudiofileInfo.CueTrack[LoadPlayerInfo.AudiofileInfo.OrderCueTrack[PlayerInfo.CurrentCueIndex]];
                                LoadPlayerInfo.AudiofileInfo.Title = cueTrackMpcBe["Title"];
                                LoadPlayerInfo.AudiofileInfo.Artist = cueTrackMpcBe["Artist"];
                                LoadPlayerInfo.AudiofileInfo.Album = cueTrackMpcBe["Album"];
                            }
                            else if (LoadPlayerInfo is LoadFoobar2000Info loadFoobar2000Info)
                            {
                                Dictionary<string, string> cueTrackFoobar2000 = LoadPlayerInfo.AudiofileInfo.CueTrack[LoadPlayerInfo.AudiofileInfo.CueTrackPointer[(int)loadFoobar2000Info.LastTrackInCue]];
                                LoadPlayerInfo.AudiofileInfo.Title = cueTrackFoobar2000["Title"];
                                LoadPlayerInfo.AudiofileInfo.Artist = cueTrackFoobar2000["Artist"];
                                LoadPlayerInfo.AudiofileInfo.Album = cueTrackFoobar2000["Album"];
                            }
                        }

                        List<long> orderLyrics = LoadPlayerInfo.AudiofileInfo.OrderLyrics;
                        Dictionary<long, string> lyrics = LoadPlayerInfo.AudiofileInfo.Lyrics;

                        if (orderLyrics.Count > 0)
                        {
                            if (PlayerInfo.CurrentLyricIndex == -1)
                            {
                                PlayerInfo.CurrentLyricIndex = orderLyrics.Count - 1;
                                while (estimatePosition < orderLyrics[PlayerInfo.CurrentLyricIndex])
                                {
                                    PlayerInfo.CurrentLyricIndex--;
                                    if (PlayerInfo.CurrentLyricIndex == 0)
                                    {
                                        break;
                                    }
                                }
                                PluginLogger.Debug("Found lyric index : {index}", PlayerInfo.CurrentLyricIndex);
                            }
                            int nextIndex = PlayerInfo.CurrentLyricIndex == orderLyrics.Count - 1 ? PlayerInfo.CurrentLyricIndex : PlayerInfo.CurrentLyricIndex + 1;
                            if (IsFirstInformation)
                            {
                                LyricsOrInfo.Value = "[ > ] (Playing)";
                                IsFirstInformation = false;
                            }
                            else if (orderLyrics[nextIndex] <= estimatePosition || orderLyrics[nextIndex] - estimatePosition < 100)
                            {
                                PlayerInfo.CurrentLyricIndex = nextIndex;
                            }

                            LyricsOrInfo.Value = lyrics[orderLyrics[PlayerInfo.CurrentLyricIndex]];
                            int nextUpdateMillisecond = PlayerInfo.CurrentLyricIndex == orderLyrics.Count - 1 ?
                                (int)UpdateTimespan.NormalSpan :
                                (int)(orderLyrics[PlayerInfo.CurrentLyricIndex + 1] - estimatePosition - 100 < 0 ? 10 : orderLyrics[PlayerInfo.CurrentLyricIndex + 1] - estimatePosition - 100);
                            nextUpdateMillisecond = PlayerInfo.IsUpdatePlaybackState ? 100 : nextUpdateMillisecond;
                            _updateIntervalMilliseconds = (int)UpdateTimespan.NormalSpan < nextUpdateMillisecond ? (int)UpdateTimespan.NormalSpan : nextUpdateMillisecond;
                        }
                        else
                        {
                            LyricsOrInfo.Value = "[ > ] (Playing)";
                        }
                    }
                    LastPositionMilliseconds = estimatePosition;
                    await UpdateValue(cancellationToken);
                }
                else if (PlayerInfo.PlaybackState == (int)PlaybackState.Stopped || PlayerInfo.PlaybackState == (int)PlaybackState.Paused)
                {
                    LyricsOrInfo.Value = PlayerInfo.PlaybackState == (int)PlaybackState.Stopped ? "[   ] (Stopped)" : "[ l l ] (Paused)";

                    if (IsRemoteHost == true)
                    {
                        PlayerInfo.IsUpdatePlaybackState = true;
                        await Task.Delay(TimeSpan.FromSeconds(PlayerInfo.PoolingInterval), cancellationToken);
                    }
                }
            }
            else
            {
                PlayerInfo!.IsChangedMusic = true;
                Information = "The target player does not exist.";
                LyricsOrInfo.Value = Information;
                _isDeepCheck = true;
                LastAudioFilePath = string.Empty;
                LastTrackInCue = -1;
            }
        }
        private async Task UpdateValue(CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            if (LoadPlayerInfo?.AudiofileInfo == null)
            {
                return;
            }

            // 値が同じ場合はプラグインのローダのほうで差分なしで通知されないため、こちら側での差分有無チェックは実施しない
            AudiofileInfo audiofileInfo = LoadPlayerInfo.AudiofileInfo;
            Title.Value = audiofileInfo.Title;
            Artist.Value = audiofileInfo.Artist;
            Album.Value = audiofileInfo.Album;
            var bitPerSample = audiofileInfo.BitPerSample == null ? string.Empty : (audiofileInfo.BitPerSample).ToString() + "bit, ";
            var sampleRate = audiofileInfo.SampleRate != null ? ((double)audiofileInfo.SampleRate / 1000).ToString("F1") : null;
            var audio = $"{audiofileInfo.FileExtension.ToUpper()}, {sampleRate}khz, {bitPerSample}{audiofileInfo.Bitrate}kbps";
            Audio.Value = audio;
            var (min, sec) = Math.DivRem((long)(Math.Round((double)audiofileInfo.Length / 1000)), 60);
            Length.Value = $"{min.ToString().PadLeft(2, '0')}:{sec.ToString().PadLeft(2, '0')}";
        }

        public override void Update()
        {
            PluginLogger.VerboseWithMethod();
            throw new NotImplementedException();
        }

        public override void Close()
        {
            PluginLogger.VerboseWithMethod();
            if (_gsmtcSessionControl != null)
            {
                _gsmtcSessionControl.Dispose();
                _gsmtcSessionControl = null;
            }
            Information = "Unload MPC-BE/foobar2000 Viewer Plugin.";
            LyricsOrInfo.Value = Information;
        }

        public IReadOnlyList<PluginConfigProperty> ConfigProperties =>
        [
        new PluginConfigProperty
        {
            Key = "ConfigPicturePath",
            DisplayName = "Picture Path",
            Description = @"The path to the default images. (default: C:\ProgramData\InfoPanel\plugins\InfoPanel.MpcBeViewer\Assets)",
            Type = PluginConfigType.String,
            Value = _configPngPath
        },
        new PluginConfigProperty
        {
            Key = "TargetPlayer",
            DisplayName = "Selected Player",
            Type = PluginConfigType.Choice,
            Value = _configTargetPlayer,
            Options = ["MPC-BE", "foobar2000"]
        },
        new PluginConfigProperty
        {
            Key = "LyricsShowFirst",
            DisplayName = "Lyrics On Overlap",
            Description = "When synchronized lyrics overlap, choose whether to prioritize the initial entry or the trailing one.",
            Type = PluginConfigType.Choice,
            Value = _configLyricsShowFirst,
            Options = ["Show First", "Show Last"]
        },
        new PluginConfigProperty
        {
            Key = "MpcBeHost",
            DisplayName = "MPC-BE IP/Hostname",
            Description = "The IP address or hostname of the machine running MPC-BE (default: 127.0.0.1)",
            Type = PluginConfigType.String,
            Value = _configMpcBeHost
        },
        new PluginConfigProperty
        {
            Key = "MpcBeHostPort",
            DisplayName = "MPC-BE Host Port",
            Description = "The port number of the MPC-BE host (default: 13579)",
            Type = PluginConfigType.Integer,
            MinValue = 1,
            MaxValue = 65535,
            Step = 1,
            Value = _configMpcBePort
        },
        new PluginConfigProperty
        {
            Key = "MpcBePoolingInterval",
            DisplayName = "MPC-BE Pooling Interval",
            Description = "Specify the interval (in seconds) for checking playback status, including detecting changes in the playback position.\n* Intervals of 3 seconds or less are not recommended because MPC-BE does not support HTTP keep-alive.",
            Type = PluginConfigType.Integer,
            MinValue = 2,
            MaxValue = 10,
            Step = 1,
            Value = _poolingIntervalMpcBeSecond
        },
        new PluginConfigProperty
        {
            Key = "Foobar2000Host",
            DisplayName = "foobar2000 IP/Hostname",
            Description = "The IP address or hostname of the machine running foobar2000 (default: 127.0.0.1)",
            Type = PluginConfigType.String,
            Value = _configFoobar2000Host
        },
        new PluginConfigProperty
        {
            Key = "Foobar2000HostPort",
            DisplayName = "foobar2000 Host Port",
            Description = "The port number of the foobar2000 host (default: 8880)",
            Type = PluginConfigType.Integer,
            MinValue = 1,
            MaxValue = 65535,
            Step = 1,
            Value = _configFoobar2000Port
        },
        new PluginConfigProperty
        {
            Key = "Foobar2000PoolingInterval",
            DisplayName = "Foobar2000 Pooling Interval",
            Description = "Specify the interval (in seconds) for checking the playback status (i.e., the interval for detecting changes in the playback position).",
            Type = PluginConfigType.Integer,
            MinValue = 1,
            MaxValue = 10,
            Step = 1,
            Value = _poolingIntervalFoobar2000Second
        },
        new PluginConfigProperty
        {
            Key = "LogLevel",
            DisplayName = "Logging Level",
            Description = "Change the log output level.",
            Type = PluginConfigType.Choice,
            Value = _logLevel,
            Options = ["Fatal", "Error", "Warning", "Information", "Debug", "Verbose"]
        }

        ];

        public void ApplyConfig(string key, object? value)
        {
            PluginLogger.VerboseWithMethod();
            switch (key)
            {
                case "ConfigPngPath":
                    _configPngPath = value as string ?? _configPngPath;
                    break;
                case "TargetPlayer":
                    _configTargetPlayer = value as string ?? _configTargetPlayer;
                    break;
                case "LyricsShowFirst":
                    _configLyricsShowFirst = value as string ?? _configLyricsShowFirst;
                    IsLyricsShowFirst = _configLyricsShowFirst == "Show First" ? true : false;
                    break;
                case "MpcBeHost":
                    _configMpcBeHost = value as string ?? _configMpcBeHost;
                    break;
                case "MpcBeHostPort":
                    _configMpcBePort = Convert.ToInt32(value);
                    break;
                case "MpcBePoolingInterval":
                    _poolingIntervalMpcBeSecond = Convert.ToUInt32(value);
                    break;
                case "Foobar2000Host":
                    _configFoobar2000Host = value as string ?? _configFoobar2000Host;
                    break;
                case "Foobar2000HostPort":
                    _configFoobar2000Port = Convert.ToInt32(value);
                    break;
                case "Foobar2000PoolingInterval":
                    _poolingIntervalFoobar2000Second = Convert.ToUInt32(value);
                    break;
                case "LogLevel":
                    _logLevel = value as string ?? _logLevel;
                    DynamicLogLevelFilter.GlobalPluginLevel = LogLevel.GetLogLogEventLevel(_logLevel);
                    break;
            }

            PlayerInfo = null;
            if (LoadPlayerInfo != null)
            {
                LoadPlayerInfo.Dispose();
                LoadPlayerInfo = null;
            }
            _isDeepCheck = true;
            IsRemoteHost = null;
            _updateIntervalMilliseconds = (int)UpdateTimespan.NormalSpan;
        }

        private async Task<bool> IsPlayerRunning(PlayerInfo playerInfo, CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            if (IsRemoteHost is null)
            {
                IsRemoteHost = TcpPortHelper.IsRemote(playerInfo.Host);
            }
            try
            {
                int pid = -1;
                if (IsRemoteHost == false)
                {
                    pid = TcpPortHelper.GetListeningProcessId(playerInfo.Port);
                    if (pid < 0)
                    {
                        PluginLogger.Warning("[MpcBeFoobar2000Viewer] {PlayerName} is not reachable.(No Listening Port)", playerInfo.PlayerName);
                        _isDeepCheck = true;
                        _updateIntervalMilliseconds = (int)UpdateTimespan.ErrorSpan;
                        Information = $"{playerInfo.PlayerName} is not reachable.(No Listening Port)";
                        LyricsOrInfo.Value = Information;
                        return false;
                    }
                }
                else
                {
                    IPAddress? address = await TcpPortHelper.CheckTcpPortAsync(playerInfo.Host, playerInfo.Port, cancellationToken);
                    if (address is not null)
                    {
                        playerInfo.Host = address.ToString();
                        PluginLogger.Debug("{PlayerName} is running. ({Host}:{Port})", playerInfo.PlayerName, playerInfo.Host, playerInfo.Port);
                        Information = $"{playerInfo.PlayerName} is running. ({playerInfo.Host}:{playerInfo.Port})";
                    }
                    else
                    {
                        PluginLogger.Warning("{PlayerName} is not reachable. ({Host}:{Port})", playerInfo.PlayerName, playerInfo.Host, playerInfo.Port);
                        Information = $"{playerInfo.PlayerName} is not reachable. ({playerInfo.Host}:{playerInfo.Port})";
                        return false;
                    }
                }
                if (_isDeepCheck)
                {
                    if (IsRemoteHost == false)
                    {
                        using var process = Process.GetProcessById(pid);
                        if (process.ProcessName.ToLower() != Path.GetFileNameWithoutExtension(playerInfo.ProcessName).ToLower())
                        {
                            PluginLogger.Warning("[MpcBeFoobar2000Viewer] {PlayerName} is not running. ({Host}:{Port})", playerInfo.PlayerName, playerInfo.Host, playerInfo.Port);
                            _isDeepCheck = true;
                            _updateIntervalMilliseconds = (int)UpdateTimespan.ErrorSpan;
                            Information = $"{playerInfo.PlayerName} is not running. ({playerInfo.Host}:{playerInfo.Port})";
                            LyricsOrInfo.Value = Information;
                            return false;
                        }
                    }

                    using var client = new TcpClient();
                    var result = client.BeginConnect(playerInfo.Host, playerInfo.Port, null, null);
                    var success = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(500));
                    if (!success)
                    {
                        PluginLogger.Warning("[MpcBeFoobar2000Viewer] {PlayerName} is not running or not reachable. ({Host}:{Port})", playerInfo.PlayerName, playerInfo.Host, playerInfo.Port);
                        _isDeepCheck = true;
                        _updateIntervalMilliseconds = (int)UpdateTimespan.ErrorSpan;
                        Information = $"{playerInfo.PlayerName} is not running or not reachable. ({playerInfo.Host}:{playerInfo.Port})";
                        LyricsOrInfo.Value = Information;
                        return false;
                    }
                    client.EndConnect(result);
                    if (IsRemoteHost == false)
                    {
                        PluginLogger.Debug("[MpcBeFoobar2000Viewer] Deep check : OK {PlayerName} process name for PID: {pid}", playerInfo.PlayerName, pid);
                    }
                    else
                    {
                        PluginLogger.Debug("[MpcBeFoobar2000Viewer] Deep check : OK {PlayerName} : {RemoteIP}:{port}", playerInfo.PlayerName, playerInfo.Host, playerInfo.Port);
                    }

                    _updateIntervalMilliseconds = (int)UpdateTimespan.NormalSpan;
                    _isDeepCheck = false;
                    Information = $"{playerInfo.PlayerName} is running.";
                    LyricsOrInfo.Value = Information;
                }
                return true;
            }
            catch (Exception ex)
            {
                PluginLogger.Warning(ex, "[MpcBeFoobar2000Viewer] Error checking if {PlayerName} is running", playerInfo.PlayerName);
                Information = $"Error occurred while checking {playerInfo.PlayerName} status";
                LyricsOrInfo.Value = Information;
                _isDeepCheck = true;
                return false;
            }
        }
        public void OnImageBuffersReady(IReadOnlyDictionary<string, IPluginImageWriter> writers)
        {
            PluginLogger.VerboseWithMethod();
            _coverImage = writers["cover-image"];
        }
        ~MpcBeFoobar2000ViewerPlugin()
        {
            if (LoadPlayerInfo != null)
            {
                LoadPlayerInfo.Dispose();
                LoadPlayerInfo = null;
            }
        }
    }
}
