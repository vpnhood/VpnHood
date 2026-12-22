namespace VpnHood.AppUi.Common;

// Material Design Icons, drawn by code point from the icon font in the assets folder. The code
// points are the ones @mdi/font's stylesheet names (materialdesignicons.css) - a guess at one draws
// the wrong glyph without a word of warning.
//
// That font is a subset, cut to the icons THIS file names. Add an icon here and run
// _cut-icon-font.py in VpnHood.AppUi.Assets.Classic, or the glyph is a blank box.

/// <summary>
/// Provides the Material Design Icons the UI draws, by their code points in the icon font of the UI's content store.
/// </summary>
/// <remarks>The font is a subset cut to the icons named here: an icon added here needs the font cut again.</remarks>
public static class Mdi
{
    internal const string FontFamily = AppFonts.IconFamily;

    /// <summary>The <c>mdi-account</c> icon's glyph.</summary>
    public const string Account = "\U000F0004";

    /// <summary>The <c>mdi-account-circle</c> icon's glyph.</summary>
    public const string AccountCircle = "\U000F0009";

    /// <summary>The <c>mdi-alert-circle</c> icon's glyph.</summary>
    public const string AlertCircle = "\U000F0028";

    /// <summary>The <c>mdi-alert-circle-outline</c> icon's glyph.</summary>
    public const string AlertCircleOutline = "\U000F05D6";

    /// <summary>The <c>mdi-apps</c> icon's glyph.</summary>
    public const string Apps = "\U000F003B";

    /// <summary>The <c>mdi-arrow-down-thin</c> icon's glyph.</summary>
    public const string ArrowDownThin = "\U000F19B3";

    /// <summary>The <c>mdi-arrow-up-thin</c> icon's glyph.</summary>
    public const string ArrowUpThin = "\U000F19B2";

    /// <summary>The <c>mdi-book-open-page-variant-outline</c> icon's glyph.</summary>
    public const string BookOpenPageVariantOutline = "\U000F15D6";

    /// <summary>The <c>mdi-bug-outline</c> icon's glyph.</summary>
    public const string BugOutline = "\U000F0A30";

    /// <summary>The <c>mdi-bullhorn</c> icon's glyph.</summary>
    public const string Bullhorn = "\U000F00E6";

    /// <summary>The <c>mdi-call-split</c> icon's glyph.</summary>
    public const string CallSplit = "\U000F00FB";

    /// <summary>The <c>mdi-cancel</c> icon's glyph.</summary>
    public const string Cancel = "\U000F073A";

    /// <summary>The <c>mdi-cellphone</c> icon's glyph.</summary>
    public const string Cellphone = "\U000F011C";

    /// <summary>The <c>mdi-cellphone-arrow-down</c> icon's glyph.</summary>
    public const string CellphoneArrowDown = "\U000F09D5";

    /// <summary>The <c>mdi-cellphone-link</c> icon's glyph.</summary>
    public const string CellphoneLink = "\U000F0121";

    /// <summary>The <c>mdi-chart-timeline-variant</c> icon's glyph.</summary>
    public const string ChartTimelineVariant = "\U000F0E93";

    /// <summary>The <c>mdi-check</c> icon's glyph.</summary>
    public const string Check = "\U000F012C";

    /// <summary>The <c>mdi-check-circle</c> icon's glyph.</summary>
    public const string CheckCircle = "\U000F05E0";

    /// <summary>The <c>mdi-check-circle-outline</c> icon's glyph.</summary>
    public const string CheckCircleOutline = "\U000F05E1";

    /// <summary>The <c>mdi-checkbox-blank-outline</c> icon's glyph.</summary>
    public const string CheckboxBlankOutline = "\U000F0131";

    /// <summary>The <c>mdi-checkbox-marked</c> icon's glyph.</summary>
    public const string CheckboxMarked = "\U000F0132";

    /// <summary>The <c>mdi-chevron-down</c> icon's glyph.</summary>
    public const string ChevronDown = "\U000F0140";

    /// <summary>The <c>mdi-chevron-left</c> icon's glyph.</summary>
    public const string ChevronLeft = "\U000F0141";

    /// <summary>The <c>mdi-chevron-right</c> icon's glyph.</summary>
    public const string ChevronRight = "\U000F0142";

    /// <summary>The <c>mdi-chevron-up</c> icon's glyph.</summary>
    public const string ChevronUp = "\U000F0143";

