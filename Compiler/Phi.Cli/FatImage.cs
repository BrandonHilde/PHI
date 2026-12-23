using System.Text;

namespace Phi.Cli
{
    /// <summary>
    /// Makes a FAT partition from a folder on the host (the program's rootfs), for the disk image
    /// of a 32-bit kernel: 16 MB unless asked for more (phi build --disk-mb). Up to 2047 MB it's
    /// FAT16, as it always was; past that, FAT32, up to what an IDE disk's 28-bit sector numbers
    /// reach. Names must be 8.3 (up to 8 characters, a dot, up to 3), as PHI's FAT driver doesn't
    /// read long names.
    /// </summary>
    public static class FatImage
    {
        public const int SectorSize = 512;

        /// <summary>Where the partition starts on the disk (1 MB in), and its size unless asked for another.</summary>
        public const int PartitionStart = 2048;
        public const int DefaultMegabytes = 16;
        public const int PartitionSectors = DefaultMegabytes * 2048;

        /// <summary>
        /// The sizes a partition can be: from 16 MB (FAT16 needs 4,085 clusters, and smaller
        /// would be FAT12's) to 2047 MB (65,524 clusters of 32 KB, FAT16's most), FAT16; and past
        /// that FAT32, to 128 GB less the megabyte before the partition (the IDE driver's 28-bit
        /// sector numbers' most).
        /// </summary>
        public const int MinMegabytes = 16, MaxMegabytes = 2047, MaxMegabytes32 = 131071;

        public const int ReservedSectors = 1;     // just the partition's boot sector (FAT16's)
        public const int Reserved32 = 32;         // FAT32's: its boot sector, FSInfo and their copies
        public const int FatCount = 2;
        public const int RootEntries = 512;

        const int EntrySize = 32;
        const int MostClusters = 65524;
        const int FewestClusters32 = 65525;

        const uint EndOfChain16 = 0xFFFF, EndOfChain32 = 0x0FFFFFFF;
        const byte AttrDirectory = 0x10, AttrArchive = 0x20, AttrVolumeLabel = 0x08;

        // ================================================================ where a partition is kept

        /// <summary>A partition's bytes, wherever they're kept: in memory (FAT16's), only what's written (a new FAT32 one), or in a file.</summary>
        public abstract class Space
        {
            public abstract long Length { get; }
            public abstract void Write(long at, ReadOnlySpan<byte> data);
            public abstract byte[] Read(long at, int count);
            /// <summary>Into stream from origin on: every byte, or only what's been written (the rest reads as 0s).</summary>
            public abstract void WriteTo(Stream stream, long origin);
        }

        public sealed class ArraySpace : Space
        {
            public readonly byte[] Bytes;
            public ArraySpace(byte[] bytes) { Bytes = bytes; }
            public override long Length => Bytes.Length;
            public override void Write(long at, ReadOnlySpan<byte> data) => data.CopyTo(Bytes.AsSpan((int)at));
            public override byte[] Read(long at, int count) => Bytes.AsSpan((int)at, count).ToArray();
            public override void WriteTo(Stream stream, long origin) { stream.Position = origin; stream.Write(Bytes); }
        }

        /// <summary>A new partition too big to hold: what's written, by where; the file it goes to is sparse.</summary>
        public sealed class SparseSpace : Space
        {
            readonly long length;
            readonly SortedDictionary<long, byte[]> written = new();
            public SparseSpace(long length) { this.length = length; }
            public override long Length => length;
            public override void Write(long at, ReadOnlySpan<byte> data)
            {
                // (each write is a cluster, a sector or a table: none overlaps another but by being the same place again)
                if (written.TryGetValue(at, out byte[]? old) && old.Length >= data.Length) data.CopyTo(old);
                else written[at] = data.ToArray();
            }
            public override byte[] Read(long at, int count)
            {
                var bytes = new byte[count];
                foreach (var (start, data) in written)
                {
                    long from = Math.Max(start, at), to = Math.Min(start + data.Length, at + count);
                    if (from < to) data.AsSpan((int)(from - start), (int)(to - from)).CopyTo(bytes.AsSpan((int)(from - at)));
                }
                return bytes;
            }
            public override void WriteTo(Stream stream, long origin)
            {
                foreach (var (start, data) in written)
                {
                    stream.Position = origin + start;
                    stream.Write(data);
                }
            }
        }

        /// <summary>A partition in a disk image's file, from origin on.</summary>
        public sealed class FileSpace : Space
        {
            readonly FileStream file;
            readonly long origin, length;
            public FileSpace(FileStream file, long origin, long length) { this.file = file; this.origin = origin; this.length = length; }
            public override long Length => length;
            public override void Write(long at, ReadOnlySpan<byte> data) { file.Position = origin + at; file.Write(data); }
            public override byte[] Read(long at, int count)
            {
                var bytes = new byte[count];
                file.Position = origin + at;
                file.ReadExactly(bytes);
                return bytes;
            }
            public override void WriteTo(Stream stream, long origin) => throw new NotSupportedException();
        }

        // ================================================================ a partition's shape

