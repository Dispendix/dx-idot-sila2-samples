using System.Globalization;

/// <summary>A plate as the I.DOT identifies it in a CSV protocol: by identifier, plate type and barcode.</summary>
public sealed record CsvPlate(string Identifier, string PlateType, string Barcode)
{
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Barcode) ? $"'{Identifier}' ({PlateType})" : $"'{Identifier}' ({PlateType}, barcode {Barcode})";
}

/// <summary>A part of a protocol that uses only one source plate and one target plate, as DispenseProtocol requires.</summary>
public sealed record PlatePairProtocol(int Number, CsvPlate SourcePlate, CsvPlate TargetPlate, string FilePath, int StepCount);

/// <summary>
/// Splits a CSV protocol with several source and/or target plates, as I.DOT Assay Studio creates them, into protocols with one
/// source plate and one target plate each. DispenseProtocol only accepts protocols with one source and one target plate.
/// </summary>
public static class MultiPlateProtocol
{
    /// <summary>
    /// Groups the steps of <paramref name="protocolPath"/> by source plate and target plate, in the order each pair first appears
    /// in the file, and writes every pair to its own protocol next to the original: "&lt;name&gt;_part1.csv", "&lt;name&gt;_part2.csv", ...
    /// The steps of a pair keep their order, and every part keeps the header and protocol settings of the original.
    /// A protocol that already uses only one plate pair is returned as it is, without writing a file.
    /// </summary>
    public static List<PlatePairProtocol> Split(string protocolPath)
    {
        CsvProtocol protocol = CsvProtocol.Load(protocolPath);
        if (protocol.Steps.Count == 0)
        {
            throw new InvalidDataException($"{protocolPath} has no dispensing steps.");
        }

        int[] targetPlateColumns = GetRequiredColumns(protocol, "Target Plate", "Target Plate Type", "Target Plate Barcode");
        int[] sourcePlateColumns = GetRequiredColumns(protocol, "Source Plate", "Source Plate Type", "Source Plate Barcode");
        // The I.DOT also treats the same target plate with another waste well as another plate
        int wasteWellColumn = protocol.GetColumn("Waste Well");

        // GroupBy keeps the order in which the groups first appear, and the order of the steps within each group
        var platePairs = protocol.Steps
            .GroupBy(step => (
                Source: GetPlate(step, sourcePlateColumns),
                Target: GetPlate(step, targetPlateColumns),
                WasteWell: wasteWellColumn >= 0 ? step[wasteWellColumn].Trim() : string.Empty))
            .Select(group => (group.Key.Source, group.Key.Target, Steps: group.Select(step => (string[])step.Clone()).ToList()))
            .ToList();

        if (platePairs.Count == 1)
        {
            return new List<PlatePairProtocol>
            {
                new(1, platePairs[0].Source, platePairs[0].Target, protocolPath, platePairs[0].Steps.Count)
            };
        }

        AdjustAdditionalVolumes(protocol, platePairs.Select(pair => (pair.Source, pair.Steps)).ToList(), sourcePlateColumns);

        string folder = Path.GetDirectoryName(Path.GetFullPath(protocolPath)) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(protocolPath);
        var parts = new List<PlatePairProtocol>();
        for (int i = 0; i < platePairs.Count; i++)
        {
            string partPath = Path.Combine(folder, $"{name}_part{i + 1}.csv");
            protocol.Save(partPath, platePairs[i].Steps);
            parts.Add(new PlatePairProtocol(i + 1, platePairs[i].Source, platePairs[i].Target, partPath, platePairs[i].Steps.Count));
        }

        return parts;
    }

