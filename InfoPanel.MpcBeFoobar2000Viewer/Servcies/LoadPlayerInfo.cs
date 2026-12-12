using Hnx8.ReadJEnc;
using InfoPanel.MpcBeFoobar2000Viewer.Models;
using Serilog;
using Serilog.Events;
using SkiaSharp;
using System.IO.Hashing;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using TagLib;

namespace InfoPanel.MpcBeFoobar2000Viewer.Servcies
{
    /// <summary>
    /// 音楽プレイヤーから再生情報を取得するための基底クラス。
    /// プレイヤー固有の処理は派生クラスで実装し、
    /// メディア情報・Cue・歌詞・ジャケット等の共通処理はここで行う。
    /// </summary>
    internal abstract partial class LoadPlayerInfo : IDisposable
    {
        private static readonly ILogger Logger = Serilog.Log.ForContext<MpcBeFoobar2000ViewerPlugin>();
        protected static readonly ILogger PluginLogger = new DynamicLogLevelFilter(Logger);

        protected readonly HttpClient _httpClient;
        protected PlayerInfo PlayerInfo { get; set; }
        internal protected AudiofileInfo? AudiofileInfo { get; set; }
        protected int TimeoutSeconds { get; set; } = 2;
        internal IPicture[] Pictures { get; set; } = Array.Empty<IPicture>();
        internal ulong CoverHash { get; set; }

        private int TargetPx { get; } = 320;

        // 事前コンパイル正規表現 (歌詞、Cueの解析は行数を考慮して事前にコンパイルして処理効率を向上させる)
        [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:[.:](\d{1,3}))?\]")]
        private static partial Regex GetTimeTagRegex();

        [GeneratedRegex(@"\s*TRACK\s+\d+\s+AUDIO\s*$")]
        private static partial Regex TrackPattern();

        private CancellationTokenSource? _lyricsCts;

        internal protected LoadPlayerInfo(PlayerInfo playerInfo)
        {
            PluginLogger.VerboseWithMethod();
            // HTTP 接続の管理
            var handle = new SocketsHttpHandler
            {
                // 接続を最大3分再利利用する
                PooledConnectionLifetime = TimeSpan.FromMinutes(3)
            };

            _httpClient = new HttpClient(handle)
            {
                // HTTPのリクエストタイムアウト時間 (LAN環境を想定しているため短めに設定)
                Timeout = TimeSpan.FromSeconds(TimeoutSeconds)
            };

            PlayerInfo = playerInfo;
        }

        private List<(string key, string suffix)> _listConditions = new List<(string key, string suffix)>
                {
                    ("cover", ".jpg"),
                    ("cover", ".jpeg"),
                    ("cover", ".png"),
                    ("folder", ".jpg"),
                    ("folder", ".jpeg"),
                    ("folder", ".png"),
                    ("front", ".jpg"),
                    ("front", ".jpeg"),
                    ("front", ".png")
                };

        /// <summary>
        /// プレイヤーから現在再生中の情報を取得する。
        /// プレイヤーごとに実装する。
        /// </summary>
        internal abstract Task GetPlayerVariables(CancellationToken cancellationToken);

