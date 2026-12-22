using System.Globalization;
using System.IO.Compression;

namespace VpnHood.AppUi.Avalonia.Classic.Controls;

// The world, for the homes that show it: where land is, to a degree, and where each country is. Made of Natural Earth's
// maps (naturalearthdata.com), which are in the public domain.
internal static class WorldMap
{
    // the table leaves the poles out
    public const int Top = 84;
    public const int Bottom = -56;
    private const int Columns = 360;
    private const int BytesPerRow = Columns / 8;

    // A bit for each degree of each row, from the north and from the date line on, deflated.
    private const string PackedLand =
        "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";

    // a country's code, its latitude and its longitude
    private const string PackedPlaces =
        "AD43,2 AE23,55 AF34,66 AG17,-62 AI18,-63 AL41,20 AM40,45 AO-12,18 AQ-80,36 AR-34,-64 AS-14,-171 AT48,14 AU-24,134 " +
        "AW13,-70 AX60,20 AZ40,47 BA44,18 BB13,-60 BD24,90 BE51,5 BF13,-1 BG43,25 BH26,51 BI-3,30 BJ10,2 BL18,-63 BM32,-65 " +
        "BN4,115 BO-17,-65 BQ18,-63 BR-12,-50 BS26,-77 BT28,90 BV-54,3 BW-22,24 BY54,28 BZ17,-89 CA60,-102 CC-12,97 CD-2,23 " +
        "CF7,21 CG0,16 CH47,7 CI7,-6 CK-21,-160 CL-38,-72 CM5,12 CN32,106 CO3,-73 CR10,-84 CU21,-78 CV15,-24 CW12,-69 " +
        "CX-10,106 CY35,33 CZ50,15 DE51,10 DJ12,42 DK56,9 DM15,-61 DO19,-71 DZ27,3 EC-1,-78 EE59,26 EG26,29 EH24,-13 ER16,38 " +
        "ES40,-3 ET8,39 FI63,27 FJ-18,178 FK-52,-59 FM7,158 FO62,-7 FR47,3 GA0,12 GB54,-2 GD12,-62 GE42,44 GF4,-53 GG49,-3 " +
        "GH8,-1 GI36,-5 GL74,-39 GM14,-15 GN11,-10 GP16,-61 GQ2,9 GR39,22 GS-56,-31 GT15,-90 GU13,145 GW12,-15 GY5,-59 " +
        "HK22,114 HM-53,74 HN15,-87 HR46,16 HT19,-72 HU47,19 ID-1,102 IE53,-8 IL31,35 IM54,-5 IN23,79 IO-6,71 IQ33,43 IR32,55 " +
        "IS65,-19 IT45,11 JE49,-2 JM18,-77 JO31,36 JP36,138 KE1,38 KG42,75 KH13,105 KI2,-157 KM-12,43 KN17,-63 KP40,126 " +
        "KR36,128 KW29,47 KY19,-81 KZ49,69 LA19,103 LB34,36 LC14,-61 LI47,10 LK8,81 LR6,-9 LS-29,28 LT55,24 LU50,6 LV57,25 " +
        "LY27,18 MA32,-7 MC44,7 MD47,28 ME43,19 MF18,-63 MG-19,47 MH7,171 MK42,22 ML19,-2 MM22,96 MN46,104 MO22,114 MP15,146 " +
        "MQ15,-61 MR20,-10 MS17,-62 MT36,14 MU-20,58 MV4,74 MW-13,34 MX24,-102 MY3,114 MZ-14,38 NA-21,17 NC-21,165 NE17,10 " +
        "NF-29,168 NG9,8 NI13,-85 NL52,6 NO61,10 NP28,84 NR-1,167 NU-19,-170 NZ-40,173 OM22,57 PA9,-80 PE-13,-73 PF-18,-149 " +
        "PG-6,144 PH11,122 PK29,69 PL52,19 PM47,-56 PN-24,-128 PR18,-66 PS32,35 PT40,-8 PW8,135 PY-22,-60 QA25,51 RE-21,56 " +
        "RO46,25 RS44,21 RU58,45 RW-2,30 SA24,45 SB-8,159 SC-5,55 SD16,29 SE66,19 SG1,104 SH-16,-6 SI46,15 SJ79,16 SK49,19 " +
        "SL9,-12 SM44,12 SN15,-15 SO4,45 SR4,-56 SS7,30 ST1,7 SV14,-89 SX18,-63 SY35,38 SZ-27,31 TC22,-72 TD15,19 TF-49,69 " +
        "TG9,1 TH15,101 TJ38,73 TK-9,-172 TL-9,126 TM40,59 TN34,9 TO-21,-175 TR39,35 TT11,-61 TV-9,179 TW24,121 TZ-6,35 " +
        "UA50,32 UG2,33 US40,-97 UY-33,-56 UZ42,64 VA42,12 VC13,-61 VE7,-65 VG18,-65 VI18,-65 VN22,105 VU-15,167 WF-14,-178 " +
        "WS-14,-172 XK43,21 YE15,46 YT-13,45 ZA-30,24 ZM-15,26 ZW-19,30";

    private static readonly byte[] Land = ReadLand();
    private static readonly IReadOnlyDictionary<string, GeoPoint> Places = ReadPlaces();

    public static bool IsLand(double latitude, double longitude)
    {
        var row = (int)Math.Floor(Top - latitude);
        if (row is < 0 or >= Top - Bottom)
            return false;

        var column = (int)Math.Floor(longitude + 180) % Columns;
        if (column < 0)
            column += Columns;

        return (Land[row * BytesPerRow + column / 8] & (1 << (column % 8))) != 0;
    }

    // null for no country, and for one that the map doesn't know
    public static GeoPoint? FindCountry(string? countryCode)
    {
        return countryCode != null && Places.TryGetValue(countryCode, out var place) ? place : null;
    }

    private static byte[] ReadLand()
    {
        var land = new byte[(Top - Bottom) * BytesPerRow];
        using var stream = new DeflateStream(new MemoryStream(Convert.FromBase64String(PackedLand)), CompressionMode.Decompress);
        stream.ReadExactly(land);
        return land;
    }

    private static Dictionary<string, GeoPoint> ReadPlaces()
    {
        return PackedPlaces.Split(' ').ToDictionary(x => x[..2], x => {
            var comma = x.IndexOf(',');
            return new GeoPoint(int.Parse(x.AsSpan(2, comma - 2), CultureInfo.InvariantCulture),
                int.Parse(x.AsSpan(comma + 1), CultureInfo.InvariantCulture));
        }, StringComparer.OrdinalIgnoreCase);
    }
}
