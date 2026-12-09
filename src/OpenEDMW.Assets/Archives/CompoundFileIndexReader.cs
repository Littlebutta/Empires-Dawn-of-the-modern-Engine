using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenEDMW.Assets.Archives;

/// <summary>
/// Reads the directory of an <c>.ssa</c> file stored as an OLE compound file (structured storage),
/// following the public [MS-CFB] layout. Each stream becomes one entry; nested storages become
/// path segments.
/// <para>
/// The game adds one twist: the root holds a small stream named <c>junk</c>, and every other
/// stream starts with a copy of its bytes ahead of the real payload. That prefix is detected
/// and skipped so entries expose only the payload.
/// </para>
/// </summary>
internal static class CompoundFileIndexReader
{
    private const int HeaderSize = 512;
    private const int DirectoryEntrySize = 128;
    private const int HeaderDifatCount = 109;
    private const uint MaxRegularSector = 0xFFFFFFFA;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint NoStream = 0xFFFFFFFF;
    private const byte TypeStorage = 1;
    private const byte TypeStream = 2;
    private const byte TypeRoot = 5;
    private const string PrefixStreamName = "junk";
    private const int MaxPrefixLength = 256;

    public static ReadOnlySpan<byte> Magic => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    public static List<SsaEntry> Read(SafeFileHandle handle, long fileLength, string archiveName, out byte[] streamPrefix)
    {
        var reader = new Reader(handle, fileLength, archiveName);
        List<SsaEntry> entries = reader.ReadEntries();
        streamPrefix = StripStreamPrefix(handle, entries);
        return entries;
    }

    private static byte[] StripStreamPrefix(SafeFileHandle handle, List<SsaEntry> entries)
    {
        int prefixIndex = entries.FindIndex(
            e => string.Equals(e.RawName, PrefixStreamName, StringComparison.OrdinalIgnoreCase));
        if (prefixIndex < 0)
        {
            return [];
        }

        SsaEntry prefixEntry = entries[prefixIndex];
        if (prefixEntry.Length is <= 0 or > MaxPrefixLength)
        {
            return [];
        }

        byte[] prefix = ReadHead(handle, prefixEntry, (int)prefixEntry.Length);
        entries.RemoveAt(prefixIndex);

        byte[] head = new byte[prefix.Length];
        for (int i = 0; i < entries.Count; i++)
        {
            SsaEntry entry = entries[i];
            if (entry.Length < prefix.Length)
            {
                continue;
            }

            using var stream = new SegmentedFileStream(handle, entry.Segments);
            stream.ReadExactly(head);
            if (head.AsSpan().SequenceEqual(prefix))
            {
                entries[i] = new SsaEntry(
                    entry.RawName,
                    ArchiveIo.Skip(entry.Segments, prefix.Length),
                    entry.Length - prefix.Length);
            }
        }

        return prefix;
    }

    private static byte[] ReadHead(SafeFileHandle handle, SsaEntry entry, int count)
    {
        byte[] buffer = new byte[count];
        using var stream = new SegmentedFileStream(handle, entry.Segments);
        stream.ReadExactly(buffer);
        return buffer;
    }

    private readonly record struct DirectoryEntry(
        string Name, byte Type, uint Left, uint Right, uint Child, uint StartSector, long Size);

    private sealed class Reader
    {
        private readonly SafeFileHandle _handle;
        private readonly long _fileLength;
        private readonly string _archiveName;
        private int _sectorShift;
        private int _sectorSize;
        private int _miniSectorShift;
        private uint _miniStreamCutoff;
        private uint[] _fat = [];
        private uint[] _miniFat = [];
        private List<uint> _rootSectors = [];

        public Reader(SafeFileHandle handle, long fileLength, string archiveName)
        {
            _handle = handle;
            _fileLength = fileLength;
            _archiveName = archiveName;
        }