        /// <summary>
        /// A FAT partition's shape, as its boot sector says it: phi's own for a size (For), or what
        /// a kept disk has (Read), which may be another size, or made by another tool.
        /// </summary>
        public sealed record Layout(int Sectors, int SectorsPerCluster, int Reserved, int Fats, int SectorsPerFat, int Roots,
                                    bool Fat32 = false, int RootCluster = 0, int FsInfo = 0)
        {
            public int ClusterBytes => SectorsPerCluster * SectorSize;
            public int FatStart => Reserved;
            public int RootStart => FatStart + Fats * SectorsPerFat;
            public int RootSectors => (Roots * EntrySize + SectorSize - 1) / SectorSize;
            public int DataStart => RootStart + RootSectors;
            public int ClusterCount => (Sectors - DataStart) / SectorsPerCluster;
            public int Megabytes => (int)((long)Sectors * SectorSize / (1024 * 1024));
            public uint EndOfChain => Fat32 ? EndOfChain32 : EndOfChain16;

            /// <summary>
            /// phi's own for a partition of megabytes. FAT16 up to 2047 MB: 2 KB clusters (and
            /// twice, four times ... as big where FAT16's 65,524 clusters would be too few), 512
            /// root entries, two FATs. FAT32 past that: Windows' cluster sizes (4 KB to 8 GB, then 8,
            /// 16 and 32 KB), 32 reserved sectors, two FATs, the root folder at cluster 2.
            /// </summary>
            public static Layout For(int megabytes)
            {
                int sectors = megabytes * 2048;
                if (megabytes > MaxMegabytes)
                {
                    int per = megabytes <= 8192 ? 8 : megabytes <= 16384 ? 16 : megabytes <= 32768 ? 32 : 64;
                    // the FATs' size from the clusters there would be without them (a few more than there are)
                    int guess = (sectors - Reserved32) / per;
                    int fat = (int)(((long)(guess + 2) * 4 + SectorSize - 1) / SectorSize);
                    return new Layout(sectors, per, Reserved32, FatCount, fat, 0, Fat32: true, RootCluster: 2, FsInfo: 1);
                }
                int rootSectors = RootEntries * EntrySize / SectorSize;
                int perCluster = 4;
                while ((sectors - ReservedSectors - rootSectors) / perCluster > MostClusters) perCluster *= 2;
                int estimate = (sectors - ReservedSectors - rootSectors) / perCluster;
                int perFat = ((estimate + 2) * 2 + SectorSize - 1) / SectorSize;
                return new Layout(sectors, perCluster, ReservedSectors, FatCount, perFat, RootEntries);
            }

            /// <summary>What partition p's boot sector says, or null (why says why) if it isn't FAT16 or FAT32 as PHI reads it.</summary>
            public static Layout? Read(byte[] p, out string why) => Read(new ArraySpace(p), out why);

            public static Layout? Read(Space space, out string why)
            {
                why = "";
                byte[] p = space.Length >= SectorSize ? space.Read(0, SectorSize) : Array.Empty<byte>();
                if (p.Length < SectorSize || p[510] != 0x55 || p[511] != 0xAA) { why = "it has no FAT boot sector"; return null; }
                int bytesPerSector = BitConverter.ToUInt16(p, 0x0B);
                long sectors = BitConverter.ToUInt16(p, 0x13);
                if (sectors == 0) sectors = BitConverter.ToUInt32(p, 0x20);
                int perFat = BitConverter.ToUInt16(p, 0x16);
                bool fat32 = perFat == 0;
                if (fat32) perFat = (int)Math.Min(BitConverter.ToUInt32(p, 0x24), int.MaxValue);
                if (sectors > int.MaxValue || p[0x0D] == 0) { why = "its boot sector doesn't describe a FAT partition that fits it"; return null; }
                var layout = new Layout((int)sectors, p[0x0D], BitConverter.ToUInt16(p, 0x0E), p[0x10], perFat, BitConverter.ToUInt16(p, 0x11),
                                        fat32, fat32 ? (int)BitConverter.ToUInt32(p, 0x2C) : 0, fat32 ? BitConverter.ToUInt16(p, 0x30) : 0);
                bool fits = bytesPerSector == SectorSize && layout.Fats > 0 && layout.SectorsPerFat > 0 && layout.DataStart < sectors
                            && sectors * SectorSize <= space.Length;
                if (fits && fat32)
                    fits = layout.Roots == 0 && layout.ClusterCount >= FewestClusters32 && (long)layout.SectorsPerFat * SectorSize >= (layout.ClusterCount + 2L) * 4
                           && layout.RootCluster >= 2 && layout.RootCluster < layout.ClusterCount + 2;
                else if (fits)
                    fits = layout.ClusterCount >= 4085 && layout.ClusterCount <= MostClusters && layout.SectorsPerFat * SectorSize >= (layout.ClusterCount + 2) * 2;
                if (!fits)
                {
                    why = "its boot sector doesn't describe a FAT16 or FAT32 partition that fits it";
                    return null;
                }
                return layout;
            }
        }

        sealed class State
        {
            public readonly Layout L;
            public readonly Space Partition;
            public readonly uint[] Fat;
            public int NextCluster = 2;
            public readonly List<string> Errors = new();
            public Func<string, byte[]?>? CompileProgram;

            public State(Layout layout, Space partition)
            {
                L = layout;
                Partition = partition;
                Fat = new uint[layout.ClusterCount + 2];
            }
        }

        // ================================================================ a new partition

        /// <summary>A FAT16 partition's bytes (FAT32's is made with BuildPartition, as it's too big to hold).</summary>
        /// <param name="rootfs">The folder to copy in, or null for an empty file system.</param>
        /// <param name="compileProgram">Turns a .phi file into a user program, stored as NAME.BIN.</param>
        /// <param name="megabytes">The partition's size: MinMegabytes to MaxMegabytes.</param>
        public static byte[] Build(string? rootfs, List<string> errors, Func<string, byte[]?>? compileProgram = null, int megabytes = DefaultMegabytes) =>
            BuildPartition(rootfs, errors, compileProgram, megabytes) is ArraySpace array
                ? array.Bytes
                : throw new ArgumentException($"a partition of {megabytes} MB is FAT32: make it with BuildPartition");

