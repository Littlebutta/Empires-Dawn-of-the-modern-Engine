using OpenEDMW.Sim;

namespace OpenEDMW.Net;

/// <summary>
/// Writes and reads <see cref="PlayerCommand"/>s for the network, bit for bit, fixed-point values
/// as raw numbers. Unit lists are kept small for huge selections: each id is written as the
/// difference from the one before in as few bytes as it needs, so a selection of units made one
/// after another costs about one byte a unit.
/// </summary>
public static class CommandCodec
{
    /// <summary>Most units one command may name.</summary>
    public const int MaxUnits = 1_000_000;

    /// <summary>Most commands in one list.</summary>
    public const int MaxCommands = 1_000_000;

    /// <summary>Writes one command.</summary>
    public static void Write(PacketWriter writer, PlayerCommand command)
    {
        writer.WriteInt32(command.ExecuteTick);
        writer.WriteInt32(command.PlayerId);
        writer.WriteByte((byte)command.Type);
        int count = Math.Min(command.UnitIds.Count, MaxUnits);
        writer.WriteVarUInt((uint)count);
        int previous = 0;
        for (int i = 0; i < count; i++)
        {
            writer.WriteVarInt(command.UnitIds[i] - previous);
            previous = command.UnitIds[i];
        }

        writer.WriteInt64(command.Target.X.Raw);
        writer.WriteInt64(command.Target.Y.Raw);
        writer.WriteInt32(command.TargetUnitId);
    }

    /// <summary>Reads one command.</summary>
    public static PlayerCommand Read(ref PacketReader reader)
    {
        int tick = reader.ReadInt32();
        int player = reader.ReadInt32();
        var type = (CommandType)reader.ReadByte();
        if (!Enum.IsDefined(type))
        {
            throw new InvalidDataException($"Unknown command type {(int)type}.");
        }

        uint count = reader.ReadVarUInt();
        if (count > MaxUnits || count > reader.Remaining)
        {
            throw new InvalidDataException("A command names too many units.");
        }

        var units = new int[count];
        int previous = 0;
        for (int i = 0; i < units.Length; i++)
        {
            previous += reader.ReadVarInt();
            units[i] = previous;
        }

        var target = new FixVector2(Fix64.FromRaw(reader.ReadInt64()), Fix64.FromRaw(reader.ReadInt64()));
        return new PlayerCommand(tick, player, type, units, target, reader.ReadInt32());
    }

    /// <summary>Writes a list of commands with its length.</summary>
    public static void WriteList(PacketWriter writer, IReadOnlyList<PlayerCommand> commands)
    {
        writer.WriteVarUInt((uint)commands.Count);
        foreach (PlayerCommand command in commands)
        {
            Write(writer, command);
        }
    }

    /// <summary>Reads a list written by <see cref="WriteList"/>.</summary>
    public static List<PlayerCommand> ReadList(ref PacketReader reader)
    {
        uint count = reader.ReadVarUInt();
        if (count > MaxCommands || count > reader.Remaining)
        {
            throw new InvalidDataException("A turn holds too many commands.");
        }

        var commands = new List<PlayerCommand>((int)count);
        for (int i = 0; i < count; i++)
        {
            commands.Add(Read(ref reader));
        }

        return commands;
    }
}
