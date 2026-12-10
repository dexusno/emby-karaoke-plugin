using System;
using System.Runtime.Serialization;

namespace Emby.Karaoke.Core.Models
{
    [DataContract]
    public sealed class KaraokeTrack
    {
        [DataMember(Order = 1)]
        public string TrackId { get; set; } = string.Empty;

        [DataMember(Order = 2)]
        public string DiscId { get; set; } = string.Empty;

        [DataMember(Order = 3)]
        public string Artist { get; set; } = string.Empty;

        [DataMember(Order = 4)]
        public string RawArtist { get; set; } = string.Empty;

        [DataMember(Order = 5)]
        public string Title { get; set; } = string.Empty;

        [DataMember(Order = 6)]
        public string SourcePath { get; set; } = string.Empty;

        [DataMember(Order = 7)]
        public string CompanionAudioPath { get; set; } = string.Empty;

        [DataMember(Order = 8)]
        public string RelativePath { get; set; } = string.Empty;

        [DataMember(Order = 9)]
        public string Category { get; set; } = string.Empty;

        [DataMember(Order = 10)]
        public KaraokeMediaKind MediaKind { get; set; }

        [DataMember(Order = 11)]
        public long FileSizeBytes { get; set; }

        [DataMember(Order = 12)]
        public long LastWriteUtcTicks { get; set; }

        [DataMember(Order = 13)]
        public string Vendor { get; set; } = string.Empty;

        [DataMember(Order = 14)]
        public string Language { get; set; } = string.Empty;

        public DateTime LastWriteUtc => new DateTime(LastWriteUtcTicks, DateTimeKind.Utc);
    }
}
