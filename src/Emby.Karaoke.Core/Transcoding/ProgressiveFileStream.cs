using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Karaoke.Core.Transcoding
{
    /// <summary>
    /// Shared state for an active progressive fMP4 transcode job that multiple readers
    /// (e.g., ffprobe + client playback) can tail concurrently while FFmpeg writes.
    /// </summary>
    public sealed class ProgressiveTranscodeSession
    {
        private readonly object _lock = new object();
        private TaskCompletionSource<bool> _dataSignal = NewSignal();
        private int _activeReaders;

        public ProgressiveTranscodeSession(string liveFilePath, string finalCachePath)
        {
            LiveFilePath = liveFilePath;
            FinalCachePath = finalCachePath;
        }

        public string LiveFilePath { get; }
        public string FinalCachePath { get; }

        public volatile bool IsCompleted;
        public volatile Exception FailureException;

        public Action OnLastReaderClosed { get; set; }

        private bool _cleanupInvoked;

        public int ActiveReaders => Volatile.Read(ref _activeReaders);

        /// <summary>
        /// Atomically attaches a reader if the live file has not been cleaned up yet.
        /// Returns false if the session already completed and cleaned up its live file.
        /// </summary>
        public bool TryAddReader()
        {
            lock (_lock)
            {
                if (_cleanupInvoked)
                {
                    return false;
                }

                Interlocked.Increment(ref _activeReaders);
                return true;
            }
        }

        public void AddReader()
        {
            if (!TryAddReader())
            {
                throw new ObjectDisposedException(nameof(ProgressiveTranscodeSession), "Live transcode file has already been cleaned up.");
            }
        }

        public void RemoveReader()
        {
            Action cleanup = null;
            lock (_lock)
            {
                int remaining = Interlocked.Decrement(ref _activeReaders);
                if (remaining == 0 && IsCompleted && !_cleanupInvoked)
                {
                    _cleanupInvoked = true;
                    cleanup = OnLastReaderClosed;
                }
            }

            cleanup?.Invoke();
        }

        public void NotifyDataAvailable()
        {
            TaskCompletionSource<bool> prev;
            lock (_lock)
            {
                prev = _dataSignal;
                _dataSignal = NewSignal();
            }

            prev.TrySetResult(true);
        }

        public void MarkCompleted(Exception error = null)
        {
            Action cleanup = null;
            lock (_lock)
            {
                FailureException = error;
                IsCompleted = true;
                if (Volatile.Read(ref _activeReaders) == 0 && !_cleanupInvoked)
                {
                    _cleanupInvoked = true;
                    cleanup = OnLastReaderClosed;
                }
            }

            NotifyDataAvailable();
            cleanup?.Invoke();
        }

        public Task WaitForUpdateAsync(int maxWaitMs, CancellationToken cancellationToken)
        {
            Task signalTask;
            lock (_lock)
            {
                if (IsCompleted)
                {
                    return Task.CompletedTask;
                }

                signalTask = _dataSignal.Task;
            }

            return Task.WhenAny(signalTask, Task.Delay(maxWaitMs, cancellationToken));
        }

        private static TaskCompletionSource<bool> NewSignal()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>
    /// Forward-only tailing stream that reads a growing fragmented MP4 file as FFmpeg writes it,
    /// enabling ~1 second playback startup while the background job finishes into the LRU cache.
    /// </summary>
    public sealed class ProgressiveFileStream : Stream
    {
        private readonly ProgressiveTranscodeSession _session;
        private readonly FileStream _reader;
        private bool _disposed;

        public ProgressiveFileStream(ProgressiveTranscodeSession session, bool readerAlreadyAcquired = false)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            if (!readerAlreadyAcquired)
            {
                _session.AddReader();
            }
            try
            {
                _reader = new FileStream(
                    session.LiveFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 65536,
                    useAsync: true);
            }
            catch
            {
                _session.RemoveReader();
                throw;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _reader.Position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int read = await _reader.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                if (read > 0)
                {
                    return read;
                }

                if (_session.IsCompleted)
                {
                    // Final drain pass in case writer flushed bytes right before setting IsCompleted
                    read = await _reader.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                    if (read > 0)
                    {
                        return read;
                    }

                    if (_session.FailureException != null)
                    {
                        throw new IOException("Background karaoke transcode failed.", _session.FailureException);
                    }

                    return 0;
                }

                await _session.WaitForUpdateAsync(40, cancellationToken).ConfigureAwait(false);
            }
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                if (disposing)
                {
                    try { _reader.Dispose(); } catch { }
                    _session.RemoveReader();
                }
            }

            base.Dispose(disposing);
        }
    }
}
