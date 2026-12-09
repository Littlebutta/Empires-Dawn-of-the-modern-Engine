namespace OpenEDMW.Assets.Archives;

/// <summary>
/// Decoder for the PKWARE Data Compression Library "implode" stream used by packed archive
/// entries. The bit layout and code tables follow the published description of the format
/// (as documented by Ben Rudiak-Gould and implemented in Mark Adler's public <c>blast</c> decoder).
/// </summary>
internal static class PkwareExplode
{
    private const int MaxBits = 13;
    private const int EndOfStreamLength = 519;

    // Code lengths, run-length packed: low nibble is the bit length, high nibble + 1 the repeat count.
    private static readonly byte[] LiteralLengths =
    [
        11, 124, 8, 7, 28, 7, 188, 13, 76, 4, 10, 8, 12, 10, 12, 10, 8, 23, 8,
        9, 7, 6, 7, 8, 7, 6, 55, 8, 23, 24, 12, 11, 7, 9, 11, 12, 6, 7, 22, 5,
        7, 24, 6, 11, 9, 6, 7, 22, 7, 11, 38, 7, 9, 8, 25, 11, 8, 11, 9, 12,
        8, 12, 5, 38, 5, 38, 5, 11, 7, 5, 6, 21, 6, 10, 53, 8, 7, 24, 10, 27,
        44, 253, 253, 253, 252, 252, 252, 13, 12, 45, 12, 45, 12, 61, 12, 45,
        44, 173,
    ];

    private static readonly byte[] LengthLengths = [2, 35, 36, 53, 38, 23];
    private static readonly byte[] DistanceLengths = [2, 20, 53, 230, 247, 151, 248];

    private static readonly short[] LengthBase = [3, 2, 4, 5, 6, 7, 8, 9, 10, 12, 16, 24, 40, 72, 136, 264];
    private static readonly byte[] LengthExtraBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];

    private static readonly HuffmanTable LiteralCode = new(LiteralLengths, 256);
    private static readonly HuffmanTable LengthCode = new(LengthLengths, 16);
    private static readonly HuffmanTable DistanceCode = new(DistanceLengths, 64);

    /// <summary>
    /// Expands <paramref name="input"/> into <paramref name="output"/> and returns the number of bytes written.
    /// </summary>
    /// <exception cref="InvalidDataException">The stream is damaged or does not fit the output buffer.</exception>
    public static int Decompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        var bits = new BitReader(input);

        int codedLiterals = bits.Read(8);
        int dictionaryBits = bits.Read(8);
        if (codedLiterals > 1 || dictionaryBits is < 4 or > 6)
        {
            throw new InvalidDataException("Packed entry has an invalid implode header.");
        }

        int written = 0;

        while (true)
        {
            if (bits.Read(1) == 0)
            {
                int literal = codedLiterals == 1 ? bits.Decode(LiteralCode) : bits.Read(8);
                if (written == output.Length)
                {
                    throw new InvalidDataException("Packed entry is larger than its recorded size.");
                }

                output[written++] = (byte)literal;
                continue;
            }

            int symbol = bits.Decode(LengthCode);
            int length = LengthBase[symbol] + bits.Read(LengthExtraBits[symbol]);
            if (length == EndOfStreamLength)
            {
                return written;
            }

            // Two-byte matches carry only two low distance bits.
            int lowBits = length == 2 ? 2 : dictionaryBits;
            int distance = (bits.Decode(DistanceCode) << lowBits) + bits.Read(lowBits) + 1;

            if (distance > written)
            {
                throw new InvalidDataException("Packed entry refers to data before the start of the output.");
            }

            if (length > output.Length - written)
            {
                throw new InvalidDataException("Packed entry is larger than its recorded size.");
            }

            // Matches may overlap their own output, so copy forward one byte at a time.
            int source = written - distance;
            for (int i = 0; i < length; i++)
            {
                output[written++] = output[source++];
            }
        }
    }

    private sealed class HuffmanTable
    {
        public readonly short[] Count = new short[MaxBits + 1];
        public readonly short[] Symbol;

        public HuffmanTable(byte[] packedLengths, int symbolCount)
        {
            Symbol = new short[symbolCount];
            var lengths = new byte[symbolCount];

            int next = 0;
            foreach (byte packed in packedLengths)
            {
                int repeat = (packed >> 4) + 1;
                byte length = (byte)(packed & 15);
                for (int i = 0; i < repeat; i++)
                {
                    lengths[next++] = length;
                }
            }

            foreach (byte length in lengths)
            {
                Count[length]++;
            }

            var offsets = new short[MaxBits + 1];
            for (int length = 1; length < MaxBits; length++)
            {
                offsets[length + 1] = (short)(offsets[length] + Count[length]);
            }

            for (short symbol = 0; symbol < symbolCount; symbol++)
            {
                if (lengths[symbol] != 0)
                {
                    Symbol[offsets[lengths[symbol]]++] = symbol;
                }
            }
        }
    }

    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> _input;
        private int _position;
        private int _buffer;
        private int _count;

        public BitReader(ReadOnlySpan<byte> input)
        {
            _input = input;
            _position = 0;
            _buffer = 0;
            _count = 0;
        }

        /// <summary>Reads <paramref name="need"/> bits (0 to 8), least significant bit first.</summary>
        public int Read(int need)
        {
            int value = _buffer;
            while (_count < need)
            {
                if (_position == _input.Length)
                {
                    throw new InvalidDataException("Packed entry ends before its end marker.");
                }

                value |= _input[_position++] << _count;
                _count += 8;
            }

            _buffer = value >> need;
            _count -= need;
            return value & ((1 << need) - 1);
        }

        /// <summary>Decodes one canonical Huffman symbol. Code bits are stored inverted.</summary>
        public int Decode(HuffmanTable table)
        {
            int code = 0;
            int first = 0;
            int index = 0;

            for (int length = 1; length <= MaxBits; length++)
            {
                code |= Read(1) ^ 1;
                int count = table.Count[length];
                if (code < first + count)
                {
                    return table.Symbol[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("Packed entry contains an invalid code.");
        }
    }
}
