namespace Log4YM.Server.Services;

/// <summary>
/// Helper class for frequency to amateur band mapping
/// </summary>
public static class BandHelper
{
    // The ADIF Band enumeration (ADIF 3.1), edges inclusive. Names match what ADIF
    // files carry, so a band derived from a frequency compares equal to an imported one.
    private static readonly (long LowerHz, long UpperHz, string Band)[] BandRanges =
    {
        (135_700, 137_800, "2190m"),
        (472_000, 479_000, "630m"),
        (501_000, 504_000, "560m"),
        (1_800_000, 2_000_000, "160m"),
        (3_500_000, 4_000_000, "80m"),
        (5_060_000, 5_450_000, "60m"),
        (7_000_000, 7_300_000, "40m"),
        (10_100_000, 10_150_000, "30m"),
        (14_000_000, 14_350_000, "20m"),
        (18_068_000, 18_168_000, "17m"),
        (21_000_000, 21_450_000, "15m"),
        (24_890_000, 24_990_000, "12m"),
        (28_000_000, 29_700_000, "10m"),
        (40_000_000, 45_000_000, "8m"),
        (50_000_000, 54_000_000, "6m"),
        (54_000_001, 69_900_000, "5m"),
        (70_000_000, 71_000_000, "4m"),
        (144_000_000, 148_000_000, "2m"),
        (222_000_000, 225_000_000, "1.25m"),
        (420_000_000, 450_000_000, "70cm"),
        (902_000_000, 928_000_000, "33cm"),
        (1_240_000_000, 1_300_000_000, "23cm"),
        (2_300_000_000, 2_450_000_000, "13cm"),
        (3_300_000_000, 3_500_000_000, "9cm"),
        (5_650_000_000, 5_925_000_000, "6cm"),
        (10_000_000_000, 10_500_000_000, "3cm"),
        (24_000_000_000, 24_250_000_000, "1.25cm"),
        (47_000_000_000, 47_200_000_000, "6mm"),
        (75_500_000_000, 81_000_000_000, "4mm"),
        (119_980_000_000, 123_000_000_000, "2.5mm"),
        (134_000_000_000, 149_000_000_000, "2mm"),
        (241_000_000_000, 250_000_000_000, "1mm"),
        (300_000_000_000, 7_500_000_000_000, "submm"),
    };

    /// <summary>
    /// Get the amateur band for a given frequency in Hz
    /// </summary>
    public static string GetBand(long frequencyHz)
    {
        foreach (var (lower, upper, band) in BandRanges)
        {
            if (frequencyHz >= lower && frequencyHz <= upper)
            {
                return band;
            }
        }
        return "Unknown";
    }

    /// <summary>
    /// Get the amateur band for a given frequency in MHz
    /// </summary>
    public static string GetBandFromMhz(double frequencyMhz)
    {
        return GetBand((long)(frequencyMhz * 1_000_000));
    }

    /// <summary>
    /// Check if a frequency is within amateur bands
    /// </summary>
    public static bool IsAmateurBand(long frequencyHz)
    {
        return GetBand(frequencyHz) != "Unknown";
    }
}
