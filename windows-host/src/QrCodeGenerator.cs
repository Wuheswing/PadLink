using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PadLinkHost
{
    // Pure C# 5.0 ISO/IEC 18004 QR Code encoder (Byte mode, ECC Level L/M, Versions 1..12)
    public static class QrCodeGenerator
    {
        private class VersionSpec
        {
            public int Version;
            public int TotalDataCodewords;
            public int EcPerBlock;
            public int Group1Blocks;
            public int Group1Data;
            public int Group2Blocks;
            public int Group2Data;
            public int[] Alignment;
        }

        // ECC Level L specs (compact QR codes for easy scanning)
        private static readonly VersionSpec[] SpecsL = new VersionSpec[]
        {
            new VersionSpec { Version = 1,  TotalDataCodewords = 19,  EcPerBlock = 7,  Group1Blocks = 1, Group1Data = 19,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[0] },
            new VersionSpec { Version = 2,  TotalDataCodewords = 34,  EcPerBlock = 10, Group1Blocks = 1, Group1Data = 34,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 18 } },
            new VersionSpec { Version = 3,  TotalDataCodewords = 55,  EcPerBlock = 15, Group1Blocks = 1, Group1Data = 55,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 22 } },
            new VersionSpec { Version = 4,  TotalDataCodewords = 80,  EcPerBlock = 20, Group1Blocks = 1, Group1Data = 80,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 26 } },
            new VersionSpec { Version = 5,  TotalDataCodewords = 108, EcPerBlock = 26, Group1Blocks = 1, Group1Data = 108, Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 30 } },
            new VersionSpec { Version = 6,  TotalDataCodewords = 136, EcPerBlock = 18, Group1Blocks = 2, Group1Data = 68,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 34 } },
            new VersionSpec { Version = 7,  TotalDataCodewords = 156, EcPerBlock = 20, Group1Blocks = 2, Group1Data = 78,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 22, 38 } },
            new VersionSpec { Version = 8,  TotalDataCodewords = 194, EcPerBlock = 24, Group1Blocks = 2, Group1Data = 97,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 24, 42 } },
            new VersionSpec { Version = 9,  TotalDataCodewords = 232, EcPerBlock = 30, Group1Blocks = 2, Group1Data = 116, Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 26, 46 } },
            new VersionSpec { Version = 10, TotalDataCodewords = 274, EcPerBlock = 18, Group1Blocks = 2, Group1Data = 68,  Group2Blocks = 2, Group2Data = 69,  Alignment = new int[] { 6, 28, 50 } },
            new VersionSpec { Version = 11, TotalDataCodewords = 324, EcPerBlock = 20, Group1Blocks = 4, Group1Data = 81,  Group2Blocks = 0, Group2Data = 0,   Alignment = new int[] { 6, 30, 54 } },
            new VersionSpec { Version = 12, TotalDataCodewords = 370, EcPerBlock = 24, Group1Blocks = 2, Group1Data = 92,  Group2Blocks = 2, Group2Data = 93,  Alignment = new int[] { 6, 32, 58 } }
        };

        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];

        static QrCodeGenerator()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++)
            {
                GfExp[i] = GfExp[i - 255];
            }
        }

        private static byte GfMul(byte a, byte b)
        {
            if (a == 0 || b == 0) return 0;
            return GfExp[GfLog[a] + GfLog[b]];
        }

        private static byte[] ComputeRsGenerator(int ecLen)
        {
            byte[] poly = new byte[] { 1 };
            for (int i = 0; i < ecLen; i++)
            {
                byte[] next = new byte[poly.Length + 1];
                byte factor = GfExp[i];
                for (int j = 0; j < poly.Length; j++)
                {
                    next[j] ^= poly[j];
                    next[j + 1] ^= GfMul(poly[j], factor);
                }
                poly = next;
            }
            return poly;
        }

        private static byte[] ComputeRsRemainder(byte[] data, int ecLen)
        {
            byte[] gen = ComputeRsGenerator(ecLen);
            byte[] rem = new byte[ecLen];
            for (int i = 0; i < data.Length; i++)
            {
                byte factor = (byte)(data[i] ^ rem[0]);
                for (int j = 0; j < ecLen - 1; j++)
                {
                    rem[j] = rem[j + 1];
                }
                rem[ecLen - 1] = 0;
                for (int j = 0; j < ecLen; j++)
                {
                    rem[j] ^= GfMul(gen[j + 1], factor);
                }
            }
            return rem;
        }

        public static bool[,] EncodeMatrix(string text)
        {
            byte[] payload = Encoding.UTF8.GetBytes(text ?? "");
            VersionSpec spec = null;
            for (int i = 0; i < SpecsL.Length; i++)
            {
                int ccBits = SpecsL[i].Version <= 9 ? 8 : 16;
                int totalBits = 4 + ccBits + payload.Length * 8;
                if (totalBits <= SpecsL[i].TotalDataCodewords * 8)
                {
                    spec = SpecsL[i];
                    break;
                }
            }
            if (spec == null)
            {
                throw new InvalidOperationException("Pairing URI exceeds QR version 12 capacity.");
            }

            List<bool> bits = new List<bool>(spec.TotalDataCodewords * 8);
            AppendBits(bits, 0x4, 4); // Byte mode
            int countBits = spec.Version <= 9 ? 8 : 16;
            AppendBits(bits, payload.Length, countBits);
            for (int i = 0; i < payload.Length; i++)
            {
                AppendBits(bits, payload[i], 8);
            }
            int maxBits = spec.TotalDataCodewords * 8;
            int term = Math.Min(4, maxBits - bits.Count);
            AppendBits(bits, 0, term);
            while ((bits.Count % 8) != 0) bits.Add(false);

            byte[] dataCw = new byte[spec.TotalDataCodewords];
            int idxCw = 0;
            for (int i = 0; i < bits.Count; i += 8)
            {
                byte b = 0;
                for (int j = 0; j < 8; j++)
                {
                    b = (byte)((b << 1) | (bits[i + j] ? 1 : 0));
                }
                dataCw[idxCw++] = b;
            }
            bool togglePad = true;
            while (idxCw < spec.TotalDataCodewords)
            {
                dataCw[idxCw++] = togglePad ? (byte)0xEC : (byte)0x11;
                togglePad = !togglePad;
            }

            // Split blocks & compute RS EC
            List<byte[]> dataBlocks = new List<byte[]>();
            List<byte[]> ecBlocks = new List<byte[]>();
            int offset = 0;
            for (int i = 0; i < spec.Group1Blocks; i++)
            {
                byte[] blk = new byte[spec.Group1Data];
                Buffer.BlockCopy(dataCw, offset, blk, 0, spec.Group1Data);
                offset += spec.Group1Data;
                dataBlocks.Add(blk);
                ecBlocks.Add(ComputeRsRemainder(blk, spec.EcPerBlock));
            }
            for (int i = 0; i < spec.Group2Blocks; i++)
            {
                byte[] blk = new byte[spec.Group2Data];
                Buffer.BlockCopy(dataCw, offset, blk, 0, spec.Group2Data);
                offset += spec.Group2Data;
                dataBlocks.Add(blk);
                ecBlocks.Add(ComputeRsRemainder(blk, spec.EcPerBlock));
            }

            // Interleave
            List<byte> allCw = new List<byte>(spec.TotalDataCodewords + ecBlocks.Count * spec.EcPerBlock);
            int maxDataLen = Math.Max(spec.Group1Data, spec.Group2Data);
            for (int i = 0; i < maxDataLen; i++)
            {
                for (int b = 0; b < dataBlocks.Count; b++)
                {
                    if (i < dataBlocks[b].Length) allCw.Add(dataBlocks[b][i]);
                }
            }
            for (int i = 0; i < spec.EcPerBlock; i++)
            {
                for (int b = 0; b < ecBlocks.Count; b++)
                {
                    allCw.Add(ecBlocks[b][i]);
                }
            }

            int size = 17 + spec.Version * 4;
            bool[,] isFunc = new bool[size, size];
            bool[,] modules = new bool[size, size];

            PlaceFinder(modules, isFunc, 0, 0, size);
            PlaceFinder(modules, isFunc, size - 7, 0, size);
            PlaceFinder(modules, isFunc, 0, size - 7, size);

            // Timing patterns
            for (int i = 8; i < size - 8; i++)
            {
                bool v = (i % 2) == 0;
                modules[6, i] = v; isFunc[6, i] = true;
                modules[i, 6] = v; isFunc[i, 6] = true;
            }

            // Alignment patterns
            int[] al = spec.Alignment;
            for (int i = 0; i < al.Length; i++)
            {
                for (int j = 0; j < al.Length; j++)
                {
                    int r = al[i];
                    int c = al[j];
                    if ((r <= 8 && c <= 8) || (r <= 8 && c >= size - 9) || (r >= size - 9 && c <= 8)) continue;
                    PlaceAlignment(modules, isFunc, r, c);
                }
            }

            // Reserve format info + dark module
            for (int i = 0; i < 9; i++)
            {
                isFunc[8, i] = true;
                isFunc[i, 8] = true;
            }
            for (int i = size - 8; i < size; i++)
            {
                isFunc[8, i] = true;
                isFunc[i, 8] = true;
            }
            modules[size - 8, 8] = true;
            isFunc[size - 8, 8] = true;

            // Reserve & write version info if version >= 7
            if (spec.Version >= 7)
            {
                int vInfo = ComputeVersionInfo(spec.Version);
                for (int i = 0; i < 18; i++)
                {
                    bool bit = ((vInfo >> i) & 1) != 0;
                    int r = i / 3;
                    int c = size - 11 + (i % 3);
                    modules[r, c] = bit; isFunc[r, c] = true;
                    modules[c, r] = bit; isFunc[c, r] = true;
                }
            }

            // Place data bits in zig-zag order
            int bitIdx = 0;
            int totalCodeBits = allCw.Count * 8;
            bool upward = true;
            for (int col = size - 1; col >= 1; col -= 2)
            {
                if (col == 6) col = 5;
                for (int step = 0; step < size; step++)
                {
                    int row = upward ? (size - 1 - step) : step;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int c = col - dx;
                        if (isFunc[row, c]) continue;
                        bool dark = false;
                        if (bitIdx < totalCodeBits)
                        {
                            dark = ((allCw[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                            bitIdx++;
                        }
                        modules[row, c] = dark;
                    }
                }
                upward = !upward;
            }

            // Pick best mask 0..7
            int bestMask = 0;
            int bestScore = int.MaxValue;
            bool[,] bestMat = null;
            for (int mask = 0; mask < 8; mask++)
            {
                bool[,] cand = (bool[,])modules.Clone();
                for (int r = 0; r < size; r++)
                {
                    for (int c = 0; c < size; c++)
                    {
                        if (!isFunc[r, c] && MaskCondition(mask, r, c))
                        {
                            cand[r, c] = !cand[r, c];
                        }
                    }
                }
                WriteFormatBits(cand, size, 1, mask); // ECC L = 01
                int score = ComputePenalty(cand, size);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestMask = mask;
                    bestMat = cand;
                }
            }
            return bestMat;
        }

        private static void AppendBits(List<bool> bits, int val, int len)
        {
            for (int i = len - 1; i >= 0; i--)
            {
                bits.Add(((val >> i) & 1) != 0);
            }
        }

        private static void PlaceFinder(bool[,] m, bool[,] f, int row, int col, int size)
        {
            for (int dr = -1; dr <= 7; dr++)
            {
                for (int dc = -1; dc <= 7; dc++)
                {
                    int r = row + dr;
                    int c = col + dc;
                    if (r < 0 || r >= size || c < 0 || c >= size) continue;
                    bool inOuter = dr >= 0 && dr <= 6 && dc >= 0 && dc <= 6;
                    bool dark = inOuter && (dr == 0 || dr == 6 || dc == 0 || dc == 6 || (dr >= 2 && dr <= 4 && dc >= 2 && dc <= 4));
                    m[r, c] = dark;
                    f[r, c] = true;
                }
            }
        }

        private static void PlaceAlignment(bool[,] m, bool[,] f, int centerR, int centerC)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    bool dark = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                    m[centerR + dr, centerC + dc] = dark;
                    f[centerR + dr, centerC + dc] = true;
                }
            }
        }

        private static bool MaskCondition(int mask, int r, int c)
        {
            switch (mask)
            {
                case 0: return ((r + c) % 2) == 0;
                case 1: return (r % 2) == 0;
                case 2: return (c % 3) == 0;
                case 3: return ((r + c) % 3) == 0;
                case 4: return (((r / 2) + (c / 3)) % 2) == 0;
                case 5: return ((r * c) % 2 + (r * c) % 3) == 0;
                case 6: return ((((r * c) % 2) + ((r * c) % 3)) % 2) == 0;
                case 7: return ((((r + c) % 2) + ((r * c) % 3)) % 2) == 0;
                default: return false;
            }
        }

        private static int ComputeFormatBits(int eccBits, int mask)
        {
            int data = (eccBits << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++)
            {
                rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
            }
            return ((data << 10) | rem) ^ 0x5412;
        }

        private static int ComputeVersionInfo(int version)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ (((rem >> 11) & 1) * 0x1F25);
            }
            return (version << 12) | rem;
        }

        private static void WriteFormatBits(bool[,] m, int size, int eccBits, int mask)
        {
            int fmt = ComputeFormatBits(eccBits, mask);
            for (int i = 0; i <= 5; i++) m[8, i] = ((fmt >> i) & 1) != 0;
            m[8, 7] = ((fmt >> 6) & 1) != 0;
            m[8, 8] = ((fmt >> 7) & 1) != 0;
            m[7, 8] = ((fmt >> 8) & 1) != 0;
            for (int i = 9; i < 15; i++) m[14 - i, 8] = ((fmt >> i) & 1) != 0;

            for (int i = 0; i < 8; i++) m[size - 1 - i, 8] = ((fmt >> i) & 1) != 0;
            for (int i = 8; i < 15; i++) m[8, size - 15 + i] = ((fmt >> i) & 1) != 0;
            m[size - 8, 8] = true;
        }

        private static int ComputePenalty(bool[,] m, int size)
        {
            int penalty = 0;
            // Rule 1: adjacent modules
            for (int r = 0; r < size; r++)
            {
                int run = 1;
                for (int c = 1; c < size; c++)
                {
                    if (m[r, c] == m[r, c - 1])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty += 1;
                    }
                    else run = 1;
                }
            }
            for (int c = 0; c < size; c++)
            {
                int run = 1;
                for (int r = 1; r < size; r++)
                {
                    if (m[r, c] == m[r - 1, c])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty += 1;
                    }
                    else run = 1;
                }
            }
            // Rule 2: 2x2 blocks
            for (int r = 0; r < size - 1; r++)
            {
                for (int c = 0; c < size - 1; c++)
                {
                    bool v = m[r, c];
                    if (m[r, c + 1] == v && m[r + 1, c] == v && m[r + 1, c + 1] == v) penalty += 3;
                }
            }
            // Rule 4: balance
            int dark = 0;
            for (int r = 0; r < size; r++)
                for (int c = 0; c < size; c++)
                    if (m[r, c]) dark++;
            int total = size * size;
            int pct = (dark * 100) / total;
            penalty += (Math.Abs(pct - 50) / 5) * 10;
            return penalty;
        }

        public static BitmapSource RenderToBitmapSource(string text, int scale)
        {
            bool[,] mat = EncodeMatrix(text);
            int n = mat.GetLength(0);
            int quiet = 4;
            int modules = n + quiet * 2;
            int px = modules * scale;
            int stride = px * 4;
            byte[] pixels = new byte[stride * px];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 1] = 255;
                pixels[i + 2] = 255;
                pixels[i + 3] = 255;
            }
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    if (!mat[r, c]) continue;
                    int y0 = (r + quiet) * scale;
                    int x0 = (c + quiet) * scale;
                    for (int dy = 0; dy < scale; dy++)
                    {
                        int rowOff = (y0 + dy) * stride;
                        for (int dx = 0; dx < scale; dx++)
                        {
                            int off = rowOff + (x0 + dx) * 4;
                            pixels[off] = 15;
                            pixels[off + 1] = 23;
                            pixels[off + 2] = 42;
                            pixels[off + 3] = 255;
                        }
                    }
                }
            }
            BitmapSource bmp = BitmapSource.Create(px, px, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bmp.Freeze();
            return bmp;
        }
    }
}
