using System.Collections.Generic;
using System.Linq;

namespace DesignOptions.Common
{
    /// <summary>
    /// The project standards to transfer, one per line, as listed in
    /// Transfer_Project_Standards.txt. The copy deployed next to the add-in DLL wins, so the
    /// list can be edited without a rebuild; the copy embedded in the assembly is the fallback.
    /// Blank lines and lines starting with '#' are ignored.
    /// </summary>
    internal static class TransferStandardsList
    {
        private const string LogTag = "[TransferStandardsList]";
        public const string FileName = "Transfer_Project_Standards.txt";

        /// <summary>Where the list came from on the last <see cref="Load"/>, for reporting.</summary>
        public static string Source { get; private set; } = "(not loaded)";

        public static List<string> Load()
        {
            string beside = Path.Combine(Path.GetDirectoryName(typeof(TransferStandardsList).Assembly.Location) ?? string.Empty, FileName);
            if (File.Exists(beside))
            {
                Source = beside;
                List<string> fromFile = Parse(File.ReadAllLines(beside));
                Debug.WriteLine($"{LogTag} {fromFile.Count} standards from {beside}");
                return fromFile;
            }

            string resource = typeof(TransferStandardsList).Assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(FileName, StringComparison.OrdinalIgnoreCase));
            if (resource == null)
            {
                throw new FileNotFoundException(
                    $"{FileName} was found neither next to the add-in ({beside}) nor embedded in it.");
            }

            Source = "embedded " + FileName;
            using (Stream stream = typeof(TransferStandardsList).Assembly.GetManifestResourceStream(resource))
            using (StreamReader reader = new StreamReader(stream))
            {
                List<string> fromResource = Parse(reader.ReadToEnd().Split('\n'));
                Debug.WriteLine($"{LogTag} {fromResource.Count} standards from embedded resource {resource}");
                return fromResource;
            }
        }

        private static List<string> Parse(IEnumerable<string> lines)
        {
            return lines
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith("#"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
