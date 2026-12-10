using System.Buffers.Binary;
using System.Text;

namespace ParallaxPlayer;

// Walk length-delimited boxes of the first video sample entry. Skip media payloads by
// seeking. Ignore noncanonical crops/poses instead of treating a mesh as equirectangular.
internal static class ProjectionMetadata
{
    internal static FormatHint Read(string path,CancellationToken cancel=default)
    {
#if ANDROID
        using var file = HeadsetSources.OpenMetadata(path,cancel);
        if(file==null) return default;
#else
        using var file =
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
#endif
        try
        {
            int budget = 8192;
            if (file.Length >= 4 && Word(file, 0) == 0x1a45dfa3)
                return Matroska(file, ref budget);
            var root = Boxes(file, 0, file.Length, ref budget);
            var moov = root.Find(b => b.Type == "moov");
            if (moov.End == 0)
                return default;
            FormatHint? selected = null;
            foreach (var track in Children(file, moov, ref budget).Where(b => b.Type == "trak"))
            {
                var media = Children(file, track, ref budget).Find(b => b.Type == "mdia");
                var fields = Children(file, media, ref budget);
                var handler = fields.Find(b => b.Type == "hdlr");
                if (handler.End - handler.Start < 12 || Four(file, handler.Start + 8) != "vide")
                    continue;
                if (selected.HasValue)
                    return default; // No verified association with the active video track.
                var minf = fields.Find(b => b.Type == "minf");
                var stbl = Children(file, minf, ref budget).Find(b => b.Type == "stbl");
                var stsd = Children(file, stbl, ref budget).Find(b => b.Type == "stsd");
                if (stsd.End - stsd.Start < 8)
                    return default;
                var entries = Boxes(file, stsd.Start + 8, stsd.End, ref budget);
                if (entries.Count != 1 || entries[0].End - entries[0].Start < 78)
                    return default;
                var attrs = Boxes(file, entries[0].Start + 78, entries[0].End, ref budget);
                Packing? layout = null;
                var st = attrs.Find(b => b.Type == "st3d");
                if (st.End - st.Start >= 5 && Word(file, st.Start) == 0)
                {
                    file.Position = st.Start + 4;
                    layout = file.ReadByte() switch {
                        0 => Packing.Mono,
                        1 => Packing.TB,
                        2 => Packing.SBS,
                        _ => (Packing?)null
                    };
                }
                var sv = attrs.Find(b => b.Type == "sv3d");
                var projection = Children(file, sv, ref budget).Find(b => b.Type == "proj");
                var nodes = Children(file, projection, ref budget);
                var eq = nodes.Find(b => b.Type == "equi");
                var pose = nodes.Find(b => b.Type == "prhd");
                Projection? view = null;
                if (eq.End - eq.Start >= 20 && Word(file, eq.Start) == 0 &&
                    (pose.End == 0 ||
                     pose.End - pose.Start >= 16 &&
                         Enumerable.Range(0, 4).All(i => Word(file, pose.Start + 4 * i) == 0)))
                {
                    view = Equirect(file, eq.Start, eq.End);
                }
                if (projection.End != 0 && view == null)
                    view = Projection.Flat;
                selected = new(view, layout, layout is Packing.SBS or Packing.TB ? false : null,
                               Unsupported: projection.End != 0 && view == Projection.Flat);
            }
            return selected ?? default;
        }
        catch (EndOfStreamException)
        {
        }
        catch (InvalidDataException)
        {
        }
        return default;
    }
    // Matroska uses variable-length element IDs and sizes. Stop at Tracks or
    // the first Cluster; a probe never walks the encoded block payloads.
    static FormatHint Matroska(Stream file, ref int budget)
    {
        var root = new Element(0, 0, file.Length);
        var segment = Find(file, root, 0x18538067, ref budget);
        var tracks = Find(file, segment, 0x1654AE6B, ref budget);
        FormatHint? selected = null;
        file.Position = tracks.Start;
        while (file.Position < tracks.End)
        {
            var track = Next(file, tracks.End, ref budget);
            if (track.Id == 0xAE)
            {
                var type = Find(file, track, 0x83, ref budget);
                if (UInt(file, type) == 1)
                {
                    if (selected.HasValue)
                        return default;
                    var video = Find(file, track, 0xE0, ref budget);
                    var stereo = Find(file, video, 0x53B8, ref budget);
                    ulong mode = UInt(file, stereo);
                    Packing? layout = mode switch {
                        0 => Packing.Mono,
                        1 or
                        11 => Packing.SBS,
                        2 or
                        3 => Packing.TB,
                        _ => (Packing?)null
                    };
                    var projection = Find(file, video, 0x7670, ref budget);
                    Projection? view = null;
                    bool unsupported = false;
                    if (projection.Id != 0)
                    {
                        var kind = UInt(file, Find(file, projection, 0x7671, ref budget));
                        view = Projection.Flat;
                        if (kind == 1)
                        {
                            var data = Find(file, projection, 0x7672, ref budget);
                            view = data.Id == 0 ? Projection.VR360
                                                : Equirect(file, data.Start, data.End) ?? Projection.Flat;
                            foreach (uint id in new uint[] { 0x7673, 0x7674, 0x7675 })
                            {
                                var pose = Find(file, projection, id, ref budget);
                                if (pose.Id != 0 && UInt(file, pose) != 0)
                                    view = Projection.Flat;
                            }
                        }
                        unsupported = kind != 0 && view == Projection.Flat;
                    }
                    selected = new(view, layout, layout == null ? null : mode is 2 or 11,
                                   Unsupported: unsupported);
                }
            }
            file.Position = track.End;
        }
        return selected ?? default;
    }
    static Projection? Equirect(Stream f, long offset, long end)
    {
        if (end - offset < 20 || Word(f, offset) != 0 || Word(f, offset + 4) != 0 ||
            Word(f, offset + 8) != 0)
            return null;
        return (Word(f, offset + 12),
                Word(f, offset + 16)) switch { (0, 0) => Projection.VR360,
                                               (0x40000000, 0x40000000) => Projection.VR180,
                                               _ => null };
    }
    readonly record struct Element(ulong Id, long Start, long End);
    static ulong UInt(Stream f, Element e)
    {
        if (e.Id == 0 || e.End - e.Start > 8)
            return ulong.MaxValue;
        ulong value = 0;
        f.Position = e.Start;
        while (f.Position < e.End)
            value = value << 8 | (byte)f.ReadByte();
        return value;
    }
    static Element Find(Stream f, Element parent, uint id, ref int budget)
    {
        f.Position = parent.Start;
        while (f.Position < parent.End)
        {
            var e = Next(f, parent.End, ref budget);
            if (e.Id == id)
                return e;
            if (e.Id == 0x1F43B675)
                break;
            f.Position = e.End;
        }
        return default;
    }
    static Element Next(Stream f, long end, ref int budget)
    {
        if (--budget < 0)
            throw new InvalidDataException("Element limit");
        ulong ReadVint(bool size)
        {
            int first = f.ReadByte();
            if (first <= 0)
                throw new InvalidDataException("Invalid EBML header");
            int marker = 128, len = 1;
            while ((first & marker) == 0)
            {
                marker >>= 1;
                len++;
            }
            if (!size && len > 4 || len - 1 > end - f.Position)
                throw new InvalidDataException("Truncated element");
            ulong value = (uint)(size ? first - marker : first);
            for (int i = 1; i < len; i++)
                value = value << 8 | (byte)f.ReadByte();
            return size && value == (1UL << (7 * len)) - 1 ? ulong.MaxValue : value;
        }
        ulong id = ReadVint(false), size = ReadVint(true);
        if (f.Position > end || size != ulong.MaxValue && size > (ulong)(end - f.Position))
            throw new InvalidDataException("Element bounds");
        return new(id, f.Position, size == ulong.MaxValue ? end : f.Position + (long)size);
    }
    readonly record struct Box(string Type, long Start, long End);
    static List<Box> Children(Stream f, Box parent, ref int budget) => Boxes(f, parent.Start, parent.End,
                                                                             ref budget);
    static uint Word(Stream f, long at)
    {
        Span<byte> b = stackalloc byte[4];
        f.Position = at;
        f.ReadExactly(b);
        return BinaryPrimitives.ReadUInt32BigEndian(b);
    }
    static string Four(Stream f, long at)
    {
        Span<byte> b = stackalloc byte[4];
        f.Position = at;
        f.ReadExactly(b);
        return Encoding.ASCII.GetString(b);
    }
    static List<Box> Boxes(Stream f, long at, long end, ref int budget)
    {
        var result = new List<Box>();
        while (end - at >= 8)
        {
            if (--budget < 0)
                throw new InvalidDataException("Format header limit");
            long size = Word(f, at), header = 8;
            string kind = Four(f, at + 4);
            if (size == 1)
            {
                if (end - at < 16)
                    break;
                uint hi = Word(f, at + 8);
                if (hi > int.MaxValue)
                    break;
                size = ((long)hi << 32) | Word(f, at + 12);
                header = 16;
            }
            else if (size == 0)
                size = end - at;
            if (size < header || size > end - at)
                break;
            result.Add(new(kind, at + header, at + size));
            at += size;
        }
        return result;
    }
}