        /// <summary>A partition of megabytes (FAT16, or FAT32 past 2047 MB) with rootfs's files in it.</summary>
        public static Space BuildPartition(string? rootfs, List<string> errors, Func<string, byte[]?>? compileProgram = null, int megabytes = DefaultMegabytes)
        {
            Layout layout = Layout.For(megabytes);
            Space space = layout.Fat32 ? new SparseSpace((long)layout.Sectors * SectorSize) : new ArraySpace(new byte[layout.Sectors * SectorSize]);
            State state = NewState(layout, space);
            state.CompileProgram = compileProgram;

            var root = new List<byte[]> { VolumeLabel() };
            if (rootfs != null) root.AddRange(DirectoryEntries(state, rootfs, parentCluster: 0));
            Finish(state, root, rootfs ?? "the root folder", errors);
            return space;
        }

        static State NewState(Layout layout, Space space, byte[]? bootSector = null)
        {
            var state = new State(layout, space);
            state.Fat[0] = layout.Fat32 ? 0x0FFFFFF8u : 0xFFF8u; // media descriptor: fixed disk
            state.Fat[1] = layout.EndOfChain;
            if (layout.Fat32)
            {
                // the root folder is a chain from cluster 2, which it has from the start
                state.Fat[layout.RootCluster] = layout.EndOfChain;
                state.NextCluster = layout.RootCluster + 1;
            }
            space.Write(0, bootSector ?? BootSector(layout));
            if (layout.Fat32 && bootSector == null)
                space.Write(6 * SectorSize, BootSector(layout));   // (its copy, where FAT32's says)
            return state;
        }

        /// <summary>Writes the root directory, the FATs, and FAT32's FSInfo.</summary>
        static void Finish(State state, List<byte[]> root, string rootName, List<string> errors)
        {
            Layout l = state.L;
            byte[] entries = root.SelectMany(e => e).ToArray();
            if (l.Fat32)
            {
                // the root folder grows as other folders do: more clusters on its chain if it needs them
                int clusters = Math.Max(1, (entries.Length + l.ClusterBytes - 1) / l.ClusterBytes);
                int last = l.RootCluster;
                for (int i = 1; i < clusters; i++)
                {
                    int more = AllocateChain(state, 1, rootName);
                    if (more == 0) break;
                    state.Fat[last] = (uint)more;
                    last = more;
                }
                WriteChain(state, l.RootCluster, entries.Length > 0 ? entries : new byte[l.ClusterBytes]);
            }
            else if (root.Count > l.Roots)
                state.Errors.Add($"{rootName} has {root.Count - 1} entries, but the root directory holds at most {l.Roots - 1}");
            else
                state.Partition.Write((long)l.RootStart * SectorSize, entries);

            WriteFats(state);
            if (l.Fat32) WriteFsInfo(state.Partition, l, state.Fat);
            errors.AddRange(state.Errors);
        }

        static void WriteFats(State state)
        {
            Layout l = state.L;
            int width = l.Fat32 ? 4 : 2;
            byte[] table = new byte[(long)l.SectorsPerFat * SectorSize < int.MaxValue ? l.SectorsPerFat * SectorSize : 0];
            for (int i = 0; i < state.Fat.Length && (i + 1) * width <= table.Length; i++)
                if (l.Fat32) BitConverter.GetBytes(state.Fat[i]).CopyTo(table, i * 4);
                else BitConverter.GetBytes((ushort)state.Fat[i]).CopyTo(table, i * 2);
            for (int copy = 0; copy < l.Fats; copy++)
                state.Partition.Write((long)(l.FatStart + copy * l.SectorsPerFat) * SectorSize, table);
        }

        /// <summary>FAT32's FSInfo (and its copy): how many clusters are free, and where to look for one.</summary>
        static void WriteFsInfo(Space p, Layout l, uint[] fat)
        {
            if (l.FsInfo == 0) return;
            uint free = 0, next = 0;
            for (int c = 2; c < fat.Length; c++)
                if (fat[c] == 0) { free++; if (next == 0) next = (uint)c; }
            byte[] info = new byte[SectorSize];
            BitConverter.GetBytes(0x41615252u).CopyTo(info, 0);
            BitConverter.GetBytes(0x61417272u).CopyTo(info, 484);
            BitConverter.GetBytes(free).CopyTo(info, 488);
            BitConverter.GetBytes(next == 0 ? 0xFFFFFFFFu : next).CopyTo(info, 492);
            info[510] = 0x55; info[511] = 0xAA;
            p.Write((long)l.FsInfo * SectorSize, info);
            p.Write((long)(l.FsInfo + 6) * SectorSize, info);
        }

        // ================================================================ keeping a disk

        /// <summary>A file or folder read back from a partition: its 32-byte entry, and its data or children.</summary>
        sealed class Item
        {
            public byte[] Entry = Array.Empty<byte>();
            public byte[] Data = Array.Empty<byte>();
            public List<Item>? Children;
            public string Name => Encoding.ASCII.GetString(Entry, 0, 11);
            public bool IsProgram => Children == null && Name.EndsWith("BIN");
        }

        const string Disagree = "the kept disk can't be brought up to date: its boot sector and its partition table say different things of it";