        public List<SsaEntry> ReadEntries()
        {
            byte[] header = new byte[HeaderSize];
            if (_fileLength < HeaderSize || !ArchiveIo.TryReadExactly(_handle, header, 0))
            {
                throw Corrupt("file is too short to hold a compound file header");
            }

            if (!header.AsSpan(0, 8).SequenceEqual(Magic))
            {
                throw Corrupt("missing compound file signature");
            }

            ushort major = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x1A));
            ushort byteOrder = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x1C));
            _sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x1E));
            _miniSectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x20));

            bool knownVersion = (major == 3 && _sectorShift == 9) || (major == 4 && _sectorShift == 12);
            if (byteOrder != 0xFFFE || !knownVersion || _miniSectorShift is < 1 || _miniSectorShift >= _sectorShift)
            {
                throw Corrupt($"unsupported compound file header (version {major}, sector shift {_sectorShift})");
            }

            _sectorSize = 1 << _sectorShift;

            uint fatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x2C));
            uint firstDirectorySector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x30));
            _miniStreamCutoff = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x38));
            uint firstMiniFatSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x3C));
            uint firstDifatSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x44));

            _fat = LoadFat(header, fatSectorCount, firstDifatSector);
            _miniFat = LoadSectorTable(firstMiniFatSector);

            DirectoryEntry[] directory = LoadDirectory(firstDirectorySector);
            if (directory.Length == 0 || directory[0].Type != TypeRoot)
            {
                throw Corrupt("directory has no root entry");
            }

            // The root entry's stream is the container for all mini (small) streams.
            _rootSectors = directory[0].StartSector <= MaxRegularSector
                ? FollowChain(_fat, directory[0].StartSector)
                : [];

            return WalkDirectory(directory);
        }

        private uint[] LoadFat(byte[] header, uint fatSectorCount, uint firstDifatSector)
        {
            long maxSectors = (_fileLength >> _sectorShift) + 1;
            if (fatSectorCount > maxSectors)
            {
                throw Corrupt("FAT sector count is larger than the file");
            }

            var fatSectors = new List<uint>((int)fatSectorCount);
            for (int i = 0; i < HeaderDifatCount && fatSectors.Count < fatSectorCount; i++)
            {
                uint sector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x4C + (i * 4)));
                if (sector <= MaxRegularSector)
                {
                    fatSectors.Add(sector);
                }
            }

            // Large files continue the list of FAT sectors in a chain of DIFAT sectors.
            byte[] sectorBuffer = new byte[_sectorSize];
            int entriesPerDifat = (_sectorSize / 4) - 1;
            uint difat = firstDifatSector;
            long guard = maxSectors;

            while (difat <= MaxRegularSector && fatSectors.Count < fatSectorCount)
            {
                if (guard-- <= 0)
                {
                    throw Corrupt("DIFAT chain loops");
                }

                ReadSector(difat, sectorBuffer);
                for (int i = 0; i < entriesPerDifat && fatSectors.Count < fatSectorCount; i++)
                {
                    uint sector = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(i * 4));
                    if (sector <= MaxRegularSector)
                    {
                        fatSectors.Add(sector);
                    }
                }

                difat = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(entriesPerDifat * 4));
            }

            return ReadSectorsAsTable(fatSectors);
        }

        private uint[] LoadSectorTable(uint firstSector)
        {
            return firstSector <= MaxRegularSector ? ReadSectorsAsTable(FollowChain(_fat, firstSector)) : [];
        }

        private uint[] ReadSectorsAsTable(List<uint> sectors)
        {
            int entriesPerSector = _sectorSize / 4;
            uint[] table = new uint[(long)sectors.Count * entriesPerSector];
            byte[] sectorBuffer = new byte[_sectorSize];

            for (int s = 0; s < sectors.Count; s++)
            {
                ReadSector(sectors[s], sectorBuffer);
                int baseIndex = s * entriesPerSector;
                for (int i = 0; i < entriesPerSector; i++)
                {
                    table[baseIndex + i] = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(i * 4));
                }
            }

            return table;
        }

        private DirectoryEntry[] LoadDirectory(uint firstSector)
        {
            List<uint> sectors = FollowChain(_fat, firstSector);
            int entriesPerSector = _sectorSize / DirectoryEntrySize;
            var entries = new DirectoryEntry[sectors.Count * entriesPerSector];
            byte[] sectorBuffer = new byte[_sectorSize];
            bool smallSizes = _sectorShift == 9;

            for (int s = 0; s < sectors.Count; s++)
            {
                ReadSector(sectors[s], sectorBuffer);
                for (int i = 0; i < entriesPerSector; i++)
                {
                    ReadOnlySpan<byte> raw = sectorBuffer.AsSpan(i * DirectoryEntrySize, DirectoryEntrySize);

                    // Name length is in bytes and counts the UTF-16 terminator.
                    int nameBytes = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(raw[0x40..]) - 2, 0, 62);
                    string name = Encoding.Unicode.GetString(raw[..(nameBytes & ~1)]);

                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(raw[0x78..]);
                    if (smallSizes)
                    {
                        // Version 3 files only define the low 32 bits of the size field.
                        size &= 0xFFFFFFFF;
                    }

                    entries[(s * entriesPerSector) + i] = new DirectoryEntry(
                        name,
                        raw[0x42],
                        BinaryPrimitives.ReadUInt32LittleEndian(raw[0x44..]),
                        BinaryPrimitives.ReadUInt32LittleEndian(raw[0x48..]),
                        BinaryPrimitives.ReadUInt32LittleEndian(raw[0x4C..]),
                        BinaryPrimitives.ReadUInt32LittleEndian(raw[0x74..]),
                        (long)Math.Min(size, long.MaxValue));
                }
            }

            return entries;
        }

        private List<SsaEntry> WalkDirectory(DirectoryEntry[] directory)
        {
            // Siblings form a binary tree (left/right); a storage points at its children's tree.
            var found = new List<(uint Id, SsaEntry Entry)>();
            var visited = new bool[directory.Length];
            var pending = new Stack<(uint Id, string Prefix)>();
            Push(directory[0].Child, string.Empty);

            while (pending.Count > 0)
            {
                (uint id, string prefix) = pending.Pop();
                DirectoryEntry entry = directory[id];

                Push(entry.Left, prefix);
                Push(entry.Right, prefix);

                if (entry.Type == TypeStorage)
                {
                    Push(entry.Child, prefix + entry.Name + "\\");
                }
                else if (entry.Type == TypeStream)
                {
                    string name = prefix + entry.Name;
                    found.Add((id, new SsaEntry(name, LocateStream(entry, name), entry.Size)));
                }
            }

            found.Sort((a, b) => a.Id.CompareTo(b.Id));
            return found.ConvertAll(f => f.Entry);

            void Push(uint id, string prefix)
            {
                if (id == NoStream)
                {
                    return;
                }

                if (id >= directory.Length)
                {
                    throw Corrupt($"directory entry id {id} is out of range");
                }

                if (!visited[id])
                {
                    visited[id] = true;
                    pending.Push((id, prefix));
                }
            }
        }

        private FileSegment[] LocateStream(DirectoryEntry entry, string name)
        {
            if (entry.Size == 0)
            {
                return [];
            }

            var segments = new List<FileSegment>();

            if (entry.Size < _miniStreamCutoff)
            {
                int miniSize = 1 << _miniSectorShift;
                foreach (uint miniSector in FollowChain(_miniFat, entry.StartSector))
                {
                    long offsetInMiniStream = (long)miniSector << _miniSectorShift;
                    long rootIndex = offsetInMiniStream >> _sectorShift;
                    if (rootIndex >= _rootSectors.Count)
                    {
                        throw Corrupt($"stream '{name}' points outside the mini stream");
                    }

                    long offset = SectorOffset(_rootSectors[(int)rootIndex]) + (offsetInMiniStream & (_sectorSize - 1));
                    Append(segments, offset, miniSize);
                }
            }
            else
            {
                foreach (uint sector in FollowChain(_fat, entry.StartSector))
                {
                    Append(segments, SectorOffset(sector), _sectorSize);
                }
            }

            FileSegment[] trimmed = ArchiveIo.Take(segments.ToArray(), entry.Size);

            long available = 0;
            foreach (FileSegment segment in trimmed)
            {
                if (segment.Offset + segment.Length > _fileLength)
                {
                    throw Corrupt($"stream '{name}' runs past the end of the file");
                }

                available += segment.Length;
            }

            if (available != entry.Size)
            {
                throw Corrupt($"stream '{name}' is shorter than its recorded size");
            }

            return trimmed;
        }

        private static void Append(List<FileSegment> segments, long offset, long length)
        {
            if (segments.Count > 0)
            {
                FileSegment last = segments[^1];
                if (last.Offset + last.Length == offset)
                {
                    segments[^1] = new FileSegment(last.Offset, last.Length + length);
                    return;
                }
            }

            segments.Add(new FileSegment(offset, length));
        }

        private List<uint> FollowChain(uint[] table, uint first)
        {
            var chain = new List<uint>();
            uint current = first;

            while (current != EndOfChain)
            {
                if (current >= table.Length || chain.Count > table.Length)
                {
                    throw Corrupt("sector chain is broken or loops");
                }

                chain.Add(current);
                current = table[current];
            }

            return chain;
        }

        private long SectorOffset(uint sector) => ((long)sector + 1) << _sectorShift;

        private void ReadSector(uint sector, byte[] buffer)
        {
            if (!ArchiveIo.TryReadExactly(_handle, buffer, SectorOffset(sector)))
            {
                throw Corrupt($"sector {sector} lies past the end of the file");
            }
        }

        private SsaFormatException Corrupt(string detail) => new($"{_archiveName}: {detail}.");
    }
}
