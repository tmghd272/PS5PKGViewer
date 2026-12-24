using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace PS5PKGReader
{
    /// <summary>Reads a PS5 trophy set (trophy00.ucp): a table of files holding JSON and PNG icons.</summary>
    public sealed class TrophyFile
    {
        public sealed record Trophy(string Id, string Name, string Detail, string Grade, bool Hidden, byte[]? Icon);

        public string Title { get; private set; } = "";
        public List<Trophy> Trophies { get; } = [];

        public static TrophyFile Read(byte[] data)
        {
            if (data.Length < 0x60 || BinaryPrimitives.ReadUInt32BigEndian(data) != 0xB228C60A)
                throw new InvalidDataException("This trophy file cannot be read.");

            uint Count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16));
            uint EntrySize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
            if (EntrySize < 48 || EntrySize > 4096 || 0x60 + (long)Count * EntrySize > data.Length)
                throw new InvalidDataException("This trophy file is damaged.");

            var Files = new Dictionary<string, (int Offset, int Length)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Count; i++)
            {
                var Entry = data.AsSpan(0x60 + i * (int)EntrySize, (int)EntrySize);
                int End = Entry[..32].IndexOf((byte)0);
                string Name = Encoding.UTF8.GetString(Entry[..(End < 0 ? 32 : End)]);
                ulong Offset = BinaryPrimitives.ReadUInt64BigEndian(Entry[32..]);
                ulong Length = BinaryPrimitives.ReadUInt64BigEndian(Entry[40..]);
                if (Offset <= (ulong)data.Length && Length <= (ulong)data.Length - Offset)
                    Files[Name] = ((int)Offset, (int)Length);
            }

            byte[]? Get(string name) => Files.TryGetValue(name, out var F) ? data.AsSpan(F.Offset, F.Length).ToArray() : null;
            JsonDocument? Json(string name) => Get(name) is { } Bytes ? JsonDocument.Parse(Encoding.UTF8.GetString(Bytes).TrimStart('\uFEFF').TrimEnd('\0')) : null;
            static string Text(JsonElement element, string name) =>
                element.TryGetProperty(name, out var V) && V.ValueKind == JsonValueKind.String ? V.GetString() ?? "" : "";

            using var Config = Json("tropconf.json") ?? throw new InvalidDataException("This trophy file has no trophy list.");

            // English first, then the set's own default language
            using var Meta = Json("tropmeta_en-US.json")
                ?? Json($"tropmeta_{Text(Config.RootElement, "defaultLanguage")}.json")
                ?? Json(Files.Keys.FirstOrDefault(k => k.StartsWith("tropmeta_", StringComparison.OrdinalIgnoreCase)) ?? "");

            var Result = new TrophyFile();
            var Names = new Dictionary<string, (string Name, string Detail)>();
            if (Meta != null && Meta.RootElement.TryGetProperty("metadata", out var Metadata))
            {
                if (Metadata.TryGetProperty("titleMetadata", out var TitleData))
                    Result.Title = Text(TitleData, "name");
                if (Metadata.TryGetProperty("trophyMetadata", out var List))
                    foreach (var Item in List.EnumerateArray())
                        Names[Text(Item, "id")] = (Text(Item, "name"), Text(Item, "detail"));
            }

            foreach (var Item in Config.RootElement.GetProperty("trophies").EnumerateArray())
            {
                string Id = Text(Item, "id");
                Names.TryGetValue(Id, out var Info);
                string Grade = Text(Item, "grade") switch { "P" => "Platinum", "G" => "Gold", "S" => "Silver", "B" => "Bronze", var Other => Other };
                bool Hidden = Item.TryGetProperty("hidden", out var H) && H.ValueKind == JsonValueKind.True;
                Result.Trophies.Add(new Trophy(Id, Info.Name ?? "", Info.Detail ?? "", Grade, Hidden, Get($"trop{Id}.png")));
            }
            return Result;
        }
    }
}