        /// <summary>
        /// The kept FAT16 partition with every program (NAME.BIN) taken from the new one: changed
        /// programs are replaced and new ones added, and everything else the kernel saved stays as
        /// it was. (A FAT32 one is brought up to date where it is: RefreshInPlace.)
        /// </summary>
        /// <param name="refreshed">gets the path of each program that was replaced or added</param>
        /// <remarks>
        /// The kept partition keeps its own size and shape (one made bigger by phi build --disk-mb,
        /// or by another tool, is read as its boot sector says), whatever size the new one is.
        /// </remarks>
        public static byte[] RefreshPrograms(byte[] kept, byte[] built, List<string> refreshed, List<string> errors) =>
            RefreshPrograms(new ArraySpace(kept), new ArraySpace(built), refreshed, errors);

        /// <summary>The same, of partitions wherever they are; nothing when errors say why it can't be.</summary>
        public static byte[] RefreshPrograms(Space kept, Space built, List<string> refreshed, List<string> errors)
        {
            Layout? keptLayout = Layout.Read(kept, out string why);
            Layout? builtLayout = Layout.Read(built, out string builtWhy);
            if (keptLayout == null || builtLayout == null || keptLayout.Fat32)
            {
                errors.Add(keptLayout == null ? $"the kept disk can't be brought up to date: {why}"
                           : builtLayout == null ? $"the new disk: {builtWhy}" : Disagree);
                return Array.Empty<byte>();
            }
            List<Item> root = ReadDirectory(kept, keptLayout, RootDirectory(kept, keptLayout));
            Merge(root, ReadDirectory(built, builtLayout, RootDirectory(built, builtLayout)), "", refreshed);

            var fresh = new ArraySpace(new byte[keptLayout.Sectors * SectorSize]);
            // (its own boot sector, as another tool may have written it: only phi's numbers matter to PHI)
            State state = NewState(keptLayout, fresh, kept.Read(0, SectorSize));
            List<byte[]> entries = WriteItems(state, root, parentCluster: 0);
            Finish(state, entries, "the kept disk", errors);
            return fresh.Bytes;
        }

        static void Merge(List<Item> kept, List<Item> built, string folder, List<string> refreshed)
        {
            foreach (Item item in built)
            {
                Item? old = kept.Find(k => k.Name == item.Name && (k.Children == null) == (item.Children == null));
                string path = folder + ShortToPath(item.Name);
                if (item.Children != null)
                {
                    // a new folder comes across only if it has programs in it
                    var children = old?.Children ?? new List<Item>();
                    int before = refreshed.Count;
                    Merge(children, item.Children, path + "/", refreshed);
                    if (old == null && refreshed.Count > before) kept.Add(new Item { Entry = item.Entry, Children = children });
                }
                else if (item.IsProgram && (old == null || !old.Data.AsSpan().SequenceEqual(item.Data)))
                {
                    if (old != null) kept[kept.IndexOf(old)] = item;
                    else kept.Add(item);
                    refreshed.Add(path);
                }
            }
        }

        static string ShortToPath(string name11)
        {
            string stem = name11[..8].TrimEnd(), ext = name11[8..].TrimEnd();
            return ext.Length == 0 ? stem : stem + "." + ext;
        }

        /// <summary>The root folder's entries: FAT16's fixed place, FAT32's chain.</summary>
        static byte[] RootDirectory(Space p, Layout l) => l.Fat32
            ? ReadChain(p, l, ReadFat(p, l), l.RootCluster, int.MaxValue)
            : p.Read((long)l.RootStart * SectorSize, l.Roots * EntrySize);

        /// <summary>The first copy of a partition's table.</summary>
        static uint[] ReadFat(Space p, Layout l)
        {
            byte[] table = p.Read((long)l.FatStart * SectorSize, (int)Math.Min((long)l.SectorsPerFat * SectorSize, (l.ClusterCount + 2L) * (l.Fat32 ? 4 : 2)));
            var fat = new uint[l.ClusterCount + 2];
            for (int i = 0; i < fat.Length && (i + 1) * (l.Fat32 ? 4 : 2) <= table.Length; i++)
                fat[i] = l.Fat32 ? BitConverter.ToUInt32(table, i * 4) & 0x0FFFFFFF : BitConverter.ToUInt16(table, i * 2);
            return fat;
        }

        static int EntryCluster(byte[] dir, int at, Layout l) =>
            BitConverter.ToUInt16(dir, at + 26) | (l.Fat32 ? BitConverter.ToUInt16(dir, at + 20) << 16 : 0);

        /// <summary>
        /// The items in a directory's entries (dir), whose data is in the partition p. A folder is gone into
        /// once: on a disk a kernel spoiled, one can be inside itself, and is empty there.
        /// </summary>
        static List<Item> ReadDirectory(Space p, Layout l, byte[] dir, uint[]? fat = null, HashSet<int>? been = null)
        {
            fat ??= ReadFat(p, l);
            been ??= l.Fat32 ? new HashSet<int> { l.RootCluster } : new HashSet<int>();
            var items = new List<Item>();
            for (int at = 0; at + EntrySize <= dir.Length; at += EntrySize)
            {
                if (dir[at] == 0x00) break;                     // the end of the directory
                byte attributes = dir[at + 11];
                if (dir[at] == 0xE5 || dir[at] == (byte)'.' || attributes == 0x0F) continue;  // deleted, . and .., long names

                var item = new Item { Entry = dir.AsSpan(at, EntrySize).ToArray() };
                int first = EntryCluster(dir, at, l);
                if ((attributes & AttrDirectory) != 0)
                    item.Children = been.Add(first) ? ReadDirectory(p, l, ReadChain(p, l, fat, first, int.MaxValue), fat, been) : new List<Item>();
                else if ((attributes & AttrVolumeLabel) == 0)
                    item.Data = ReadChain(p, l, fat, first, (int)Math.Min(BitConverter.ToUInt32(dir, at + 28), int.MaxValue));
                items.Add(item);
            }
            return items;
        }

