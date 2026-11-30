using System.Text;

/// <summary>A part of a multi-plate protocol that uses one source plate and one target plate, as DispenseProtocol requires.</summary>
public sealed record PlatePairProtocol(string SourcePlate, string TargetPlate, string FilePath);

/// <summary>
/// Minimal reader and writer for the I.DOT CSV protocol format: a few header lines (separator, protocol information and
/// settings), the column header and one row per dispensing step. Fields are separated by commas and are not quoted.
/// </summary>
public sealed class CsvProtocol
{
    /// <summary>All lines up to and including the column header. They are written unchanged by <see cref="Save"/>.</summary>
    public List<string> HeaderLines { get; } = new();

    public string[] Columns { get; private set; } = Array.Empty<string>();

    public List<string[]> Steps { get; } = new();

    public static CsvProtocol Load(string path)
    {
        var protocol = new CsvProtocol();
        foreach (string line in File.ReadAllLines(path))
        {
            if (protocol.Columns.Length == 0)
            {
                protocol.HeaderLines.Add(line);
                if (line.Contains("Source Well"))
                {
                    protocol.Columns = line.Split(',');
                }
            }
            else if (line.Trim(',', ' ').Length > 0)
            {
                protocol.Steps.Add(line.Split(','));
            }
        }

        if (protocol.Columns.Length == 0)
        {
            throw new InvalidDataException($"{path} has no column header.");
        }

        return protocol;
    }

    /// <summary>Writes the header lines of this protocol with the given steps, with the UTF-8 BOM the I.DOT CSV files use.</summary>
    public void Save(string path, IEnumerable<string[]> steps) =>
        File.WriteAllLines(path, HeaderLines.Concat(steps.Select(step => string.Join(',', step))), new UTF8Encoding(true));

    /// <summary>Index of a column, e.g. Column("Volume [uL]").</summary>
    public int Column(string name)
    {
        int index = Array.FindIndex(Columns, column => column.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : throw new InvalidDataException($"The protocol has no '{name}' column.");
    }

    /// <summary>
    /// Splits a protocol with several source and/or target plates into one protocol per source plate and target plate pair,
    /// in the order each pair first appears in the file. The parts are written next to the original as "&lt;name&gt;_part1.csv",
    /// "&lt;name&gt;_part2.csv", ... and keep its header lines and the order of its steps.
    /// </summary>
    public static List<PlatePairProtocol> SplitByPlates(string protocolPath)
    {
        CsvProtocol protocol = Load(protocolPath);
        int[] source = { protocol.Column("Source Plate"), protocol.Column("Source Plate Type"), protocol.Column("Source Plate Barcode") };
        int[] target = { protocol.Column("Target Plate"), protocol.Column("Target Plate Type"), protocol.Column("Target Plate Barcode") };
        // The I.DOT treats the same target plate with another waste well as another plate
        int wasteWell = protocol.Column("Waste Well");

        string Plate(string[] step, int[] columns) =>
            $"{step[columns[0]]} ({step[columns[1]]}{(step[columns[2]].Length > 0 ? $", barcode {step[columns[2]]}" : "")})";

        string baseName = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(protocolPath))!, Path.GetFileNameWithoutExtension(protocolPath));

        // GroupBy keeps the order in which the pairs first appear, and the order of the steps within each pair
        return protocol.Steps
            .GroupBy(step => (Source: Plate(step, source), Target: Plate(step, target), WasteWell: step[wasteWell]))
            .Select((pair, i) =>
            {
                string partPath = $"{baseName}_part{i + 1}.csv";
                protocol.Save(partPath, pair);
                return new PlatePairProtocol(pair.Key.Source, pair.Key.Target, partPath);
            })
            .ToList();
    }
}