    /// <summary>The <c>mdi-circle-outline</c> icon's glyph.</summary>
    public const string CircleOutline = "\U000F0766";

    /// <summary>The <c>mdi-close</c> icon's glyph.</summary>
    public const string Close = "\U000F0156";

    /// <summary>The <c>mdi-close-circle</c> icon's glyph.</summary>
    public const string CloseCircle = "\U000F0159";

    /// <summary>The <c>mdi-cog</c> icon's glyph.</summary>
    public const string Cog = "\U000F0493";

    /// <summary>The <c>mdi-content-copy</c> icon's glyph.</summary>
    public const string ContentCopy = "\U000F018F";

    /// <summary>The <c>mdi-crown</c> icon's glyph.</summary>
    public const string Crown = "\U000F01A5";

    /// <summary>The <c>mdi-crown-circle-outline</c> icon's glyph.</summary>
    public const string CrownCircleOutline = "\U000F17DD";

    /// <summary>The <c>mdi-delete</c> icon's glyph.</summary>
    public const string Delete = "\U000F01B4";

    /// <summary>The <c>mdi-delete-alert</c> icon's glyph.</summary>
    public const string DeleteAlert = "\U000F10A5";

    /// <summary>The <c>mdi-delete-forever</c> icon's glyph.</summary>
    public const string DeleteForever = "\U000F05E8";

    /// <summary>The <c>mdi-diversify</c> icon's glyph.</summary>
    public const string Diversify = "\U000F1877";

    /// <summary>The <c>mdi-dns</c> icon's glyph.</summary>
    public const string Dns = "\U000F01D6";

    /// <summary>The <c>mdi-dots-vertical</c> icon's glyph.</summary>
    public const string DotsVertical = "\U000F01D9";

    /// <summary>The <c>mdi-earth</c> icon's glyph.</summary>
    public const string Earth = "\U000F01E7";

    /// <summary>The <c>mdi-email-outline</c> icon's glyph.</summary>
    public const string EmailOutline = "\U000F01F0";

    /// <summary>The <c>mdi-eye</c> icon's glyph.</summary>
    public const string Eye = "\U000F0208";

    /// <summary>The <c>mdi-eye-off</c> icon's glyph.</summary>
    public const string EyeOff = "\U000F0209";

    /// <summary>The <c>mdi-eye-outline</c> icon's glyph.</summary>
    public const string EyeOutline = "\U000F06D0";

    /// <summary>The <c>mdi-facebook</c> icon's glyph.</summary>
    public const string Facebook = "\U000F020C";

    /// <summary>The <c>mdi-filter-variant</c> icon's glyph.</summary>
    public const string FilterVariant = "\U000F0236";

    /// <summary>The <c>mdi-home-variant</c> icon's glyph.</summary>
    public const string HomeVariant = "\U000F02DE";

    /// <summary>The <c>mdi-information</c> icon's glyph.</summary>
    public const string Information = "\U000F02FC";

    /// <summary>The <c>mdi-information-outline</c> icon's glyph.</summary>
    public const string InformationOutline = "\U000F02FD";

    /// <summary>The <c>mdi-instagram</c> icon's glyph.</summary>
    public const string Instagram = "\U000F02FE";

    /// <summary>The <c>mdi-ip-network</c> icon's glyph.</summary>
    public const string IpNetwork = "\U000F0A60";

    /// <summary>The <c>mdi-ip-outline</c> icon's glyph.</summary>
    public const string IpOutline = "\U000F1982";

    /// <summary>The <c>mdi-key</c> icon's glyph.</summary>
    public const string Key = "\U000F0306";

    /// <summary>The <c>mdi-lightning-bolt-outline</c> icon's glyph.</summary>
    public const string LightningBoltOutline = "\U000F140C";

    /// <summary>The <c>mdi-linkedin</c> icon's glyph.</summary>
    public const string Linkedin = "\U000F033B";

    /// <summary>The <c>mdi-loading</c> icon's glyph.</summary>
    public const string Loading = "\U000F0772";

    /// <summary>The <c>mdi-magnify</c> icon's glyph.</summary>
    public const string Magnify = "\U000F0349";

    /// <summary>The <c>mdi-menu</c> icon's glyph.</summary>
    public const string Menu = "\U000F035C";

    /// <summary>The <c>mdi-message-alert</c> icon's glyph.</summary>
    public const string MessageAlert = "\U000F0362";

    /// <summary>The <c>mdi-minus-circle-outline</c> icon's glyph.</summary>
    public const string MinusCircleOutline = "\U000F0377";