        /// <summary>The data of a cluster chain, up to size bytes (a chain that comes round to itself, or leaves the disk, ends).</summary>
        static byte[] ReadChain(Space p, Layout l, uint[] fat, int cluster, int size)
        {
            var data = new List<byte>();
            var seen = new HashSet<int>();
            while (cluster >= 2 && cluster < l.ClusterCount + 2 && data.Count < size && seen.Add(cluster))
            {
                long sector = l.DataStart + (long)(cluster - 2) * l.SectorsPerCluster;
                data.AddRange(p.Read(sector * SectorSize, Math.Min(l.ClusterBytes, size - data.Count)));
                cluster = (int)fat[cluster];
            }
            return data.ToArray();
        }

        /// <summary>Entries for items read back from a partition, writing their data and subfolders.</summary>
        static List<byte[]> WriteItems(State state, List<Item> items, int parentCluster)
        {
            var entries = new List<byte[]>();
            foreach (Item item in items)
            {
                byte[] entry = (byte[])item.Entry.Clone();
                int first = 0;
                if (item.Children != null)
                {
                    int clusters = Math.Max(1, ((item.Children.Count + 2) * EntrySize + state.L.ClusterBytes - 1) / state.L.ClusterBytes);
                    first = AllocateChain(state, clusters, ShortToPath(item.Name));
                    if (first == 0) continue;

                    byte[] dot = (byte[])entry.Clone(), dotdot = (byte[])entry.Clone();
                    Encoding.ASCII.GetBytes(".          ").CopyTo(dot, 0);
                    Encoding.ASCII.GetBytes("..         ").CopyTo(dotdot, 0);
                    SetCluster(dot, first);
                    SetCluster(dotdot, parentCluster);

                    var children = new List<byte[]> { dot, dotdot };
                    children.AddRange(WriteItems(state, item.Children, first));
                    WriteChain(state, first, children.SelectMany(c => c).ToArray());
                }
                else if (item.Data.Length > 0)
                {
                    first = AllocateChain(state, (item.Data.Length + state.L.ClusterBytes - 1) / state.L.ClusterBytes, ShortToPath(item.Name));
                    if (first == 0) continue;
                    WriteChain(state, first, item.Data);
                }
                SetCluster(entry, first);
                entries.Add(entry);
            }
            return entries;
        }

        /// <summary>An entry's first cluster: the low half at 26, and the high half at 20 (always 0 on FAT16).</summary>
        static void SetCluster(byte[] entry, int cluster)
        {
            BitConverter.GetBytes((ushort)(cluster & 0xFFFF)).CopyTo(entry, 26);
            BitConverter.GetBytes((ushort)(cluster >> 16)).CopyTo(entry, 20);
        }

        // ================================================================ keeping a FAT32 disk, where it is

        /// <summary>
        /// A kept FAT32 partition (in its image's file) with every program (NAME.BIN) taken from the
        /// new one, where it is: a changed program's old clusters are freed and it gets new ones, a
        /// new program (and a new folder that has programs in it) an entry where there's room,
        /// and everything else the kernel saved stays where it is, untouched. (It's too big to
        /// read whole and write again, as a FAT16 one is.)
        /// </summary>
        public static void RefreshInPlace(Space kept, Space built, List<string> refreshed, List<string> errors)
        {
            Layout? keptLayout = Layout.Read(kept, out string why);
            Layout? builtLayout = Layout.Read(built, out string builtWhy);
            if (keptLayout == null || !keptLayout.Fat32 || builtLayout == null)
            {
                errors.Add(keptLayout == null ? $"the kept disk can't be brought up to date: {why}"
                           : builtLayout == null ? $"the new disk: {builtWhy}" : Disagree);
                return;
            }
            var state = new State(keptLayout, kept);
            ReadFat(kept, keptLayout).CopyTo(state.Fat, 0);
            state.NextCluster = 2;
            List<Item> fresh = ReadDirectory(built, builtLayout, RootDirectory(built, builtLayout));
            RefreshFolder(state, keptLayout.RootCluster, 0, fresh, "", refreshed);
            if (state.Errors.Count > 0) { errors.AddRange(state.Errors); return; }
            WriteFats(state);
            WriteFsInfo(kept, keptLayout, state.Fat);
        }