        internal protected async Task GetPlayerPlaybackInfo(CancellationToken cancellationToken)
        {
            PlayerInfo.IsUpdatePlaybackState = false;
        }
        /// <summary>
        /// 音楽ファイルからタグ情報を取得する。
        /// </summary>
        internal protected async Task GetMediaInfo(bool isLyricsShowFirst, CancellationToken cancellationToken, string? targetFilename = null)
        {
            PluginLogger.VerboseWithMethod();
            string filepath = AudiofileInfo!.FilePath;
            try
            {
                string targetFilePath = string.Empty;
                if (targetFilename == null)
                {
                    targetFilePath = AudiofileInfo!.FilePath;
                }
                else
                {
                    targetFilePath = Path.Combine(Path.GetDirectoryName(AudiofileInfo.FilePath)!, targetFilename);
                    // リモートの再生情報を取得していて、再生対象がリモートのローカルのファイルの場合ファイルパスはローカルに存在しないため以降の処理でエラーになる
                    if (!System.IO.File.Exists(targetFilePath))
                    {
                        AudiofileInfo.Title = "Cannot access file";
                        AudiofileInfo.Artist = "Cannot access file";
                        AudiofileInfo.Album = "Cannot access file";
                        AudiofileInfo.SampleRate = null;
                        AudiofileInfo.Bitrate = null;
                        AudiofileInfo.BitPerSample = null;
                        AudiofileInfo.FileExtension = string.Empty;
                        AudiofileInfo.OrderLyrics = [];
                        AudiofileInfo.Lyrics = [];
                        AudiofileInfo.OrderCueTrack.Clear();
                        AudiofileInfo.CueTrack.Clear();
                        AudiofileInfo.CueTrackPointer.Clear();
                        PlayerInfo.CurrentLyricIndex = -1;
                        PlayerInfo.CurrentCueIndex = -1;
                        Pictures = Array.Empty<IPicture>();
                        return;
                    }
                }
                using TagLib.File fileTag = TagLib.File.Create(targetFilePath);
                AudiofileInfo.SampleRate = fileTag.Properties.AudioSampleRate > 0 ? fileTag.Properties.AudioSampleRate : null;
                AudiofileInfo.Bitrate = fileTag.Properties.AudioBitrate > 0 ? fileTag.Properties.AudioBitrate : null;
                AudiofileInfo.BitPerSample = fileTag.Properties.BitsPerSample > 0 ? fileTag.Properties.BitsPerSample : null;
                AudiofileInfo.FileExtension = Path.GetExtension(AudiofileInfo.FilePath).ToLower().Substring(1);
                Pictures = fileTag.Tag.Pictures;
                AudiofileInfo.OrderLyrics = [];
                AudiofileInfo.Lyrics = [];
                PlayerInfo.CurrentLyricIndex = -1;
                PlayerInfo.CurrentCueIndex = -1;
                string? lyrics = fileTag.Tag.Lyrics;
                StartLyricsSearch(targetFilePath, lyrics, isLyricsShowFirst, cancellationToken);

                if (AudiofileInfo.OrderCueTrack.Count == 0)
                {
                    AudiofileInfo.Title = fileTag.Tag.Title ?? "Unknown Title";
                    AudiofileInfo.Artist = fileTag.Tag.FirstPerformer ?? "Unknown Artist";
                    AudiofileInfo.Album = fileTag.Tag.Album ?? "Unknown Album";
                    PluginLogger.Debug("Media info retrieved: Title={Title}, Artist={Artist}, Album={Album}, SampleRate={SampleRate}, Bitrate={Bitrate}, BitPerSample={BitPerSample}, FileExtension={FileExtension}",
                        AudiofileInfo.Title, AudiofileInfo.Artist, AudiofileInfo.Album, AudiofileInfo.SampleRate, AudiofileInfo.Bitrate, AudiofileInfo.BitPerSample, AudiofileInfo.FileExtension);
                }
            }
            catch (OperationCanceledException)
            {
                PluginLogger.Information("Cancel Operation.");
            }
            catch (Exception ex)
            {
                PluginLogger.Warning("Error occurred while getting media info. {ex}", ex);
                if (AudiofileInfo != null)
                {
                    AudiofileInfo.Title = "Not Supported Format";
                    AudiofileInfo.Artist = "Not Supported Format";
                    AudiofileInfo.Album = "Not Supported Format";
                    AudiofileInfo.SampleRate = null;
                    AudiofileInfo.Bitrate = null;
                    AudiofileInfo.BitPerSample = null;
                    AudiofileInfo.FileExtension = string.Empty;
                    AudiofileInfo.OrderLyrics = [];
                    AudiofileInfo.Lyrics = [];
                    AudiofileInfo.OrderCueTrack.Clear();
                    AudiofileInfo.CueTrack.Clear();
                    AudiofileInfo.CueTrackPointer.Clear();
                }
                PlayerInfo.CurrentLyricIndex = -1;
                PlayerInfo.CurrentCueIndex = -1;
                Pictures = Array.Empty<IPicture>();
            }
        }