    /// <summary>
    /// The I.DOT calculates the fill volume of a source well as the volume the protocol dispenses from it, plus the
    /// "Additional Volume Per Source Well", plus the dispense-to-waste volume. When a source well is used by several parts,
    /// it holds more liquid in the earlier parts than these parts dispense. That remaining volume is added to the
    /// additional volume of the earlier parts. Dispense-to-waste runs again in every later part and takes liquid that
    /// the original protocol did not plan for, so it is subtracted. The I.DOT uses the fill volume for the I.DOT L.
    /// </summary>
    private static void AdjustAdditionalVolumes(CsvProtocol protocol, List<(CsvPlate Source, List<string[]> Steps)> parts, int[] sourcePlateColumns)
    {
        int additionalVolumeColumn = protocol.FindColumn("Additional Volume");
        if (additionalVolumeColumn < 0)
        {
            return;
        }

        int sourceWellColumn = GetRequiredColumns(protocol, "Source Well")[0];
        int volumeColumn = protocol.FindColumn("Volume");
        if (volumeColumn < 0)
        {
            throw new InvalidDataException("The protocol has no 'Volume [uL]' column.");
        }

        // Dispense-to-waste volume per source well and run, in µL. The protocol setting is in liters.
        double dispenseToWasteVolume = 0;
        if (bool.TryParse(protocol.GetSetting("DispenseToWaste"), out bool dispenseToWaste) && dispenseToWaste &&
            int.TryParse(protocol.GetSetting("DispenseToWasteCycles"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cycles))
        {
            dispenseToWasteVolume = cycles * CsvProtocol.ParseVolume(protocol.GetSetting("DispenseToWasteVolume") ?? "0") * 1e6;
        }

        // Like the I.DOT, use the additional volume of the first step of a source well in the original protocol
        var originalAdditionalVolumes = new Dictionary<(CsvPlate, string), double>();
        foreach (string[] step in protocol.Steps)
        {
            var well = (GetPlate(step, sourcePlateColumns), CsvProtocol.NormalizeWell(step[sourceWellColumn]));
            originalAdditionalVolumes.TryAdd(well, CsvProtocol.ParseVolume(step[additionalVolumeColumn]));
        }

        // Volume dispensed from each source well in each part
        var volumesPerPart = parts
            .Select(part => part.Steps
                .GroupBy(step => (part.Source, CsvProtocol.NormalizeWell(step[sourceWellColumn])))
                .ToDictionary(well => well.Key, well => well.Sum(step => CsvProtocol.ParseVolume(step[volumeColumn]))))
            .ToList();

        for (int part = 0; part < parts.Count; part++)
        {
            foreach (var well in volumesPerPart[part].Keys)
            {
                double volumeForLaterParts = volumesPerPart.Skip(part + 1).Sum(volumes => volumes.GetValueOrDefault(well));
                int earlierParts = volumesPerPart.Take(part).Count(volumes => volumes.ContainsKey(well));
                if (volumeForLaterParts == 0 && earlierParts == 0)
                {
                    continue;
                }

                double additionalVolume = originalAdditionalVolumes[well] + volumeForLaterParts - earlierParts * dispenseToWasteVolume;
                if (additionalVolume < 0)
                {
                    Console.ForegroundColor = ConsoleColor.DarkYellow;
                    Console.WriteLine($"Source well {well.Item2} of source plate {well.Item1}: dispense-to-waste runs again in part {part + 1}. " +
                                      $"If the well is filled for the original protocol, it holds about {-additionalVolume:0.###}uL less than that part expects, so fill it with that much extra.");
                    Console.ResetColor();
                    additionalVolume = 0;
                }

                foreach (string[] step in parts[part].Steps.Where(step => CsvProtocol.NormalizeWell(step[sourceWellColumn]) == well.Item2))
                {
                    step[additionalVolumeColumn] = CsvProtocol.FormatVolume(additionalVolume);
                }
            }
        }
    }

    private static CsvPlate GetPlate(string[] step, int[] plateColumns) =>
        new(step[plateColumns[0]].Trim(), step[plateColumns[1]].Trim(), step[plateColumns[2]].Trim());

    private static int[] GetRequiredColumns(CsvProtocol protocol, params string[] names)
    {
        int[] columns = names.Select(protocol.GetColumn).ToArray();
        string[] missing = names.Where((_, i) => columns[i] < 0).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidDataException($"The protocol has no {string.Join(", ", missing.Select(m => $"'{m}'"))} column.");
        }

        return columns;
    }
}
