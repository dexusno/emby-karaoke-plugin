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
        private int _hOffset;
        private int _vOffset;

        public CdgDecoder()
        {
            Reset();
        }

        public void Reset()
        {
            Array.Clear(_pixels, 0, _pixels.Length);
            Array.Clear(_paletteRgb, 0, _paletteRgb.Length);
            _hOffset = 0;
            _vOffset = 0;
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

            _hOffset = hOffset;
            _vOffset = vOffset;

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

                int pal = (tableOffset + i) * 3;
                _paletteRgb[pal] = (byte)(r4 * 17);
                _paletteRgb[pal + 1] = (byte)(g4 * 17);
                _paletteRgb[pal + 2] = (byte)(b4 * 17);
            }
        }
    }
}
