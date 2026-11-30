namespace XciExplorer;

internal static class Util
{
    public static string GetCapacity(int id)
    {
        return id switch
        {
            250 => "1GB",
            248 => "2GB",
            240 => "4GB",
            224 => "8GB",
            225 => "16GB",
            226 => "32GB",
            _ => "?",
        };
    }

    // Every master key revision and the system versions it covers, written as
    // (key generation, key file entry, versions). The key generation is the
    // KeyGeneration byte of an NCA header, which is one above the index used by
    // Nca.AdjustedCryptoType, so the entry name is generation - 1.
    //
    // Source: https://switchbrew.org/wiki/NCA (KeyGeneration and the
    // KeyGenerationOld values 0 = 1.0.0 and 2 = 3.0.0) together with
    // https://switchbrew.org/wiki/System_Versions. A revision stays current
    // until the version that introduces the next one, so a range ends at the
    // last version before that. Checked 2026-11-29, newest known system
    // version 23.5.0.
    //
    // To update: add one row for the new key generation, close the range of the
    // row above it, and raise NewestKnownSystemVersion below.
    private static readonly (int Generation, string Entry, string Versions)[] MasterKeys =
    [
        (1, "master_key_00", "1.0.0-2.3.0"),
        (2, "master_key_01", "3.0.0"),
        (3, "master_key_02", "3.0.1-3.0.2"),
        (4, "master_key_03", "4.0.0-4.1.0"),
        (5, "master_key_04", "5.0.0-5.1.0"),
        (6, "master_key_05", "6.0.0-6.1.0"),
        (7, "master_key_06", "6.2.0"),
        (8, "master_key_07", "7.0.0-8.0.1"),
        (9, "master_key_08", "8.1.0-8.1.1"),
        (10, "master_key_09", "9.0.0-9.0.1"),
        (11, "master_key_0A", "9.1.0-12.0.3"),
        (12, "master_key_0B", "12.1.0"),
        (13, "master_key_0C", "13.0.0-13.2.1"),
        (14, "master_key_0D", "14.0.0-14.1.2"),
        (15, "master_key_0E", "15.0.0"),
        (16, "master_key_0F", "16.0.0-16.1.0"),
        (17, "master_key_10", "17.0.0-17.0.1"),
        (18, "master_key_11", "18.0.0-18.1.0"),
        (19, "master_key_12", "19.0.0-19.0.2"),
        (20, "master_key_13", "20.0.0-20.5.0"),
        (21, "master_key_14", "21.0.0-21.2.0"),
        (22, "master_key_15", "22.0.0-22.5.0"),
        (23, "master_key_16", "23.0.0-23.5.0"),
    ];

    /// <summary>Newest system version the table above covers.</summary>
    public const string NewestKnownSystemVersion = "23.5.0";

    /// <summary>
    /// Names the master key an NCA needs and the system versions it covers,
    /// using the entry name expected in prod.keys. Generations past the table
    /// are named but reported as newer than this build knows.
    /// </summary>
    public static string GetMkey(byte generation)
    {
        foreach ((int known, string entry, string versions) in MasterKeys)
        {
            if (known == generation)
            {
                return $"{entry} ({versions})";
            }
        }

        // Generation 0 has no key of its own: pre-1.0.0 content uses the first.
        return generation == 0
            ? "no key generation (content from before 1.0.0)"
            : $"master_key_{generation - 1:X2} (newer than this build knows)";
    }
}