        /// <summary>The programs in items put in the kept folder at cluster (its parent's at parentCluster); true if any was.</summary>
        static bool RefreshFolder(State state, int cluster, int parentCluster, List<Item> items, string folder, List<string> refreshed)
        {
            Layout l = state.L;
            bool any = false;
            foreach (Item item in items)
            {
                string path = folder + ShortToPath(item.Name);
                var (sector, index, entry) = FindEntry(state, cluster, item.Name, item.Children != null);
                if (item.Children != null)
                {
                    if (!item.Children.Any(HasProgram)) continue;
                    int inside;
                    if (entry != null) inside = EntryCluster(entry, 0, l);
                    else
                    {
                        // a new folder, made empty (. and ..), then its programs put in it
                        inside = AllocateFree(state, 1, path);
                        if (inside == 0) return any;
                        byte[] dot = (byte[])item.Entry.Clone(), dotdot = (byte[])item.Entry.Clone();
                        Encoding.ASCII.GetBytes(".          ").CopyTo(dot, 0);
                        Encoding.ASCII.GetBytes("..         ").CopyTo(dotdot, 0);
                        SetCluster(dot, inside);
                        SetCluster(dotdot, parentCluster);
                        WriteChain(state, inside, dot.Concat(dotdot).Concat(new byte[l.ClusterBytes - 2 * EntrySize]).ToArray());
                        byte[] made = (byte[])item.Entry.Clone();
                        SetCluster(made, inside);
                        if (!AddEntry(state, cluster, made, path)) return any;
                    }
                    any |= RefreshFolder(state, inside, cluster == l.RootCluster ? 0 : cluster, item.Children, path + "/", refreshed);
                }
                else if (item.IsProgram)
                {
                    if (entry != null && ReadChain(state.Partition, l, state.Fat, EntryCluster(entry, 0, l), item.Data.Length)
                                             .AsSpan().SequenceEqual(item.Data)
                                     && BitConverter.ToUInt32(entry, 28) == item.Data.Length)
                        continue;
                    if (entry != null) FreeChain(state, EntryCluster(entry, 0, l));
                    int first = 0;
                    if (item.Data.Length > 0)
                    {
                        first = AllocateFree(state, (item.Data.Length + l.ClusterBytes - 1) / l.ClusterBytes, path);
                        if (first == 0) return any;
                        WriteChain(state, first, item.Data);
                    }
                    byte[] written = (byte[])item.Entry.Clone();
                    SetCluster(written, first);
                    if (entry != null) state.Partition.Write((long)sector * SectorSize + index * EntrySize, written);
                    else if (!AddEntry(state, cluster, written, path)) return any;
                    refreshed.Add(path);
                    any = true;
                }
            }
            return any;
        }

        static bool HasProgram(Item item) => item.IsProgram || item.Children != null && item.Children.Any(HasProgram);

        /// <summary>The entry named name11 in the folder at cluster (a folder's or a file's): the sector it's in, which of its 16, and its 32 bytes.</summary>
        static (int Sector, int Index, byte[]? Entry) FindEntry(State state, int cluster, string name11, bool folder)
        {
            Layout l = state.L;
            var seen = new HashSet<int>();
            for (int c = cluster; c >= 2 && c < l.ClusterCount + 2 && seen.Add(c); c = (int)state.Fat[c])
            {
                int first = l.DataStart + (c - 2) * l.SectorsPerCluster;
                for (int s = 0; s < l.SectorsPerCluster; s++)
                {
                    byte[] sector = state.Partition.Read((long)(first + s) * SectorSize, SectorSize);
                    for (int i = 0; i < SectorSize / EntrySize; i++)
                    {
                        int at = i * EntrySize;
                        if (sector[at] == 0x00) return (0, 0, null);
                        bool isFolder = (sector[at + 11] & AttrDirectory) != 0;
                        if (sector[at] != 0xE5 && sector[at + 11] != 0x0F && isFolder == folder
                            && Encoding.ASCII.GetString(sector, at, 11) == name11)
                            return (first + s, i, sector.AsSpan(at, EntrySize).ToArray());
                    }
                }
            }
            return (0, 0, null);
        }

        /// <summary>entry put in the folder at cluster, where there's room (a free or deleted one), else in a cluster added to it.</summary>
        static bool AddEntry(State state, int cluster, byte[] entry, string forPath)
        {
            Layout l = state.L;
            var seen = new HashSet<int>();
            int last = cluster;
            for (int c = cluster; c >= 2 && c < l.ClusterCount + 2 && seen.Add(c); c = (int)state.Fat[c])
            {
                last = c;
                int first = l.DataStart + (c - 2) * l.SectorsPerCluster;
                for (int s = 0; s < l.SectorsPerCluster; s++)
                {
                    byte[] sector = state.Partition.Read((long)(first + s) * SectorSize, SectorSize);
                    for (int i = 0; i < SectorSize / EntrySize; i++)
                        if (sector[i * EntrySize] is 0x00 or 0xE5)
                        {
                            state.Partition.Write((long)(first + s) * SectorSize + i * EntrySize, entry);
                            return true;
                        }
                }
            }
            int more = AllocateFree(state, 1, forPath);
            if (more == 0) return false;
            state.Fat[last] = (uint)more;
            byte[] room = new byte[l.ClusterBytes];
            entry.CopyTo(room, 0);
            WriteChain(state, more, room);
            return true;
        }

        /// <summary>A chain of clusters taken where they're free (a kept disk's may be anywhere); 0 if there aren't enough.</summary>
        static int AllocateFree(State state, int clusters, string forPath)
        {
            Layout l = state.L;
            var taken = new List<int>();
            for (int c = Math.Max(2, state.NextCluster); c < l.ClusterCount + 2 && taken.Count < clusters; c++)
                if (state.Fat[c] == 0) taken.Add(c);
            if (taken.Count < clusters)
            {
                state.Errors.Add($"{forPath}: the kept disk ({l.Megabytes} MB) is full");
                return 0;
            }
            for (int i = 0; i < taken.Count; i++)
                state.Fat[taken[i]] = i == taken.Count - 1 ? l.EndOfChain : (uint)taken[i + 1];
            state.NextCluster = taken[^1] + 1;
            return taken[0];
        }

        static void FreeChain(State state, int cluster)
        {
            var seen = new HashSet<int>();
            while (cluster >= 2 && cluster < state.L.ClusterCount + 2 && seen.Add(cluster))
            {
                int next = (int)state.Fat[cluster];
                state.Fat[cluster] = 0;
                if (cluster < state.NextCluster) state.NextCluster = cluster;
                cluster = next;
            }
        }