        /// <summary>
        /// Cue ファイルから情報を取得する。
        /// </summary>
        internal protected async Task GetCueInfo(CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            if (AudiofileInfo == null)
            {
                return;
            }
            else
            {
                AudiofileInfo.OrderCueTrack.Clear();
                AudiofileInfo.CueTrack.Clear();
                AudiofileInfo.CueTrackPointer.Clear();
            }
            string cuePath = Path.Combine(Path.GetDirectoryName(AudiofileInfo.FilePath)!, Path.GetFileNameWithoutExtension(AudiofileInfo.FilePath) + ".cue");
            if (Path.Exists(cuePath))
            {
                PluginLogger.Debug($"[LoadPlayerInfo] Found cue file.");
            }
            else
            {
                return;
            }
            string cueInfo = await GetTextData(cuePath, cancellationToken);
            using (StringReader reader = new(cueInfo))
            {
                string? line;
                bool isTrackInfo = false;
                int trackIndex = 0;
                string albumArtist = string.Empty;
                string albumTitle = string.Empty;
                string trackArtist = string.Empty;
                string trackTitle = string.Empty;
                string albumFilename = string.Empty;
                string trackFilename = string.Empty;
                long trackStartTime = 0;

                while ((line = reader.ReadLine()) != null)
                {
                    if (!isTrackInfo)
                    {
                        if (line.IndexOf("PERFORMER ", StringComparison.OrdinalIgnoreCase) != -1)
                        {
                            albumArtist = line.Substring(line.IndexOf('"')).Trim('"');
                        }
                        else if (line.IndexOf("TITLE ", StringComparison.OrdinalIgnoreCase) != -1)
                        {
                            albumTitle = line.Substring(line.IndexOf('"')).Trim('"');
                        }
                        else if (line.IndexOf("FILE ", StringComparison.OrdinalIgnoreCase) != -1)
                        {
                            albumFilename = line[(line.IndexOf('"') + 1)..line.LastIndexOf('"')];
                        }
                        else if (TrackPattern().IsMatch(line))
                        {
                            isTrackInfo = true;
                        }
                    }
                    else
                    {
                        if (line.IndexOf("PERFORMER ", StringComparison.OrdinalIgnoreCase) != -1)
                        {
                            trackArtist = line.Substring(line.IndexOf('"')).Trim('"');
                        }
                        else if (line.IndexOf("TITLE ", StringComparison.OrdinalIgnoreCase) != -1)
                        {
                            trackTitle = line.Substring(line.IndexOf('"')).Trim('"');
                        }
                        else if (line.IndexOf("FILE ", StringComparison.OrdinalIgnoreCase) != -1) 
                        {
                            trackFilename = line[(line.IndexOf('"') + 1)..line.LastIndexOf('"')];
                        }
                        else if (line.IndexOf("INDEX 01 ", StringComparison.OrdinalIgnoreCase) != -1)
                        {
                            string[] times = line.Substring(line.LastIndexOf(" ") + 1).Split(":");
                            trackStartTime = (int.Parse(times[0]) * 60 + int.Parse(times[1])) * 1000 + int.Parse(times[2]) * 1000 / 75;
                            Dictionary<string, string> cueTrackInfo = new();
                            AddTrackInfo(ref cueTrackInfo, "Title", ref trackTitle, string.Empty);
                            AddTrackInfo(ref cueTrackInfo, "Artist", ref trackArtist, albumArtist);
                            cueTrackInfo.Add("Album", albumTitle != string.Empty ? albumTitle : "Unknown Album");
                            AddTrackInfo(ref cueTrackInfo, "File", ref trackFilename, albumFilename);
                            AudiofileInfo.CueTrack.Add(trackStartTime, cueTrackInfo);
                            AudiofileInfo.OrderCueTrack.Add(trackStartTime);
                            AudiofileInfo.CueTrackPointer.Add(trackIndex, trackStartTime);
                        }
                        else if (TrackPattern().IsMatch(line))
                        {
                            trackIndex++;
                        }
                    }
                }
                AudiofileInfo.OrderCueTrack.Sort();
                if (DynamicLogLevelFilter.GlobalPluginLevel == LogEventLevel.Verbose)
                {
                    int trackNo = 0;
                    foreach (int time in AudiofileInfo.OrderCueTrack)
                    {
                        Dictionary<string, string> trackInfo = AudiofileInfo.CueTrack[time];
                        PluginLogger.Verbose("TrackNo: {no}", trackNo + 1);
                        foreach (KeyValuePair<string, string> kvp in trackInfo)
                        {
                            PluginLogger.Verbose("  {key} : {val}", kvp.Key, kvp.Value);
                        }
                        trackNo++;
                    }
                }
            }
        }

