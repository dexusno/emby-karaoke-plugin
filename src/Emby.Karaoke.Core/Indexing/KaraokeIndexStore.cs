using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Emby.Karaoke.Core.Models;

namespace Emby.Karaoke.Core.Indexing
{
    [DataContract]
    internal sealed class KaraokeIndexDocument
    {
        [DataMember(Order = 1)]
        public int SchemaVersion { get; set; } = 1;

        [DataMember(Order = 2)]
        public long UpdatedUtcTicks { get; set; }

        [DataMember(Order = 3)]
        public List<KaraokeTrack> Tracks { get; set; } = new List<KaraokeTrack>();
    }

    public sealed class KaraokeIndexStore
    {
        private readonly string _indexFilePath;
        private readonly object _fileLock = new object();
        private volatile ConcurrentDictionary<string, KaraokeTrack> _tracks =
            new ConcurrentDictionary<string, KaraokeTrack>(StringComparer.OrdinalIgnoreCase);

        public KaraokeIndexStore(string indexFilePath)
        {
            if (string.IsNullOrWhiteSpace(indexFilePath))
            {
                throw new ArgumentException("Index file path must not be empty.", nameof(indexFilePath));
            }

            _indexFilePath = indexFilePath;
        }

        public int Count => _tracks.Count;

        public void Load()
        {
            lock (_fileLock)
            {
                if (!File.Exists(_indexFilePath))
                {
                    return;
                }

                var serializer = new DataContractJsonSerializer(typeof(KaraokeIndexDocument));
                using var stream = new FileStream(_indexFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var doc = serializer.ReadObject(stream) as KaraokeIndexDocument;
                if (doc?.Tracks == null)
                {
                    return;
                }

                var next = new ConcurrentDictionary<string, KaraokeTrack>(StringComparer.OrdinalIgnoreCase);
                foreach (var track in doc.Tracks)
                {
                    if (!string.IsNullOrWhiteSpace(track?.TrackId))
                    {
                        next[track.TrackId] = track;
                    }
                }

                _tracks = next;
            }
        }

        public void ReplaceAllAndSave(IEnumerable<KaraokeTrack> tracks)
        {
            var list = (tracks ?? Enumerable.Empty<KaraokeTrack>()).ToList();
            var next = new ConcurrentDictionary<string, KaraokeTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (var track in list)
            {
                if (!string.IsNullOrWhiteSpace(track?.TrackId))
                {
                    next[track.TrackId] = track;
                }
            }

            lock (_fileLock)
            {
                string dir = Path.GetDirectoryName(_indexFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tempPath = _indexFilePath + ".tmp";
                var doc = new KaraokeIndexDocument
                {
                    SchemaVersion = 1,
                    UpdatedUtcTicks = DateTime.UtcNow.Ticks,
                    Tracks = list
                };

                var serializer = new DataContractJsonSerializer(typeof(KaraokeIndexDocument));
                using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    serializer.WriteObject(stream, doc);
                }

                if (File.Exists(_indexFilePath))
                {
                    File.Delete(_indexFilePath);
                }

                File.Move(tempPath, _indexFilePath);
                _tracks = next;
            }
        }

        public bool TryGetTrack(string trackId, out KaraokeTrack track)
        {
            if (string.IsNullOrWhiteSpace(trackId))
            {
                track = null;
                return false;
            }

            return _tracks.TryGetValue(trackId.Trim(), out track);
        }

        public IReadOnlyCollection<KaraokeTrack> GetAllTracks()
        {
            return _tracks.Values.ToList();
        }
    }
}
