using InfoPanel.MpcBeFoobar2000Viewer.Models;
using System.Diagnostics;
using System.Text.Json;

namespace InfoPanel.MpcBeFoobar2000Viewer.Servcies
{
    /// <summary>
    /// foobar2000 用のプレイヤー情報取得クラス。
    /// </summary>
    internal class LoadFoobar2000Info : LoadPlayerInfo
    {
        private string LastFilePath { get; set; } = string.Empty;
        internal int LastTrackInCue { get; set; } = -1;
        public LoadFoobar2000Info(PlayerInfo playerInfo) : base(playerInfo) { }

        internal override async Task GetPlayerVariables(CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            string url = $"http://{PlayerInfo.Host}:{PlayerInfo.Port}/api/player?columns=%PATH%";
            try
            {
                long start = Stopwatch.GetTimestamp();

                cancellationToken.ThrowIfCancellationRequested();

                using var response = await _httpClient.GetAsync(url, cancellationToken);
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync(cancellationToken);
                long end = Stopwatch.GetTimestamp();
                long midpoint = start + (end - start) / 2;
                long elapsedMilliseconds = (long)Stopwatch.GetElapsedTime(midpoint).TotalMilliseconds;

                start = Stopwatch.GetTimestamp();
                PluginLogger.Verbose("[LoadFoobar2000Info] {json}", json);

                var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
                var root = JsonSerializer.Deserialize<Foobar2000JsonRoot>(json, options);
                if (root?.Player is null)
                {
                    PluginLogger.Warning("[LoadFoobar2000Info] Not found Player/ActiveItem.");
					PlayerInfo.PlaybackState = (int)PlaybackState.Closed;
                    return;
                }
                else
                {
					switch (root.Player.PlaybackState)
					{
						case "playing":
							PlayerInfo.PlaybackState = (int)PlaybackState.Playing;
							break;
						case "stopped":
							PlayerInfo.PlaybackState = (int)PlaybackState.Stopped;
							PlayerInfo.IsChangedMusic = false;
							return;
						case "paused":
                            PluginLogger.Debug($"foobar playback state {PlaybackState.Paused}");
							PlayerInfo.PlaybackState = (int)PlaybackState.Paused;
							break;
					}
				}
				if (root?.Player?.ActiveItem is null || root.Player.ActiveItem.Columns.Count == 0)
                {
                    PluginLogger.Debug("[LoadFoobar2000Info] Not found Player/ActiveItem.");
                    return;
                }
                var item = root.Player.ActiveItem;
                string filePath = item.Columns[0];
                int trackInCue = item.Index;

                if (Path.GetExtension(filePath).ToLower().Substring(1) == "cue")
                {
                    PlayerInfo.IsPlayingCue = true;
                }
                else
                {
                    PlayerInfo.IsPlayingCue = false;
                }


                if (filePath != LastFilePath || trackInCue != LastTrackInCue)
                {
                    PluginLogger.Verbose("foobar2000: The track has changed.{LastFilePath} {filePath} {LastTrackInCue} {trackInCue}", LastFilePath, filePath, LastTrackInCue, trackInCue);
                    AudiofileInfo = new AudiofileInfo(filePath);
                    AudiofileInfo!.Length = (int)Math.Ceiling(item.Duration * 1000);
                    LastFilePath = filePath;
                    LastTrackInCue = trackInCue; 
                    PlayerInfo.IsChangedMusic = true;
                }

                PlayerInfo.IsUpdatePlaybackState = true;
                long position = (long)Math.Round(item.Position * 1000);
                end = Stopwatch.GetTimestamp();
                elapsedMilliseconds += (long)Stopwatch.GetElapsedTime(start,end).TotalMilliseconds;
                PlayerInfo.Position = position + elapsedMilliseconds;
                PlayerInfo.LastGetPositionTime = Stopwatch.GetTimestamp();
                PluginLogger.Verbose("foobar2000 player variables retrieved from {Url}: FilePath={FilePath}, State={State}, Duration={Duration}, Position={Position}, IsPlayingCue={IsPlayingCue}, TrackInCue={Index}",
                    url, AudiofileInfo!.FilePath, PlayerInfo.PlaybackState, AudiofileInfo.Length, PlayerInfo.Position, PlayerInfo.IsPlayingCue, PlayerInfo.TrackInCue);

            }
            catch (System.Exception ex)
            {
                PluginLogger.Error(ex, "Failed to get fppbar2000 player variables from {Url}", url);
            }
        }
    }
}