        private void AddTrackInfo(ref Dictionary<string, string> cueTrackInfo, string itemName, ref string trackInfo, string albumInfo)
        {
            PluginLogger.VerboseWithMethod();
            if (trackInfo != string.Empty)
            {
                cueTrackInfo.Add(itemName, trackInfo);
                trackInfo = string.Empty;
            }
            else if (albumInfo != string.Empty)
            {
                cueTrackInfo.Add(itemName, albumInfo);
            }
            else
            {
                cueTrackInfo.Add(itemName, $"Unknown {itemName}");
            }
        }
        /// <summary>
        /// 歌詞情報を取得する。
        /// </summary>
        // 曲の切り替わり検知時に呼び出す
        private void StartLyricsSearch(string targetFilePath, string? lyrics, bool isLyricsShowFirst, CancellationToken parentToken)
        {
            // 前の曲の待機タスクがあればキャンセルして破棄
            _lyricsCts?.Cancel();
            _lyricsCts?.Dispose();

            // 親のトークンと連動した新しいトークンを作成
            _lyricsCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            CancellationToken token = _lyricsCts.Token;

            // await せずにバックグラウンドへ投げる（呼び出し元は0ミリ秒で次の処理へ進む）
            _ = Task.Run(async () =>
            {
                try
                {
                    await GetLyricsInfo(targetFilePath, lyrics, isLyricsShowFirst, token);
                }
                catch (OperationCanceledException)
                {
                    // 曲変更や終了による正常なキャンセル
                }
                catch (Exception ex)
                {
                    PluginLogger.Error(ex, "[GetLyricsInfo] Background lyrics search failed.");
                }
            }, token);
        }
        // 歌詞の情報を取得する
        internal protected async Task GetLyricsInfo(string targetAudioFilePath, string? lyrics, bool isLyricsShowFirst, CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            if (AudiofileInfo == null)
            {
                return;
            }
            if (lyrics == null)
            {
                string baseDir = Path.GetDirectoryName(AudiofileInfo.FilePath)!;
                string lrcFileName = Path.GetFileNameWithoutExtension(AudiofileInfo.FilePath) + ".lrc";

                // 探索対象の2パスを配列化
                string[] candidatePaths =[Path.Combine(baseDir, lrcFileName), Path.Combine(baseDir, "Lyrics", lrcFileName)];

                string lyricsPath = string.Empty;

                // 最大15秒間（1秒間隔で5回）ファイルの出現と書き込み完了を待機
                const int maxRetries = 5;
                const int retryIntervalMs = 1000;

                for (int i = 0; i < maxRetries; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    foreach (string candidate in candidatePaths)
                    {
                        if (IsFileReadyToRead(candidate))
                        {
                            lyricsPath = candidate;
                            break;
                        }
                    }

                    if (lyricsPath != string.Empty)
                    {
                        break;
                    }

                    // 最後の試行でなければ待機（曲変更によるキャンセル時はここで即座に中断される）
                    if (i < maxRetries - 1)
                    {
                        await Task.Delay(retryIntervalMs, cancellationToken);
                    }
                }

                if (lyricsPath == string.Empty)
                {
                    return;
                }

                lyrics = await GetTextData(lyricsPath, cancellationToken);
            }

            PluginLogger.Debug("[LoadPlayerInfo] Found lyrics.");
            PluginLogger.Verbose("Lyrics start");
            PluginLogger.Verbose("{lyrics}", lyrics);
            PluginLogger.Verbose("Lyrics finish");

            Dictionary<long, string> tempLyrics = new Dictionary<long, string>();
            List<long> tempOrderLyrics = [];
            using (StringReader reader = new(lyrics))
            {
                string? line;

                // 歌詞のタイムスタンプの最小時刻を仮設定する(仮置きで3秒としておく)
                int minMilliseconds = 3000;
                bool isAddMinDummyLyric = true;

                while ((line = reader.ReadLine()) != null)
                {
                    //PluginLogger.Debug($"[LoadPlayerInfo] {line}");
                    // 全タイムスンスを取得
                    var matches = GetTimeTagRegex().Matches(line);
                    if (matches.Count == 0)
                    {
                        PluginLogger.Warning($"[LoadPlayerInfo] Cannot parse lyrics. {line}");
                        continue;
                    }

                    // 歌詞は「タイムスンスの最後尾の ] の後」を取り出す
                    var last = matches[matches.Count - 1];
                    string lyric = line.Substring(last.Index + last.Length).Trim();
                    lyric = lyric == string.Empty ? " " : lyric;

                    // 各タイムスンスごとに時刻を計算して格納
                    foreach (Match m in matches)
                    {
                        int minutes = int.Parse(m.Groups[1].Value);
                        int seconds = int.Parse(m.Groups[2].Value);
                        // ミリ秒が存在する場合のみパースする
                        int milliseconds = 0;
                        if (m.Groups[3].Success)
                        {
                            milliseconds = int.Parse(m.Groups[3].Value.PadRight(3, '0'));
                        }

                        int totalMilliseconds = (minutes * 60 + seconds) * 1000 + milliseconds;
                        if (isAddMinDummyLyric)
                        {
                            isAddMinDummyLyric = totalMilliseconds <= minMilliseconds ? false : true;
                        }

                        if (tempOrderLyrics.Contains(totalMilliseconds))
                        {
                            if (!isLyricsShowFirst)
                            {
                                tempLyrics[totalMilliseconds] = lyric;
                            }
                        }
                        else
                        {
                            tempOrderLyrics.Add(totalMilliseconds);
                            tempLyrics.Add(totalMilliseconds, lyric);
                        }
                    }
                }
                if (tempOrderLyrics.Count > 0 && isAddMinDummyLyric)
                {
                    // 前奏が長い場合(3秒以上)に歌詞が早めに出ないようダミーの歌詞を追加する
                    int dummyMilliSeconds = 500;
                    tempOrderLyrics.Add(dummyMilliSeconds);
                    tempLyrics.Add(dummyMilliSeconds, "♪");
                }

            }
            // タイムスタンプでソートすることで再生位置と歌詞のマッピングの誤検知を防ぐ
            tempOrderLyrics.Sort();

            if (AudiofileInfo != null && AudiofileInfo.FilePath == targetAudioFilePath && !cancellationToken.IsCancellationRequested)
            {
                // 必ず先に辞書（Lyrics）を差し替え、その後にリスト（OrderLyrics）を差し替える
                AudiofileInfo.Lyrics = tempLyrics;
                AudiofileInfo.OrderLyrics = tempOrderLyrics;
            }
        }

