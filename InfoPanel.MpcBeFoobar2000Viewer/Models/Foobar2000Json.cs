namespace InfoPanel.MpcBeFoobar2000Viewer.Models
{
    public class Foobar2000JsonRoot
    {
        public Foobar2000JsonPlayer? Player { get; set; }
    }

    public class Foobar2000JsonPlayer
    {
        public Foobar2000JsonActiveItem? ActiveItem { get; set; }
        public string? PlaybackState { get; set; }
    }

    public class Foobar2000JsonActiveItem
    {
        public List<string> Columns { get; set; } = new();
        public double Duration { get; set;  }
        public double Position { get; set; }
        public int Index { get; set; }

    }
}