        // ================================================================ the partition table and boot sector

        /// <summary>
        /// Partition table entry 1 in the boot sector (offset 446), for a partition of sectors:
        /// type 0x04 (FAT16 under 32 MB) or 0x06 (FAT16 from 32 MB), or 0x0C (FAT32, by LBA), which
        /// PHI's driver all reads.
        /// </summary>
        public static void WritePartitionEntry(byte[] image, int sectors = PartitionSectors, bool fat32 = false)
        {
            byte[] entry = new byte[16];
            entry[0] = 0x00;                            // not the boot partition (we boot from the disk itself)
            entry[1] = 0xFE; entry[2] = 0xFF; entry[3] = 0xFF;  // CHS start: "use LBA"
            entry[4] = (byte)(fat32 ? 0x0C : sectors < 65536 ? 0x04 : 0x06);
            entry[5] = 0xFE; entry[6] = 0xFF; entry[7] = 0xFF;  // CHS end
            BitConverter.GetBytes((uint)PartitionStart).CopyTo(entry, 8);
            BitConverter.GetBytes((uint)sectors).CopyTo(entry, 12);
            entry.CopyTo(image, 446);
        }

        /// <summary>Where a disk image's partition starts and its sectors, from its partition table's first entry.</summary>
        public static (long Start, long Sectors) PartitionOf(byte[] image) =>
            (BitConverter.ToUInt32(image, 446 + 8), BitConverter.ToUInt32(image, 446 + 12));

        /// <summary>Whether a disk image's first partition is FAT32's type (0x0B, 0x0C).</summary>
        public static bool IsFat32Entry(byte[] image) => image.Length > 450 && image[446 + 4] is 0x0B or 0x0C;

        static byte[] BootSector(Layout l)
        {
            byte[] p = new byte[SectorSize];
            p[0] = 0xEB; p[1] = l.Fat32 ? (byte)0x58 : (byte)0x3C; p[2] = 0x90;      // jump over the parameters (not bootable)
            Encoding.ASCII.GetBytes("PHI     ").CopyTo(p, 3);
            BitConverter.GetBytes((ushort)SectorSize).CopyTo(p, 0x0B);
            p[0x0D] = (byte)l.SectorsPerCluster;
            BitConverter.GetBytes((ushort)l.Reserved).CopyTo(p, 0x0E);
            p[0x10] = (byte)l.Fats;
            BitConverter.GetBytes((ushort)l.Roots).CopyTo(p, 0x11);
            // (the total in the 16-bit field when it fits, else in the 32-bit one)
            BitConverter.GetBytes((ushort)(l.Sectors < 65536 ? l.Sectors : 0)).CopyTo(p, 0x13);
            p[0x15] = 0xF8;                             // fixed disk
            BitConverter.GetBytes((ushort)(l.Fat32 ? 0 : l.SectorsPerFat)).CopyTo(p, 0x16);
            BitConverter.GetBytes((ushort)63).CopyTo(p, 0x18);   // sectors per track (unused)
            BitConverter.GetBytes((ushort)16).CopyTo(p, 0x1A);   // heads (unused)
            BitConverter.GetBytes((uint)PartitionStart).CopyTo(p, 0x1C);
            BitConverter.GetBytes((uint)(l.Sectors < 65536 ? 0 : l.Sectors)).CopyTo(p, 0x20);
            int extended = 0x24;
            if (l.Fat32)
            {
                BitConverter.GetBytes((uint)l.SectorsPerFat).CopyTo(p, 0x24);
                BitConverter.GetBytes((uint)l.RootCluster).CopyTo(p, 0x2C);
                BitConverter.GetBytes((ushort)l.FsInfo).CopyTo(p, 0x30);
                BitConverter.GetBytes((ushort)6).CopyTo(p, 0x32);        // the boot sector's copy
                extended = 0x40;
            }
            p[extended] = 0x80;                         // drive number
            p[extended + 2] = 0x29;                     // extended boot signature
            BitConverter.GetBytes(0x50484921u).CopyTo(p, extended + 3);  // volume serial
            Encoding.ASCII.GetBytes("PHI DISK   ").CopyTo(p, extended + 7);
            Encoding.ASCII.GetBytes(l.Fat32 ? "FAT32   " : "FAT16   ").CopyTo(p, extended + 18);
            p[510] = 0x55; p[511] = 0xAA;
            return p;
        }

        static byte[] VolumeLabel()
        {
            byte[] e = new byte[EntrySize];
            Encoding.ASCII.GetBytes("PHI DISK   ").CopyTo(e, 0);
            e[11] = AttrVolumeLabel;
            return e;
        }

        // ================================================================ a host folder's files

