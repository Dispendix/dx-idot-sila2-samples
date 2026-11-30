using System.Globalization;
using System.Text;

/// <summary>
/// A protocol in the I.DOT CSV format: an optional "sep=," line, a protocol information line, a protocol settings line
/// (e.g. "DispenseToWaste=True,DispenseToWasteCycles=3,..."), the column header and one row per dispensing step.
/// </summary>
public sealed class CsvProtocol
{
    private CsvProtocol(char separator, List<string> headerLines, string[] columns, List<string[]> steps)
    {
        Separator = separator;
        HeaderLines = headerLines;
        Columns = columns;
        Steps = steps;
    }

    public char Separator { get; }

    /// <summary>All lines up to and including the column header. They are written unchanged by <see cref="Save"/>.</summary>
    public IReadOnlyList<string> HeaderLines { get; }

    public string[] Columns { get; }

    /// <summary>The dispensing steps. Every row has at least as many fields as there are <see cref="Columns"/>.</summary>
    public IReadOnlyList<string[]> Steps { get; }

    public static CsvProtocol Load(string path)
    {
        string[] lines = File.ReadAllLines(path);

        char separator = ',';
        int headerIndex = -1;
        string[] columns = Array.Empty<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("sep=", StringComparison.OrdinalIgnoreCase) && lines[i].Length > 4)
            {
                separator = lines[i][4];
                continue;
            }

            string[] fields = SplitLine(lines[i], separator);
            if (fields.Contains("Source Well") && fields.Contains("Target Well"))
            {
                headerIndex = i;
                columns = fields;
                break;
            }
        }

        if (headerIndex < 0)
        {
            throw new InvalidDataException($"{path} has no column header with 'Source Well' and 'Target Well' columns.");
        }

        var steps = new List<string[]>();
        foreach (string line in lines.Skip(headerIndex + 1))
        {
            string[] fields = SplitLine(line, separator);
            bool isEmpty = fields.All(string.IsNullOrWhiteSpace);
            bool isRepeatedHeader = fields.SequenceEqual(columns);
            if (isEmpty || isRepeatedHeader)
            {
                continue;
            }

            if (fields.Length < columns.Length)
            {
                Array.Resize(ref fields, columns.Length);
                for (int i = 0; i < fields.Length; i++)
                {
                    fields[i] ??= string.Empty;
                }
            }

            steps.Add(fields);
        }

        return new CsvProtocol(separator, lines.Take(headerIndex + 1).ToList(), columns, steps);
    }

    /// <summary>Index of the column with this exact name, or -1.</summary>
    public int GetColumn(string name) => Array.FindIndex(Columns, c => c.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Index of the first column whose name starts with this text (e.g. "Volume" for "Volume [uL]"), or -1.</summary>
    public int FindColumn(string prefix) => Array.FindIndex(Columns, c => c.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>A value of the protocol settings line, e.g. GetSetting("DispenseToWasteCycles") returns "3".</summary>
    public string? GetSetting(string key)
    {
        foreach (string line in HeaderLines)
        {
            foreach (string field in SplitLine(line, Separator))
            {
                int equals = field.IndexOf('=');
                if (equals > 0 && field[..equals].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    return field[(equals + 1)..].Trim();
                }
            }
        }

        return null;
    }

    /// <summary>Writes the header of this protocol with the given steps, keeping the UTF-8 BOM that the I.DOT CSV files use.</summary>
    public void Save(string path, IEnumerable<string[]> steps)
    {
        IEnumerable<string> lines = HeaderLines.Concat(steps.Select(fields => JoinLine(fields, Separator)));
        File.WriteAllLines(path, lines, new UTF8Encoding(true));
    }

    /// <summary>Parses a volume field. The I.DOT accepts both "." and "," as decimal separator.</summary>
    public static double ParseVolume(string value) =>
        double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double volume) ? volume : 0;

    public static string FormatVolume(double volume) => volume.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Brings well names into one format, so "A01" from a CSV protocol and "A1" match.</summary>
    public static string NormalizeWell(string well)
    {
        string trimmed = well.Trim().ToUpperInvariant();
        int letters = 0;
        while (letters < trimmed.Length && char.IsLetter(trimmed[letters]))
        {
            letters++;
        }

        return letters > 0 && int.TryParse(trimmed[letters..], out int column) ? $"{trimmed[..letters]}{column}" : trimmed;
    }

    private static string[] SplitLine(string line, char separator)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = false;
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == separator)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString());
        return fields.ToArray();
    }

    private static string JoinLine(IEnumerable<string> fields, char separator) =>
        string.Join(separator, fields.Select(f => f.IndexOf(separator) >= 0 || f.Contains('"') ? $"\"{f.Replace("\"", "\"\"")}\"" : f));
}
