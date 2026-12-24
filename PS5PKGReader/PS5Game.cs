using IronSoftware.Drawing;

namespace PS5PKGReader
{
    public class PS5Game
    {

        public string? GameTitle { get; set; }

        public string? GameID { get; set; }

        public string? GameSize { get; set; }

        public string? GameRegion { get; set; }

        public string? GameFileOrFolderPath { get; set; }

        public AnyBitmap? GameCoverSource { get; set; }

        public AnyBitmap? GameBackgroundSource { get; set; }

        public byte[]? GameSoundtrackBytes { get; set; }

        public string? GameContentID { get; set; }

        public string? GameCategory { get; set; }

        public string? GameVersion { get; set; }

        public string? GameRequiredFirmware { get; set; }

        public string? DEGameTitle { get; set; }

        public string? FRGameTitle { get; set; }

        public string? ITGameTitle { get; set; }

        public string? ESGameTitle { get; set; }

        public string? JPGameTitle { get; set; }

        public string? GameMasterVersion { get; set; }

        public string? GameSDKVersion { get; set; }

        public string? GamePubToolVersion { get; set; }

        public string? GameVersionFileURI { get; set; }

        // Region comes from the Content ID service prefix, e.g. UP9000-PPSA10662_00-... (U = USA, E = Europe, ...)
        public static string GetGameRegion(string? GameID, string? ContentID = null)
        {
            if (!string.IsNullOrWhiteSpace(ContentID) && ContentID.Length >= 2)
            {
                string Prefix = ContentID.Substring(0, 2).ToUpperInvariant();
                switch (Prefix[0])
                {
                    case 'U': return "USA";
                    case 'E': return "Europe";
                    case 'J': return "Japan";
                    case 'H': return "Asia";
                    case 'K': return "Korea";
                    default: return $"Unknown ({Prefix})";
                }
            }

            // No content ID available: fall back to the disc style title IDs
            if (!string.IsNullOrEmpty(GameID))
            {
                if (GameID.StartsWith("ECAS") || GameID.StartsWith("ELAS"))
                    return "Asia";
                if (GameID.StartsWith("ELJM"))
                    return "Japan";
            }
            return "";
        }

    }

}
