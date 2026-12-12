namespace InfoPanel.MpcBeFoobar2000Viewer.Models
{
    internal class AudiofileInfo
    {
        internal string FilePath { get; set; }
        internal string Title { get; set; } = "Unkown Title";
        internal string Artist { get; set; } = "Unkown Artist";
        internal string Album { get; set; } = "Unkown Album";
        internal long Length { get; set; }
        internal Dictionary<long, string> Lyrics { get; set; } = new();
        internal List<long> OrderLyrics { get; set; } = new();
        internal Dictionary<long, Dictionary<string, string>> CueTrack { get; set; } = new();
        internal List<long> OrderCueTrack { get; set; } = new();
        // foobar2000 では cue ファイルのトラック番号と再生位置が紐づいているのでトラック番号から再生位置への逆引きポインタ
        internal Dictionary<int, long> CueTrackPointer{ get; set; } = new();
        internal int? SampleRate { get; set; }
        internal int? Bitrate { get; set; }
        internal int? BitPerSample { get; set; }
        internal string FileExtension { get; set; } = string.Empty;
        
        internal AudiofileInfo(string filePath)
        {
            FilePath = filePath;
        }
    }
}
