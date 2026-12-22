namespace OpenEDMW.Assets.Database;

/// <summary>One nation of <c>db/dbphoenixcivtable.dat</c>.</summary>
/// <param name="Civilization">The game's nation number (the row): 3 China, 4 Korea, 5 Franks, 6 United Kingdom, 7 Germany, 8 Russia, 9 France, 10 England, 11 United States.</param>
/// <param name="Name">The designer's name of the row, for example "UK".</param>
/// <param name="NameStringId">String number of the nation's name as players see it ("United Kingdom").</param>
/// <param name="TransitionTextStringId">
/// String number of the words the Civilization Transition window shows for this nation at the
/// advance to World War I ("England has strong cultural ties with the United States..."); 0 for
/// the nations that do not change.
/// </param>
public sealed record CivilizationRow(int Civilization, string Name, int NameStringId, int TransitionTextStringId);

/// <summary>
/// Reads the nation table <c>db/dbphoenixcivtable.dat</c> (fixed records of 344 bytes, one per
/// nation, in the order of the game's nation numbers). Empires_DMW.exe loads it into
/// EEPhoenixCivilizationTable objects (reader at 0x51e9f5: the number at +4, the name string at
/// +208 into +0x50, the transition text at +336 into +0x68), and the Civilization Transition
/// window (0x41739b) shows +0x68 of the player's nation and +0x50 of each nation it may become.
/// </summary>
public static class CivilizationTable
{
    /// <summary>Size of one record in bytes.</summary>
    public const int RecordSize = 344;

    /// <summary>Reads every nation, indexed by its number.</summary>
    /// <exception cref="InvalidDataException">The table does not have the expected record size.</exception>
    public static IReadOnlyList<CivilizationRow> Read(byte[] data)
    {
        DbTable table = DbTable.Read("dbphoenixcivtable", data);
        if (table.RecordSize != RecordSize)
        {
            throw new InvalidDataException($"dbphoenixcivtable has records of {table.RecordSize} bytes; expected {RecordSize}.");
        }

        var rows = new CivilizationRow[table.RecordCount];
        for (int index = 0; index < table.RecordCount; index++)
        {
            DbRecord record = table.GetRecord(index);
            rows[index] = new CivilizationRow(
                index,
                record.GetString(8, 100),
                Math.Max(0, record.GetInt32(208)),
                Math.Max(0, record.GetInt32(336)));
        }

        return rows;
    }
}
