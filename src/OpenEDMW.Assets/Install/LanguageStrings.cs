using System.Buffers.Binary;
using System.Text;

namespace OpenEDMW.Assets.Install;

/// <summary>
/// The game's text. It is stored as Windows string resources in <c>Language.dll</c> (menus,
/// messages) and <c>Language2.dll</c> (unit and technology names) next to the executable.
/// The files are read as data; nothing in them is run.
/// </summary>
public sealed class LanguageStrings
{
    private const int ResourceDirectoryIndex = 2;
    private const int StringResourceType = 6;
    private const int StringsPerBlock = 16;

    private readonly Dictionary<int, string> _strings;

    private LanguageStrings(Dictionary<int, string> strings)
    {
        _strings = strings;
    }

    /// <summary>Number of strings.</summary>
    public int Count => _strings.Count;

    /// <summary>An empty set, for when the language files are missing.</summary>
    public static LanguageStrings Empty { get; } = new(new Dictionary<int, string>());

    /// <summary>The string with a number, or null.</summary>
    public string? Find(int id) => _strings.TryGetValue(id, out string? value) ? value : null;

    /// <summary>
    /// The string with a number without the game's formatting codes (a slash, the letter f and one
    /// more letter, for example "/fb" for bold), or <paramref name="fallback"/> when there is none.
    /// </summary>
    public string Text(int id, string fallback = "")
    {
        return _strings.TryGetValue(id, out string? value) ? StripCodes(value) : fallback;
    }

    /// <summary>Reads <c>Language.dll</c> and <c>Language2.dll</c> from an install folder; missing files are skipped.</summary>
    public static LanguageStrings Load(string installRoot)
    {
        var strings = new Dictionary<int, string>();
        foreach (string name in new[] { "Language.dll", "Language2.dll" })
        {
            string path = Path.Combine(installRoot, name);
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                ReadInto(File.ReadAllBytes(path), strings);
            }
            catch (InvalidDataException)
            {
                // A damaged language file leaves the menus with their fallback text.
            }
        }

        return new LanguageStrings(strings);
    }

    /// <summary>Reads the string resources of one Windows module.</summary>
    /// <exception cref="InvalidDataException">The data is not a Windows module with resources.</exception>
    public static LanguageStrings Read(ReadOnlySpan<byte> module)
    {
        var strings = new Dictionary<int, string>();
        ReadInto(module, strings);
        return new LanguageStrings(strings);
    }

    /// <summary>Removes formatting codes such as "/fb" and "/fd".</summary>
    public static string StripCodes(string text)
    {
        if (!text.Contains("/f", StringComparison.Ordinal))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '/' && i + 2 < text.Length && text[i + 1] == 'f' && char.IsLetter(text[i + 2]))
            {
                i += 2;
                continue;
            }

            builder.Append(text[i]);
        }

        return builder.ToString();
    }

    private static void ReadInto(ReadOnlySpan<byte> data, Dictionary<int, string> strings)
    {
        try
        {
            var module = new Module(data);
            int root = module.ResourceRoot;
            foreach ((int typeId, int typeOffset) in module.Entries(root))
            {
                if (typeId != StringResourceType || typeOffset >= 0)
                {
                    continue;
                }

                foreach ((int blockId, int blockOffset) in module.Entries(root + (typeOffset & 0x7FFFFFFF)))
                {
                    if (blockOffset >= 0)
                    {
                        continue;
                    }

                    foreach ((_, int languageOffset) in module.Entries(root + (blockOffset & 0x7FFFFFFF)))
                    {
                        if (languageOffset < 0)
                        {
                            continue;
                        }

                        ReadBlock(module, data, root + languageOffset, (blockId - 1) * StringsPerBlock, strings);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The language file is damaged.", exception);
        }
    }

    private static void ReadBlock(Module module, ReadOnlySpan<byte> data, int entry, int firstId, Dictionary<int, string> strings)
    {
        int position = module.FileOffset(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(entry, 4)));
        int end = position + BinaryPrimitives.ReadInt32LittleEndian(data.Slice(entry + 4, 4));
        for (int i = 0; i < StringsPerBlock && position + 2 <= end; i++)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(position, 2));
            position += 2;
            if (length > 0)
            {
                strings.TryAdd(firstId + i, Encoding.Unicode.GetString(data.Slice(position, length * 2)));
            }

            position += length * 2;
        }
    }

    /// <summary>Just enough of the Windows module layout to find the resource section.</summary>
    private readonly ref struct Module
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly int _sections;
        private readonly int _sectionCount;

        public Module(ReadOnlySpan<byte> data)
        {
            _data = data;
            if (data.Length < 0x40 || data[0] != (byte)'M' || data[1] != (byte)'Z')
            {
                throw new InvalidDataException("Not a Windows module.");
            }

            int header = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0x3C, 4));
            if (header < 0 || header + 24 > data.Length || !data.Slice(header, 4).SequenceEqual("PE\0\0"u8))
            {
                throw new InvalidDataException("Not a Windows module.");
            }

            _sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(header + 6, 2));
            int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(header + 20, 2));
            int optional = header + 24;
            bool is64 = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(optional, 2)) == 0x20B;
            int directories = optional + (is64 ? 112 : 96);
            _sections = optional + optionalSize;
            int resourceAddress = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(directories + (ResourceDirectoryIndex * 8), 4));
            if (resourceAddress == 0)
            {
                throw new InvalidDataException("The module has no resources.");
            }

            ResourceRoot = 0;
            ResourceRoot = FileOffset(resourceAddress);
        }

        public int ResourceRoot { get; }

        /// <summary>Turns an address inside the loaded module into a position in the file.</summary>
        public int FileOffset(int address)
        {
            for (int i = 0; i < _sectionCount; i++)
            {
                ReadOnlySpan<byte> section = _data.Slice(_sections + (i * 40), 40);
                int virtualSize = BinaryPrimitives.ReadInt32LittleEndian(section.Slice(8, 4));
                int virtualAddress = BinaryPrimitives.ReadInt32LittleEndian(section.Slice(12, 4));
                int rawSize = BinaryPrimitives.ReadInt32LittleEndian(section.Slice(16, 4));
                int rawOffset = BinaryPrimitives.ReadInt32LittleEndian(section.Slice(20, 4));
                if (address >= virtualAddress && address < virtualAddress + Math.Max(virtualSize, rawSize))
                {
                    return address - virtualAddress + rawOffset;
                }
            }

            throw new InvalidDataException("The language file is damaged.");
        }

        /// <summary>The id and offset pairs of one resource directory.</summary>
        public List<(int Id, int Offset)> Entries(int directory)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(directory + 12, 2))
                + BinaryPrimitives.ReadUInt16LittleEndian(_data.Slice(directory + 14, 2));
            var entries = new List<(int, int)>(count);
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> entry = _data.Slice(directory + 16 + (i * 8), 8);
                entries.Add((BinaryPrimitives.ReadInt32LittleEndian(entry), BinaryPrimitives.ReadInt32LittleEndian(entry[4..])));
            }

            return entries;
        }
    }
}
