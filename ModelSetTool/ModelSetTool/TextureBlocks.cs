using static ModelSetTool.Bin;
namespace ModelSetTool;

internal static class TextureBlocks
{
    public static Model Replace(Model model, int bank, int slot, byte[] data)
    {
        var input = model.File;
        Require(data.Length >= 48 && data.AsSpan(0, 4).SequenceEqual("Tex1"u8) && new Bin(data).U(12) == data.Length, "Invalid replacement Tex1.");
        int table = model.TextureTables[bank];
        int count = input.H(22);
        Require((uint)slot < Math.Max(1, count), "Invalid texture slot.");
        if (table == 0 || count == 0 || model.TextureBanks[bank][slot] == 0)
        {
            // Only a genuinely empty slot needs a new block.
            bool allocateTable = table == 0 || count == 0;
            Require(!allocateTable || (bank == 0 && input.H(24) == 0 && count <= 1), "This texture LOD has no allocated table.");
            int pos = checked((input.Data.Length + (allocateTable ? 4 : 0) + 63) & ~63);
            var added = new Bin(new byte[checked(pos + data.Length)]);
            input.Data.CopyTo(added.Data, 0);
            if (allocateTable)
            {
                table = pos - 4;
                added.Half(22, 1);
                added.Pointer(44, table);
            }
            added.Pointer(table + slot * 4, pos);
            data.CopyTo(added.Data, pos);
            return new Model(added.Data);
        }

        int start = model.TextureBanks[bank][slot];
        int length = checked((int)input.U(start + 12));
        Require(length >= 48 && input.Slice(start, 4).SequenceEqual("Tex1"u8), "Invalid existing Tex1.");
        int end = checked(start + length);
        Require(end <= input.Data.Length, "Truncated existing Tex1.");
        // Preserve the alignment of every trailing block. The Tex1 pointers
        // inside the replacement already use its own saved base.
        int delta = data.Length - length;
        if (end < input.Data.Length) delta = checked((delta + 63) & ~63);
        var output = new Bin(new byte[checked(input.Data.Length + delta)]);
        input.Slice(0, start).CopyTo(output.Data);
        data.CopyTo(output.Data, start);
        input.Data.AsSpan(end).CopyTo(output.Data.AsSpan(end + delta));
        if (delta != 0 && end < input.Data.Length) Relocate(model, output, start, end, delta);
        return new Model(output.Data);
    }

    static void Relocate(Model model, Bin output, int start, int end, int delta)
    {
        var input = model.File;
        int Move(int p)
        {
            Require(p <= start || p >= end, "A model reference overlaps the old Tex1.");
            return p >= end ? p + delta : p;
        }
        void Pointers(int table, int count)
        {
            if (table == 0) return;
            for (int i = 0; i < count; i++)
            {
                int field = table + 4 * i;
                output.Pointer(Move(field), Move(input.Ptr(field)));
            }
        }
        // Header, programs, shapes, LOD tables and material banks.
        Pointers(32, 8);
        Pointers(input.Ptr(32), input.H(16));
        Pointers(input.Ptr(36), input.H(18));
        Pointers(input.Ptr(52), input.H(24));
        Pointers(input.Ptr(56), input.H(26));
        foreach (int table in model.TextureTables.Distinct()) Pointers(table, input.H(22));
        int anim = input.Ptr(60);
        if (anim != 0) Pointers(anim + 4, checked((int)input.U(anim)));
        foreach (var track in model.Tracks) Pointers(track.Offset + track.Head, track.Targets.Length);

        // VIF addresses are relative to their shape. Branch displacements
        // are relative to the operand. Only crossing references change.
        foreach (var shape in model.Shapes.Values)
            for (int i = 0; i < shape.Packets.Length; i++)
            {
                int target = shape.Packets[i].Data;
                if (target == 0) continue;
                int field = shape.Offset + 16 + 8 * i;
                int shift = (Move(target) - target) - (Move(shape.Offset) - shape.Offset);
                if (shift != 0) output.Word(Move(field), unchecked(input.U(field) + (uint)shift));
            }
        foreach (var c in model.Commands.Values)
            for (int i = 0; i < c.Targets.Length; i++)
            {
                int width = c.Op == 8 ? 1 : 2;
                int field = c.Next - width * (c.Targets.Length - i);
                int distance = Move(c.Targets[i]) - Move(field);
                if (distance == c.Targets[i] - field) continue;
                Require(width == 1 ? distance is >= sbyte.MinValue and <= sbyte.MaxValue : distance is >= short.MinValue and <= short.MaxValue, "Resized Tex1 exceeds model branch range.");
                if (width == 1) output.Byte(Move(field), unchecked((byte)distance));
                else output.Half(Move(field), unchecked((ushort)distance));
            }
    }
}
