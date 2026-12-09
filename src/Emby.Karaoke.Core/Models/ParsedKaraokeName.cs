namespace Emby.Karaoke.Core.Models
{
    public sealed class ParsedKaraokeName
    {
        public string DiscId { get; set; } = string.Empty;
        public string RawArtist { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
    }
}