        // NAS上のファイルが存在し、かつ書き込みロックが解除され0バイトでないことを確認する
        private static bool IsFileReadyToRead(string filePath)
        {
            if (!Path.Exists(filePath))
            {
                return false;
            }

            try
            {
                // FileShare.Read で開くことで、他プロセス（OpenLyrics）が書き込み中の場合は IOException を発生させる
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    return fs.Length > 0;
                }
            }
            catch (IOException)
            {
                // 書き込みロック中・共有違反
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // アクセス権の一時的な競合
                return false;
            }
        }


        private async Task<string> GetTextData(string filePath, CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            try
            {
                byte[] bytes = await System.IO.File.ReadAllBytesAsync(filePath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                CharCode charCode = ReadJEnc.JP.GetEncoding(bytes, bytes.Length, out string lyrics);
                return lyrics ?? string.Empty;
            }
            catch (OperationCanceledException) {
                return string.Empty;
            }
            catch (Exception ex) {
                PluginLogger.Warning("File read error: {ex}", ex ); 
                return string.Empty; 
            }
        }

        /// <summary>
        /// フロントジャケットの画像を取得する。
        /// </summary>
        internal protected async Task<SKBitmap?> GetCoverImage(string defaultPicturePath, CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            if (AudiofileInfo == null)
            {
                return null;
            }

            byte[]? picture = null;

            // フロントジャケットを対象ファイルから取得する
            if (Pictures.Length > 0)
            {
                int index = -1;
                for (int i = 0; i < Pictures.Length; i++)
                {
                    if (Pictures[i].Type == PictureType.FrontCover)
                    {
                        index = i;
                        break;
                    }
                    if (Pictures[i].Type == PictureType.Other && index == -1)
                    {
                        index = i;
                    }
                }
                picture = index != -1 ? Pictures[index].Data.Data : Pictures[0].Data.Data;
                PluginLogger.Debug("[LoadPlayerInfo] Cover picture retrieved from media file.");
            }
            else
            {
                // 対象ファイルが存在するディレクトリに画像ファイルが存在する場合はそれを取得する
                var directory = new DirectoryInfo(Path.GetDirectoryName(AudiofileInfo!.FilePath)!);
                var listFiles = directory.Exists ? directory.EnumerateFileSystemInfos().ToList() : new List<FileSystemInfo>();
                FileSystemInfo? targetPictureFile = null;
                foreach (var (key, suffix) in _listConditions)
                {
                    targetPictureFile = listFiles.FirstOrDefault(f => f.Name.ToLower().Contains(key) && f.Extension.ToLower() == suffix);
                    if (targetPictureFile != null)
                    {
                        PluginLogger.Debug("[LoadPlayerInfo] Cover picture retrieved from directory: {FileName}", targetPictureFile.FullName);
                        break;
                    }
                }

                // 画像ファイルが見つかった場合は標準画像からランダムに選択する
                if (targetPictureFile == null)
                {
                    directory = new DirectoryInfo(defaultPicturePath);
                    var defaultPictureFiles = directory.Exists ? directory.GetFiles() : Array.Empty<FileInfo>();
                    if (defaultPictureFiles.Length > 0)
                    {
                        var rnd = new Random();
                        targetPictureFile = defaultPictureFiles[rnd.Next(defaultPictureFiles.Length)];
                        PluginLogger.Debug("[LoadPlayerInfo] Cover picture retrieved from default resources: {FileName}", targetPictureFile.FullName);
                    }
                }

                if (targetPictureFile != null)
                {
                    picture = System.IO.File.ReadAllBytes(targetPictureFile.FullName);
                }
                else
                {
                    PluginLogger.Error("[LoadPlayerInfo] Cannot find default picture.");
                    return null;
                }
            }
            try
            {
                SKBitmap resizeCover = ResizePicture(TargetPx, picture!);
                CoverHash = XxHash64.HashToUInt64(resizeCover.GetPixelSpan());
                return resizeCover;
            }
            catch
            {
                PluginLogger.Warning("Failed to retrieve the image.An image displaying a warning message will be generated instead.");

                SKBitmap backgroundBitmap = new SKBitmap(TargetPx, TargetPx);
                using (SKCanvas canvas = new SKCanvas(backgroundBitmap))
                {
                    canvas.Clear(SKColors.Black);

                    using var paint = new SKPaint
                    {
                        Color = SKColors.White,
                        IsAntialias = true
                    };
                    using var font1 = new SKFont
                    {
                        Size = 20
                    };
                    using var font2 = new SKFont
                    {
                        Size = 16
                    };
                    canvas.DrawText("Failed to load the image.", 20, 40, font1, paint);
                    canvas.DrawText("To troubleshoot this issue, ", 20, 80, font2, paint);
                    canvas.DrawText("set the log level to \"Debug\"", 20, 100, font2, paint);
                    canvas.DrawText("and check that the target file is", 20, 120, font2, paint);
                    canvas.DrawText("a valid image.", 20, 140, font2, paint);
                }
                CoverHash = XxHash64.HashToUInt64(backgroundBitmap.GetPixelSpan());
                return backgroundBitmap;
            }
        }

        internal protected SKBitmap ResizePicture(int targetPx, byte[] picture)
        {
            PluginLogger.VerboseWithMethod();
            try
            {
                using var originalBitmap = SKBitmap.Decode(picture);

                if (originalBitmap.Height == targetPx && originalBitmap.Width == targetPx)
                {
                    return originalBitmap.Copy();
                }

                double ratioX = (double)targetPx / originalBitmap.Width;
                double ratioY = (double)targetPx / originalBitmap.Height;
                double ratio = System.Math.Min(ratioX, ratioY);

                int targetWidth = (int)(originalBitmap.Width * ratio);
                int targetHeight = (int)(originalBitmap.Height * ratio);

                if ((targetWidth + targetHeight) != targetPx * 2)
                {
                    PluginLogger.Debug("The converted image is not square.");
                    SKBitmap backgroundBitmap = new SKBitmap(targetPx, targetPx);
                    using (SKCanvas canvas = new SKCanvas(backgroundBitmap))
                    {
                        canvas.Clear(SKColors.Black);
                        using (SKBitmap resizedBitmap = originalBitmap.Resize(new SKImageInfo(targetWidth, targetHeight), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
                        {
                            // 中央に配置するための座標（オフセット）を計算
                            float left = (float)(targetPx - targetWidth) / 2f;
                            float top = (float)(targetPx - targetHeight) / 2f;

                            // 計算した中央の位置へリサイズ済みの画像を貼り付け
                            canvas.DrawBitmap(resizedBitmap, left, top);
                        }
                    }
                    return backgroundBitmap;
                }
                else
                {
                    return originalBitmap.Resize(new SKImageInfo(targetWidth, targetHeight), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
            }
            catch (Exception ex)
            {
                PluginLogger.Warning("Cannot resize picture. {ex}", ex);
                throw;
            }
        }

        /// <summary>
        /// HTTP セッションを破棄する。
        /// </summary>
        public void Dispose()
        {
            PluginLogger.VerboseWithMethod();
            _httpClient?.Dispose();
        }
    }
}
