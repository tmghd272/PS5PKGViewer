using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LibProsperoPkg.PFS;
using LibProsperoPkg.PKG;
using static PS5PKGReader.PKGReader;

namespace PS5PKGReader
{
    /// <summary>Lists the game files inside a fake package's inner image (names and sizes).</summary>
    public static class FpkgReader
    {
        // the passcode that opened each package, so exporting does not search again
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Opened = new();

        private static string SettingsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PS5PKGReader");
        private static string PasscodesPath => Path.Combine(SettingsFolder, "passcodes.txt");
        private static string ReadOffPath => Path.Combine(SettingsFolder, "skip-encrypted");

        /// <summary>Whether encrypted contents are read when a package is opened.</summary>
        public static bool ReadEncrypted
        {
            get => !File.Exists(ReadOffPath);
            set
            {
                try
                {
                    Directory.CreateDirectory(SettingsFolder);
                    if (value) File.Delete(ReadOffPath);
                    else File.WriteAllText(ReadOffPath, "");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public static string PasscodesFile => PasscodesPath;

        /// <summary>Passcodes added by the user, one per line.</summary>
        public static List<string> LoadPasscodes()
        {
            try
            {
                return File.Exists(PasscodesPath)
                    ? File.ReadAllLines(PasscodesPath).Select(l => l.Trim()).Where(l => l.Length == 32).Distinct().ToList()
                    : [];
            }
            catch (IOException) { return []; }
            catch (UnauthorizedAccessException) { return []; }
        }

        public static void SavePasscodes(IEnumerable<string> passcodes)
        {
            Directory.CreateDirectory(SettingsFolder);
            File.WriteAllLines(PasscodesPath, passcodes);
            Opened.Clear();
        }

        // the user's passcodes first, then 32 of the same character: 0, 1, f, F and the other hex digits
        private static IEnumerable<string> Candidates()
            => LoadPasscodes().Concat("01fF23456789abcdeABCDE".Select(c => new string(c, 32))).Distinct();

        private const uint FirstId = 0xE000;

        /// <summary>True for entries from the inner image (as opposed to the package's own entries).</summary>
        public static bool IsInnerEntry(PS5PKG.MetaPKGEntry entry) => entry.Id >= FirstId;

        /// <summary>Exports inner-image entries. Returns how many could not be written.</summary>
        public static int Export(string pkgPath, IReadOnlyDictionary<string, string> outputByName,
            Func<Stream, Stream>? wrapOutput = null)
        {
            if (!Opened.ContainsKey(pkgPath))
                ListFiles(pkgPath);
            return ProsperoPackageExtractor.ExportFiles(
                pkgPath, ProsperoExtractionKey.FromPasscode(Opened[pkgPath]), outputByName, wrapOutput: wrapOutput);
        }

        /// <summary>The passcode that opened a package. Empty if its contents were not read.</summary>
        public static string PasscodeText(string pkgPath) => Opened.TryGetValue(pkgPath, out var Passcode) ? Passcode : "";

        private static IReadOnlyList<ProsperoExtractedEntry> Open(string pkgPath, List<string> log)
        {
            ProsperoExtractionException? Rejected = null;
            foreach (var Passcode in Candidates())
            {
                try
                {
                    var Entries = ProsperoPackageExtractor.ListFiles(pkgPath, ProsperoExtractionKey.FromPasscode(Passcode), log.Add);
                    Opened[pkgPath] = Passcode;
                    return Entries;
                }
                catch (ProsperoExtractionException ex) when (ex.Message.Contains("decrypted the outer filesystem"))
                {
                    Rejected = ex;
                }
            }
            try
            {
                ProsperoPackageExtractor.Diagnose(pkgPath, ProsperoExtractionKey.FromPasscode(new string('0', 32)), log.Add);
            }
            catch (Exception ex) { log.Add("report failed: " + ex); }
            throw new ProsperoExtractionException("Could not open the encrypted contents. Check the passcode under Tools > Passcodes.", Rejected!);
        }

        public static List<PS5PKG.MetaPKGEntry> ListFiles(string pkgPath)
        {
            var Log = new List<string> { pkgPath };
            try
            {
                uint NextId = FirstId;
                var Timer = System.Diagnostics.Stopwatch.StartNew();
                var Files = Open(pkgPath, Log)
                    .Select(f => new PS5PKG.MetaPKGEntry { Id = NextId++, Name = f.RelativePath, Offset = f.IsCompressed ? -1 : 0, Size = f.Size })
                    .ToList();
                Log.Add($"listed {Files.Count} files in {Timer.ElapsedMilliseconds} ms");
                return Files;
            }
            catch (Exception ex)
            {
                Log.Add(ex.ToString());
                // show the actual reason in the status bar
                throw new InvalidDataException(ex is ProsperoExtractionException ? ex.Message : ex.GetBaseException().Message, ex);
            }
            finally
            {
                // full details for bug reports, next to the exe
                try
                {
                    // one log per package, so opening another one does not overwrite it
                    var Folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "fpkg-logs")).FullName;
                    File.WriteAllLines(Path.Combine(Folder, Path.GetFileNameWithoutExtension(pkgPath) + ".txt"), Log);
                }
                catch { }
            }
        }
    }
}
