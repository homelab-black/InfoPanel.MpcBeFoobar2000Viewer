using HtmlAgilityPack;
using InfoPanel.MpcBeFoobar2000Viewer.Models;
using System.Diagnostics;

namespace InfoPanel.MpcBeFoobar2000Viewer.Servcies
{
    /// <summary>
    /// MPC-BE 用のプレイヤー情報取得クラス。
    /// </summary>
    internal class LoadMpcBeInfo : LoadPlayerInfo
    {
        private string LastFilePath { get; set; } = string.Empty;
        public LoadMpcBeInfo(PlayerInfo playerInfo) : base(playerInfo) { }
        internal override async Task GetPlayerVariables(CancellationToken cancellationToken)
        {
            PluginLogger.VerboseWithMethod();
            string url = $"http://{PlayerInfo.Host}:{PlayerInfo.Port}/variables.html";
            try
            {
                long start = Stopwatch.GetTimestamp();

                cancellationToken.ThrowIfCancellationRequested();

                using var response = await _httpClient.GetAsync(url, cancellationToken);
                response.EnsureSuccessStatusCode();
                string htmlContent = await response.Content.ReadAsStringAsync(cancellationToken);
                long end = Stopwatch.GetTimestamp();
                long midpoint = start + (end - start) / 2;
                long elapsedMilliseconds = (long)Stopwatch.GetElapsedTime(midpoint).TotalMilliseconds;

                start = Stopwatch.GetTimestamp();
                PluginLogger.Verbose("[LoadMpcBeInfo] {htmlContent}", htmlContent);

                var doc = new HtmlDocument();
                doc.LoadHtml(htmlContent);
                PlayerInfo.PlaybackState = int.Parse(GetTextById(doc, "state"));
                if (PlayerInfo.PlaybackState == (int)PlaybackState.Stopped || PlayerInfo.PlaybackState == (int)PlaybackState.Closed)
                {
                    PlayerInfo.IsChangedMusic = false;
                    return;
                }
                string filePath = GetTextById(doc, "filepath");
                if (LastFilePath != filePath)
                {

                    AudiofileInfo = new AudiofileInfo(GetTextById(doc, "filepath"));
                    AudiofileInfo!.Length = int.Parse(GetTextById(doc, "duration"));
                    LastFilePath = filePath;
                    PlayerInfo.IsChangedMusic = true;
                }
                PlayerInfo.IsUpdatePlaybackState = true;
                long position = long.Parse(GetTextById(doc, "position"));
                end = Stopwatch.GetTimestamp();
                long processingMilliseconds = (long)Stopwatch.GetElapsedTime(start, end).TotalMilliseconds;
                elapsedMilliseconds += processingMilliseconds;
                PlayerInfo.Position = position + elapsedMilliseconds;
                PlayerInfo.LastGetPositionTime = Stopwatch.GetTimestamp();
                PluginLogger.Verbose("MPC-BE player variables retrieved from {Url}: FilePath={FilePath}, State={State}, Duration={Duration}, Position={Position}", url, AudiofileInfo!.FilePath, PlayerInfo.PlaybackState, AudiofileInfo.Length, PlayerInfo.Position);
            }
            catch (Exception ex)
            {
                PluginLogger.Error(ex, "Failed to get MPC-BE player variables from {Url}", url);
            }
        }

        // ID指定でpタグのテキストを抽出する補助メソッド
        private string GetTextById(HtmlDocument doc, string id)
        {
            PluginLogger.VerboseWithMethod();
            var node = doc.DocumentNode.SelectSingleNode($"//p[@id='{id}']");
            return node?.InnerText?.Trim() ?? string.Empty;
        }
    }
}