    /// <summary>The <c>mdi-open-in-new</c> icon's glyph.</summary>
    public const string OpenInNew = "\U000F03CC";

    /// <summary>The <c>mdi-party-popper</c> icon's glyph.</summary>
    public const string PartyPopper = "\U000F1056";

    /// <summary>The <c>mdi-pencil</c> icon's glyph.</summary>
    public const string Pencil = "\U000F03EB";

    /// <summary>The <c>mdi-play-box-lock-open-outline</c> icon's glyph.</summary>
    public const string PlayBoxLockOpenOutline = "\U000F1A18";

    /// <summary>The <c>mdi-playlist-plus</c> icon's glyph.</summary>
    public const string PlaylistPlus = "\U000F0412";

    /// <summary>The <c>mdi-plus</c> icon's glyph.</summary>
    public const string Plus = "\U000F0415";

    /// <summary>The <c>mdi-plus-circle</c> icon's glyph.</summary>
    public const string PlusCircle = "\U000F0417";

    /// <summary>The <c>mdi-plus-circle-outline</c> icon's glyph.</summary>
    public const string PlusCircleOutline = "\U000F0419";

    /// <summary>The <c>mdi-power</c> icon's glyph.</summary>
    public const string Power = "\U000F0425";

    /// <summary>The <c>mdi-power-plug-off</c> icon's glyph.</summary>
    public const string PowerPlugOff = "\U000F06A6";

    /// <summary>The <c>mdi-radiobox-blank</c> icon's glyph.</summary>
    public const string RadioboxBlank = "\U000F043D";

    /// <summary>The <c>mdi-radiobox-marked</c> icon's glyph.</summary>
    public const string RadioboxMarked = "\U000F043E";

    /// <summary>The <c>mdi-refresh</c> icon's glyph.</summary>
    public const string Refresh = "\U000F0450";

    /// <summary>The <c>mdi-refresh-auto</c> icon's glyph.</summary>
    public const string RefreshAuto = "\U000F18F2";

    /// <summary>The <c>mdi-satellite-uplink</c> icon's glyph.</summary>
    public const string SatelliteUplink = "\U000F0909";

    /// <summary>The <c>mdi-select-all</c> icon's glyph.</summary>
    public const string SelectAll = "\U000F0486";

    /// <summary>The <c>mdi-select-remove</c> icon's glyph.</summary>
    public const string SelectRemove = "\U000F17C1";

    /// <summary>The <c>mdi-send-outline</c> icon's glyph.</summary>
    public const string SendOutline = "\U000F1165";

    /// <summary>The <c>mdi-server</c> icon's glyph.</summary>
    public const string Server = "\U000F048B";

    /// <summary>The <c>mdi-server-off</c> icon's glyph.</summary>
    public const string ServerOff = "\U000F048F";

    /// <summary>The <c>mdi-server-outline</c> icon's glyph.</summary>
    public const string ServerOutline = "\U000F1C9A";

    /// <summary>The <c>mdi-shield-account</c> icon's glyph.</summary>
    public const string ShieldAccount = "\U000F088F";

    /// <summary>The <c>mdi-speedometer</c> icon's glyph.</summary>
    public const string Speedometer = "\U000F04C5";

    /// <summary>The <c>mdi-stethoscope</c> icon's glyph.</summary>
    public const string Stethoscope = "\U000F04D9";

    /// <summary>The <c>mdi-sword-cross</c> icon's glyph.</summary>
    public const string SwordCross = "\U000F0787";

    /// <summary>The <c>mdi-television</c> icon's glyph.</summary>
    public const string Television = "\U000F0502";

    /// <summary>The <c>mdi-television-play</c> icon's glyph.</summary>
    public const string TelevisionPlay = "\U000F0ECF";

    /// <summary>The <c>mdi-timer-lock-open-outline</c> icon's glyph.</summary>
    public const string TimerLockOpenOutline = "\U000F1AD6";

    /// <summary>The <c>mdi-timer-sand</c> icon's glyph.</summary>
    public const string TimerSand = "\U000F051F";

    /// <summary>The <c>mdi-transit-connection-variant</c> icon's glyph.</summary>
    public const string TransitConnectionVariant = "\U000F0D3D";

    /// <summary>The <c>mdi-update</c> icon's glyph.</summary>
    public const string Update = "\U000F06B0";

    /// <summary>The <c>mdi-web</c> icon's glyph.</summary>
    public const string Web = "\U000F059F";
}