        /// <summary>Entries for everything in a folder, writing file data and subfolders as it goes.</summary>
        static List<byte[]> DirectoryEntries(State state, string folder, int parentCluster)
        {
            var entries = new List<byte[]>();
            var names = new HashSet<string>();

            var items = Directory.EnumerateFileSystemEntries(folder)
                .Where(path => !Path.GetFileName(path).StartsWith('.'))   // .gitkeep and friends
                // (a compiled library's code is in the programs that use it: nothing loads the file)
                .Where(path => !path.EndsWith(Phi.Compiler.Libraries.CompiledLibrary.Extension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

            foreach (string item in items)
            {
                // a program's source is compiled; the disk gets NAME.BIN
                bool program = state.CompileProgram != null && item.EndsWith(".phi", StringComparison.OrdinalIgnoreCase) && File.Exists(item);
                string path = program ? Path.ChangeExtension(item, ".bin") : item;

                string? name = ShortName(path, state.Errors);
                if (name == null) continue;
                if (!names.Add(name))
                {
                    state.Errors.Add($"{path}: another file in this folder has the same 8.3 name");
                    continue;
                }

                if (Directory.Exists(path))
                {
                    // the subfolder's entries go in clusters of their own, starting with . and ..
                    int count = Directory.EnumerateFileSystemEntries(path).Count(p => !Path.GetFileName(p).StartsWith('.')) + 2;
                    int clusters = Math.Max(1, (count * EntrySize + state.L.ClusterBytes - 1) / state.L.ClusterBytes);
                    int first = AllocateChain(state, clusters, path);
                    if (first == 0) continue;

                    var children = new List<byte[]>
                    {
                        Entry(".          ", AttrDirectory, first, 0, Directory.GetLastWriteTime(path)),
                        Entry("..         ", AttrDirectory, parentCluster, 0, Directory.GetLastWriteTime(path)),
                    };
                    children.AddRange(DirectoryEntries(state, path, first));

                    byte[] data = children.SelectMany(c => c).ToArray();
                    WriteChain(state, first, data);
                    entries.Add(Entry(name, AttrDirectory, first, 0, Directory.GetLastWriteTime(path)));
                }
                else
                {
                    byte[]? data = program ? state.CompileProgram!(item) : File.ReadAllBytes(path);
                    if (data == null) continue;
                    int first = 0;
                    if (data.Length > 0)
                    {
                        first = AllocateChain(state, (data.Length + state.L.ClusterBytes - 1) / state.L.ClusterBytes, path);
                        if (first == 0) continue;
                        WriteChain(state, first, data);
                    }
                    // (a program compiled from its source is dated when it was built: its NAME.BIN isn't a
                    // file here, and a missing file's time is 1601, which FAT shows as 1980-12-31)
                    entries.Add(Entry(name, AttrArchive, first, (uint)data.Length, program ? DateTime.Now : File.GetLastWriteTime(path)));
                }
            }

            return entries;
        }

        /// <summary>readme.txt becomes "README  TXT"; anything that doesn't fit 8.3 is an error.</summary>
        public static string? ShortName(string path, List<string> errors)
        {
            string file = Path.GetFileName(path).ToUpperInvariant();
            int dot = file.LastIndexOf('.');
            string stem = dot < 0 ? file : file[..dot];
            string ext = dot < 0 ? "" : file[(dot + 1)..];

            bool valid = stem.Length is >= 1 and <= 8 && ext.Length <= 3
                         && (stem + ext).All(c => char.IsAsciiLetterOrDigit(c) || "$%'-_@~`!(){}^#&".Contains(c));
            if (!valid)
            {
                errors.Add($"{path}: FAT names must be 8.3 (up to 8 letters or digits, a dot, up to 3), like README.TXT");
                return null;
            }

            return stem.PadRight(8) + ext.PadRight(3);
        }

        static byte[] Entry(string name11, byte attributes, int cluster, uint size, DateTime time)
        {
            byte[] e = new byte[EntrySize];
            Encoding.ASCII.GetBytes(name11).CopyTo(e, 0);
            e[11] = attributes;
            ushort fatTime = (ushort)((time.Hour << 11) | (time.Minute << 5) | (time.Second / 2));
            ushort fatDate = (ushort)((Math.Max(time.Year - 1980, 0) << 9) | (time.Month << 5) | time.Day);
            BitConverter.GetBytes(fatTime).CopyTo(e, 14);    // created
            BitConverter.GetBytes(fatDate).CopyTo(e, 16);
            BitConverter.GetBytes(fatDate).CopyTo(e, 18);    // last accessed
            BitConverter.GetBytes(fatTime).CopyTo(e, 22);    // written
            BitConverter.GetBytes(fatDate).CopyTo(e, 24);
            SetCluster(e, cluster);
            BitConverter.GetBytes(size).CopyTo(e, 28);
            return e;
        }

        /// <returns>the first cluster, or 0 if the partition is full</returns>
        static int AllocateChain(State state, int clusters, string forPath)
        {
            if ((long)state.NextCluster + clusters > state.L.ClusterCount + 2L)
            {
                int most = state.L.Fat32 ? MaxMegabytes32 : MaxMegabytes;
                state.Errors.Add($"{forPath}: the {state.L.Megabytes} MB file system is full" +
                                 (state.L.Megabytes < most ? " (phi build --disk-mb makes a bigger one)" : ""));
                return 0;
            }

            int first = state.NextCluster;
            for (int i = 0; i < clusters; i++)
                state.Fat[first + i] = i == clusters - 1 ? state.L.EndOfChain : (uint)(first + i + 1);
            state.NextCluster += clusters;
            return first;
        }

        static void WriteChain(State state, int first, byte[] data)
        {
            int cluster = first;
            Layout l = state.L;
            var seen = new HashSet<int>();
            for (int offset = 0; offset < data.Length && cluster >= 2 && cluster < l.ClusterCount + 2 && seen.Add(cluster); offset += l.ClusterBytes)
            {
                long sector = l.DataStart + (long)(cluster - 2) * l.SectorsPerCluster;
                state.Partition.Write(sector * SectorSize, data.AsSpan(offset, Math.Min(l.ClusterBytes, data.Length - offset)));
                cluster = (int)state.Fat[cluster];
            }
        }
    }
}
