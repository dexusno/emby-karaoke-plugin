using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Karaoke.Core.Transcoding
{
    /// <summary>
    /// Pure C# Red Book CD+G (300x216, 16-color indexed subchannel) decoder.
    /// Allows CDG rendering on any Emby Server (Linux/Windows/Docker/NAS) even if
    /// Emby's bundled FFmpeg was compiled without the 'cdg' demuxer.
    /// </summary>
    public sealed class CdgDecoder
    {
        public const int Width = 300;
        public const int Height = 216;
        public const int PacketSize = 24;
        public const int PacketsPerSecond = 300;

        private const byte CdgMask = 0x3F;
        private const byte CdgCommand = 0x09;

        private const byte InstMemoryPreset = 1;
        private const byte InstBorderPreset = 2;
        private const byte InstTileBlock = 6;
        private const byte InstScrollPreset = 20;
        private const byte InstScrollCopy = 24;
        private const byte InstLoadColorTableLow = 30;
        private const byte InstLoadColorTableHigh = 31;
        private const byte InstTileBlockXor = 38;

        private readonly byte[] _pixels = new byte[Width * Height];
        private readonly byte[] _scratchPixels = new byte[Width * Height];
        private readonly byte[] _paletteRgb = new byte[16 * 3];
        private readonly byte[] _paletteY = new byte[16];
        private readonly byte[] _paletteU = new byte[16];
        private readonly byte[] _paletteV = new byte[16];
        private int _hOffset;
        private int _vOffset;
        private bool _dirty = true;

        public CdgDecoder()
        {
            Reset();
        }

        public bool IsDirty => _dirty;

        public void Reset()
        {
            Array.Clear(_pixels, 0, _pixels.Length);
            Array.Clear(_paletteRgb, 0, _paletteRgb.Length);
            for (int i = 0; i < 16; i++)
            {
                // BT.601 TV-range black (RGB 0,0,0 -> Y=16, U=128, V=128)
                _paletteY[i] = 16;
                _paletteU[i] = 128;
                _paletteV[i] = 128;
            }

            _hOffset = 0;
            _vOffset = 0;
            _dirty = true;
        }

        public CdgDecoder Clone()
        {
            var copy = new CdgDecoder();
            Buffer.BlockCopy(_pixels, 0, copy._pixels, 0, _pixels.Length);
            Buffer.BlockCopy(_paletteRgb, 0, copy._paletteRgb, 0, _paletteRgb.Length);
            Buffer.BlockCopy(_paletteY, 0, copy._paletteY, 0, _paletteY.Length);
            Buffer.BlockCopy(_paletteU, 0, copy._paletteU, 0, _paletteU.Length);
            Buffer.BlockCopy(_paletteV, 0, copy._paletteV, 0, _paletteV.Length);
            copy._hOffset = _hOffset;
            copy._vOffset = _vOffset;
            copy._dirty = true;
            return copy;
        }

        public void ProcessPacket(byte[] packet, int offset = 0)
        {
            if (packet == null || offset + PacketSize > packet.Length)
            {
                return;
            }

            if ((packet[offset] & CdgMask) != CdgCommand)
            {
                return;
            }

            byte instruction = (byte)(packet[offset + 1] & CdgMask);
            int dataOffset = offset + 4;

            switch (instruction)
            {
                case InstMemoryPreset:
                    HandleMemoryPreset(packet, dataOffset);
                    break;
                case InstBorderPreset:
                    HandleBorderPreset(packet, dataOffset);
                    break;
                case InstTileBlock:
                    HandleTileBlock(packet, dataOffset, xor: false);
                    break;
                case InstTileBlockXor:
                    HandleTileBlock(packet, dataOffset, xor: true);
                    break;
                case InstScrollPreset:
                    HandleScroll(packet, dataOffset, copy: false);
                    break;
                case InstScrollCopy:
                    HandleScroll(packet, dataOffset, copy: true);
                    break;
                case InstLoadColorTableLow:
                    HandleLoadColorTable(packet, dataOffset, tableOffset: 0);
                    break;
                case InstLoadColorTableHigh:
                    HandleLoadColorTable(packet, dataOffset, tableOffset: 8);
                    break;
            }
        }

        public void RenderRgb24Frame(byte[] rgbBuffer)
        {
            if (rgbBuffer == null || rgbBuffer.Length < Width * Height * 3)
            {
                throw new ArgumentException($"RGB buffer must be at least {Width * Height * 3} bytes.", nameof(rgbBuffer));
            }

            int dst = 0;
            for (int y = 0; y < Height; y++)
            {
                int sy = y + _vOffset;
                if (sy < 0) sy = 0;
                else if (sy >= Height) sy = Height - 1;
                int rowBase = sy * Width;

                for (int x = 0; x < Width; x++)
                {
                    int sx = x + _hOffset;
                    if (sx < 0) sx = 0;
                    else if (sx >= Width) sx = Width - 1;

                    int colorIndex = _pixels[rowBase + sx] & 0x0F;
                    int pal = colorIndex * 3;
                    rgbBuffer[dst++] = _paletteRgb[pal];
                    rgbBuffer[dst++] = _paletteRgb[pal + 1];
                    rgbBuffer[dst++] = _paletteRgb[pal + 2];
                }
            }

            _dirty = false;
        }

        /// <summary>
        /// Renders the current 300x216 CD+G framebuffer directly to planar YUV420P (97,200 bytes)
        /// using the precomputed 16-color BT.601 palette (eliminating FFmpeg pal8->yuv420p swscale overhead).
        /// </summary>
        public void RenderYuv420pFrame1x(byte[] yuvBuffer)
        {
            const int ySize = Width * Height;
            const int uvWidth = Width / 2;
            const int uvHeight = Height / 2;
            const int uvSize = uvWidth * uvHeight;
            const int totalSize = ySize + uvSize + uvSize;

            if (yuvBuffer == null || yuvBuffer.Length < totalSize)
            {
                throw new ArgumentException($"YUV420P 1x buffer must be at least {totalSize} bytes.", nameof(yuvBuffer));
            }

            byte[] pixels = _pixels;
            byte[] palY = _paletteY;
            byte[] palU = _paletteU;
            byte[] palV = _paletteV;
            int uOffset = ySize;
            int vOffset = ySize + uvSize;

            if (_hOffset == 0 && _vOffset == 0)
            {
                for (int i = 0; i < ySize; i++)
                {
                    yuvBuffer[i] = palY[pixels[i] & 0x0F];
                }

                int uvDst = 0;
                for (int y = 0; y < Height; y += 2)
                {
                    int r0 = y * Width;
                    int r1 = r0 + Width;
                    for (int x = 0; x < Width; x += 2)
                    {
                        int c00 = pixels[r0 + x] & 0x0F;
                        int c01 = pixels[r0 + x + 1] & 0x0F;
                        int c10 = pixels[r1 + x] & 0x0F;
                        int c11 = pixels[r1 + x + 1] & 0x0F;

                        yuvBuffer[uOffset + uvDst] = (byte)((palU[c00] + palU[c01] + palU[c10] + palU[c11] + 2) >> 2);
                        yuvBuffer[vOffset + uvDst] = (byte)((palV[c00] + palV[c01] + palV[c10] + palV[c11] + 2) >> 2);
                        uvDst++;
                    }
                }
            }
            else
            {
                int hOff = _hOffset;
                int vOff = _vOffset;
                for (int y = 0; y < Height; y++)
                {
                    int sy = y + vOff;
                    if (sy < 0) sy = 0;
                    else if (sy >= Height) sy = Height - 1;
                    int rowBase = sy * Width;
                    int dstRow = y * Width;

                    for (int x = 0; x < Width; x++)
                    {
                        int sx = x + hOff;
                        if (sx < 0) sx = 0;
                        else if (sx >= Width) sx = Width - 1;
                        yuvBuffer[dstRow + x] = palY[pixels[rowBase + sx] & 0x0F];
                    }
                }

                int uvDst = 0;
                for (int y = 0; y < Height; y += 2)
                {
                    int sy0 = y + vOff;
                    if (sy0 < 0) sy0 = 0;
                    else if (sy0 >= Height) sy0 = Height - 1;
                    int sy1 = y + 1 + vOff;
                    if (sy1 < 0) sy1 = 0;
                    else if (sy1 >= Height) sy1 = Height - 1;

                    int r0 = sy0 * Width;
                    int r1 = sy1 * Width;
                    for (int x = 0; x < Width; x += 2)
                    {
                        int sx0 = x + hOff;
                        if (sx0 < 0) sx0 = 0;
                        else if (sx0 >= Width) sx0 = Width - 1;
                        int sx1 = x + 1 + hOff;
                        if (sx1 < 0) sx1 = 0;
                        else if (sx1 >= Width) sx1 = Width - 1;

                        int c00 = pixels[r0 + sx0] & 0x0F;
                        int c01 = pixels[r0 + sx1] & 0x0F;
                        int c10 = pixels[r1 + sx0] & 0x0F;
                        int c11 = pixels[r1 + sx1] & 0x0F;

                        yuvBuffer[uOffset + uvDst] = (byte)((palU[c00] + palU[c01] + palU[c10] + palU[c11] + 2) >> 2);
                        yuvBuffer[vOffset + uvDst] = (byte)((palV[c00] + palV[c01] + palV[c10] + palV[c11] + 2) >> 2);
                        uvDst++;
                    }
                }
            }

            _dirty = false;
        }

        /// <summary>
        /// Renders an exact 2x nearest-neighbor 600x432 planar YUV420P frame (388,800 bytes) directly in C#.
        /// Every CD+G source pixel maps to an exact 2x2 Y block and a single crisp U/V chroma sample (300x216),
        /// yielding razor-sharp karaoke lyrics with zero FFmpeg swscale or scale-filter overhead.
        /// </summary>
        public void RenderYuv420pFrame2x(byte[] yuvBuffer)
        {
            const int outW = Width * 2;
            const int outH = Height * 2;
            const int ySize = outW * outH;
            const int uvSize = Width * Height;
            const int totalSize = ySize + uvSize + uvSize;

            if (yuvBuffer == null || yuvBuffer.Length < totalSize)
            {
                throw new ArgumentException($"YUV420P 2x buffer must be at least {totalSize} bytes.", nameof(yuvBuffer));
            }

            byte[] pixels = _pixels;
            byte[] palY = _paletteY;
            byte[] palU = _paletteU;
            byte[] palV = _paletteV;
            int uBase = ySize;
            int vBase = ySize + uvSize;

            if (_hOffset == 0 && _vOffset == 0)
            {
                int srcIdx = 0;
                for (int y = 0; y < Height; y++)
                {
                    int yRow0 = (y * 2) * outW;
                    int dstY = yRow0;
                    for (int x = 0; x < Width; x++)
                    {
                        int c = pixels[srcIdx] & 0x0F;
                        byte py = palY[c];
                        yuvBuffer[dstY] = py;
                        yuvBuffer[dstY + 1] = py;
                        dstY += 2;
                        yuvBuffer[uBase + srcIdx] = palU[c];
                        yuvBuffer[vBase + srcIdx] = palV[c];
                        srcIdx++;
                    }

                    Buffer.BlockCopy(yuvBuffer, yRow0, yuvBuffer, yRow0 + outW, outW);
                }
            }
            else
            {
                int hOff = _hOffset;
                int vOff = _vOffset;
                int uvIdx = 0;
                for (int y = 0; y < Height; y++)
                {
                    int sy = y + vOff;
                    if (sy < 0) sy = 0;
                    else if (sy >= Height) sy = Height - 1;
                    int rowBase = sy * Width;
                    int yRow0 = (y * 2) * outW;
                    int dstY = yRow0;

                    for (int x = 0; x < Width; x++)
                    {
                        int sx = x + hOff;
                        if (sx < 0) sx = 0;
                        else if (sx >= Width) sx = Width - 1;
                        int c = pixels[rowBase + sx] & 0x0F;
                        byte py = palY[c];
                        yuvBuffer[dstY] = py;
                        yuvBuffer[dstY + 1] = py;
                        dstY += 2;
                        yuvBuffer[uBase + uvIdx] = palU[c];
                        yuvBuffer[vBase + uvIdx] = palV[c];
                        uvIdx++;
                    }

                    Buffer.BlockCopy(yuvBuffer, yRow0, yuvBuffer, yRow0 + outW, outW);
                }
            }

            _dirty = false;
        }

        public static int ComputeTotalFrames(int cdgByteLength, int targetFps)
        {
            long totalPackets = cdgByteLength / PacketSize;
            if (totalPackets <= 0)
            {
                return 0;
            }

            int fps = Math.Max(1, Math.Min(60, targetFps));
            return Math.Max(1, (int)Math.Floor(totalPackets * (double)fps / PacketsPerSecond));
        }

        public static int GetPacketBoundaryForFrame(int frameIndexExclusive, int targetFps, int totalPackets)
        {
            if (frameIndexExclusive <= 0 || totalPackets <= 0)
            {
                return 0;
            }

            int fps = Math.Max(1, Math.Min(60, targetFps));
            long boundary = (long)Math.Round(frameIndexExclusive * (double)PacketsPerSecond / fps);
            if (boundary > totalPackets)
            {
                return totalPackets;
            }

            return (int)boundary;
        }

        public sealed class ParallelChunkPlan
        {
            public int ChunkIndex { get; set; }
            public int StartFrame { get; set; }
            public int FrameCount { get; set; }
            public CdgDecoder InitialState { get; set; }
        }

        /// <summary>
        /// Splits a CD+G track into GOP-aligned parallel frame ranges by running a single
        /// ultra-fast (~10ms) packet-state scan in memory without rendering pixels.
        /// </summary>
        public static ParallelChunkPlan[] BuildParallelChunkPlans(byte[] cdgBytes, int targetFps, int requestedWorkers)
        {
            if (cdgBytes == null) throw new ArgumentNullException(nameof(cdgBytes));

            int fps = Math.Max(1, Math.Min(60, targetFps));
            int totalPackets = cdgBytes.Length / PacketSize;
            int totalFrames = ComputeTotalFrames(cdgBytes.Length, fps);
            if (totalFrames <= 0)
            {
                return Array.Empty<ParallelChunkPlan>();
            }

            int workers = Math.Max(1, Math.Min(16, requestedWorkers));
            int gopFrames = Math.Max(1, fps * 2);

            if (workers == 1 || totalFrames <= gopFrames * 2)
            {
                return new[]
                {
                    new ParallelChunkPlan
                    {
                        ChunkIndex = 0,
                        StartFrame = 0,
                        FrameCount = totalFrames,
                        InitialState = new CdgDecoder()
                    }
                };
            }

            // Compute GOP-aligned chunk start frames so every parallel worker begins on an exact 2-second keyframe boundary
            int rawStep = Math.Max(gopFrames, ((totalFrames / workers) / gopFrames) * gopFrames);
            var startFrames = new System.Collections.Generic.List<int>(workers) { 0 };
            for (int i = 1; i < workers; i++)
            {
                int candidate = i * rawStep;
                if (candidate >= totalFrames - gopFrames)
                {
                    break;
                }

                startFrames.Add(candidate);
            }

            var plans = new ParallelChunkPlan[startFrames.Count];
            var scanner = new CdgDecoder();
            int currentPacket = 0;

            for (int i = 0; i < startFrames.Count; i++)
            {
                int startF = startFrames[i];
                int endF = i + 1 < startFrames.Count ? startFrames[i + 1] : totalFrames;
                int targetStartPacket = GetPacketBoundaryForFrame(startF, fps, totalPackets);

                while (currentPacket < targetStartPacket)
                {
                    scanner.ProcessPacket(cdgBytes, currentPacket * PacketSize);
                    currentPacket++;
                }

                plans[i] = new ParallelChunkPlan
                {
                    ChunkIndex = i,
                    StartFrame = startF,
                    FrameCount = endF - startF,
                    InitialState = i == 0 ? new CdgDecoder() : scanner.Clone()
                };
            }

            return plans;
        }

        /// <summary>
        /// Advances this decoder through [startFrame, startFrame + frameCount) from cdgBytes
        /// and writes planar YUV420P frames (reusing cached bytes whenever no CD+G pixels changed).
        /// </summary>
        public void WriteYuv420pRangeToStream(
            byte[] cdgBytes,
            int startFrame,
            int frameCount,
            int targetFps,
            bool scale2x,
            Stream yuvOutput,
            CancellationToken cancellationToken = default)
        {
            if (cdgBytes == null) throw new ArgumentNullException(nameof(cdgBytes));
            if (yuvOutput == null) throw new ArgumentNullException(nameof(yuvOutput));

            int fps = Math.Max(1, Math.Min(60, targetFps));
            int totalPackets = cdgBytes.Length / PacketSize;
            int outW = scale2x ? Width * 2 : Width;
            int outH = scale2x ? Height * 2 : Height;
            byte[] frameBuf = new byte[(outW * outH * 3) / 2];

            int currentPacket = GetPacketBoundaryForFrame(startFrame, fps, totalPackets);
            bool renderedOnce = false;

            for (int i = 0; i < frameCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int nextPacket = GetPacketBoundaryForFrame(startFrame + i + 1, fps, totalPackets);
                while (currentPacket < nextPacket)
                {
                    ProcessPacket(cdgBytes, currentPacket * PacketSize);
                    currentPacket++;
                }

                if (!renderedOnce || _dirty)
                {
                    if (scale2x)
                    {
                        RenderYuv420pFrame2x(frameBuf);
                    }
                    else
                    {
                        RenderYuv420pFrame1x(frameBuf);
                    }

                    renderedOnce = true;
                }

                yuvOutput.Write(frameBuf, 0, frameBuf.Length);
            }

            yuvOutput.Flush();
        }

        public async Task DecodeToRawRgb24StreamAsync(
            Stream cdgInput,
            Stream rgb24Output,
            int targetFps = 15,
            CancellationToken cancellationToken = default)
        {
            if (cdgInput == null) throw new ArgumentNullException(nameof(cdgInput));
            if (rgb24Output == null) throw new ArgumentNullException(nameof(rgb24Output));

            int fps = Math.Max(1, Math.Min(60, targetFps));
            double packetsPerFrame = (double)PacketsPerSecond / fps;

            byte[] readBuf = new byte[PacketSize * 64];
            byte[] frameBuf = new byte[Width * Height * 3];
            byte[] partialPacket = new byte[PacketSize];
            int partialLen = 0;

            long totalPackets = 0;
            long emittedFrames = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int bytesRead = await cdgInput.ReadAsync(readBuf, 0, readBuf.Length, cancellationToken).ConfigureAwait(false);
                if (bytesRead <= 0)
                {
                    break;
                }

                int pos = 0;
                if (partialLen > 0)
                {
                    int need = PacketSize - partialLen;
                    int take = Math.Min(need, bytesRead);
                    Buffer.BlockCopy(readBuf, 0, partialPacket, partialLen, take);
                    partialLen += take;
                    pos += take;

                    if (partialLen == PacketSize)
                    {
                        ProcessPacket(partialPacket, 0);
                        totalPackets++;
                        partialLen = 0;
                        await EmitPendingFramesAsync().ConfigureAwait(false);
                    }
                }

                while (pos + PacketSize <= bytesRead)
                {
                    ProcessPacket(readBuf, pos);
                    pos += PacketSize;
                    totalPackets++;

                    if (totalPackets >= (long)Math.Round((emittedFrames + 1) * packetsPerFrame))
                    {
                        await EmitPendingFramesAsync().ConfigureAwait(false);
                    }
                }

                int remaining = bytesRead - pos;
                if (remaining > 0)
                {
                    Buffer.BlockCopy(readBuf, pos, partialPacket, 0, remaining);
                    partialLen = remaining;
                }
            }

            if (totalPackets > 0 && emittedFrames == 0)
            {
                RenderRgb24Frame(frameBuf);
                await rgb24Output.WriteAsync(frameBuf, 0, frameBuf.Length, cancellationToken).ConfigureAwait(false);
            }

            await rgb24Output.FlushAsync(cancellationToken).ConfigureAwait(false);

            async Task EmitPendingFramesAsync()
            {
                long targetFrames = (long)Math.Floor(totalPackets / packetsPerFrame);
                while (emittedFrames < targetFrames)
                {
                    RenderRgb24Frame(frameBuf);
                    await rgb24Output.WriteAsync(frameBuf, 0, frameBuf.Length, cancellationToken).ConfigureAwait(false);
                    emittedFrames++;
                }
            }
        }

        private void HandleMemoryPreset(byte[] packet, int d)
        {
            byte color = (byte)(packet[d] & 0x0F);
            int repeat = packet[d + 1] & 0x0F;
            if (repeat == 0)
            {
                for (int i = 0; i < _pixels.Length; i++)
                {
                    _pixels[i] = color;
                }

                _dirty = true;
            }
        }

        private void HandleBorderPreset(byte[] packet, int d)
        {
            byte color = (byte)(packet[d] & 0x0F);
            for (int y = 0; y < Height; y++)
            {
                bool verticalBorder = y < 12 || y >= Height - 12;
                int rowBase = y * Width;
                if (verticalBorder)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        _pixels[rowBase + x] = color;
                    }
                }
                else
                {
                    for (int x = 0; x < 6; x++)
                    {
                        _pixels[rowBase + x] = color;
                        _pixels[rowBase + (Width - 1 - x)] = color;
                    }
                }
            }

            _dirty = true;
        }

        private void HandleTileBlock(byte[] packet, int d, bool xor)
        {
            byte color0 = (byte)(packet[d] & 0x0F);
            byte color1 = (byte)(packet[d + 1] & 0x0F);
            int row = packet[d + 2] & 0x1F;
            int col = packet[d + 3] & 0x3F;

            int startY = row * 12;
            int startX = col * 6;
            if (startY + 12 > Height || startX + 6 > Width)
            {
                return;
            }

            for (int dy = 0; dy < 12; dy++)
            {
                byte bits = (byte)(packet[d + 4 + dy] & 0x3F);
                int rowBase = (startY + dy) * Width + startX;

                for (int dx = 0; dx < 6; dx++)
                {
                    byte color = ((bits >> (5 - dx)) & 1) == 0 ? color0 : color1;
                    int idx = rowBase + dx;
                    _pixels[idx] = xor ? (byte)((_pixels[idx] ^ color) & 0x0F) : color;
                }
            }

            _dirty = true;
        }

        private void HandleScroll(byte[] packet, int d, bool copy)
        {
            byte fillColor = (byte)(packet[d] & 0x0F);
            int hScroll = packet[d + 1] & 0x3F;
            int vScroll = packet[d + 2] & 0x3F;

            int hCmd = (hScroll & 0x30) >> 4;
            int hOffset = Math.Min(5, hScroll & 0x07);
            int vCmd = (vScroll & 0x30) >> 4;
            int vOffset = Math.Min(11, vScroll & 0x07);

            if (_hOffset != hOffset || _vOffset != vOffset)
            {
                _hOffset = hOffset;
                _vOffset = vOffset;
                _dirty = true;
            }

            int dx = hCmd == 1 ? 6 : (hCmd == 2 ? -6 : 0);
            int dy = vCmd == 1 ? 12 : (vCmd == 2 ? -12 : 0);

            if (dx == 0 && dy == 0)
            {
                return;
            }

            Buffer.BlockCopy(_pixels, 0, _scratchPixels, 0, _pixels.Length);

            for (int y = 0; y < Height; y++)
            {
                int srcY = y - dy;
                int dstRow = y * Width;

                for (int x = 0; x < Width; x++)
                {
                    int srcX = x - dx;

                    if (copy)
                    {
                        int wy = ((srcY % Height) + Height) % Height;
                        int wx = ((srcX % Width) + Width) % Width;
                        _pixels[dstRow + x] = _scratchPixels[wy * Width + wx];
                    }
                    else if (srcX >= 0 && srcX < Width && srcY >= 0 && srcY < Height)
                    {
                        _pixels[dstRow + x] = _scratchPixels[srcY * Width + srcX];
                    }
                    else
                    {
                        _pixels[dstRow + x] = fillColor;
                    }
                }
            }

            _dirty = true;
        }

        private void HandleLoadColorTable(byte[] packet, int d, int tableOffset)
        {
            for (int i = 0; i < 8; i++)
            {
                int high = packet[d + (i * 2)] & 0x3F;
                int low = packet[d + (i * 2) + 1] & 0x3F;

                int r4 = (high >> 2) & 0x0F;
                int g4 = ((high & 0x03) << 2) | ((low >> 4) & 0x03);
                int b4 = low & 0x0F;

                byte r = (byte)(r4 * 17);
                byte g = (byte)(g4 * 17);
                byte b = (byte)(b4 * 17);

                int idx = tableOffset + i;
                int pal = idx * 3;
                _paletteRgb[pal] = r;
                _paletteRgb[pal + 1] = g;
                _paletteRgb[pal + 2] = b;

                // Precompute BT.601 TV-range YUV once per palette load for zero-swscale YUV420P output
                int yVal = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                int uVal = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int vVal = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                _paletteY[idx] = (byte)(yVal < 16 ? 16 : (yVal > 235 ? 235 : yVal));
                _paletteU[idx] = (byte)(uVal < 16 ? 16 : (uVal > 240 ? 240 : uVal));
                _paletteV[idx] = (byte)(vVal < 16 ? 16 : (vVal > 240 ? 240 : vVal));
            }

            _dirty = true;
        }
    }
}
