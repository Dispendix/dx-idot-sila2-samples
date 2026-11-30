using System.Xml;
using System.Xml.Linq;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;
using Sila2.Org.Silastandard;
using SiLA2.Utils.gRPC;
using Abortprocesscontroller = Sila2.Dx.Idot.Sila.Dispensing.Abortprocesscontroller.V1;
using Barcodereaderservice = Sila2.Dx.Idot.Sila.Dispensing.Barcodereaderservice.V1;
using DispensingService = Sila2.Dx.Idot.Sila.Dispensing.Dispensingservice.V1;
using InitializationController = Sila2.Dx.Idot.Sila.Dispensing.Initializationcontroller.V1;
using Instrumentstatusprovider = Sila2.Dx.Idot.Sila.Dispensing.Instrumentstatusprovider.V1;
using PlateLoadingController = Sila2.Dx.Idot.Sila.Dispensing.Platetraycontroller.V1;
using ShutdownController = Sila2.Dx.Idot.Sila.Dispensing.Shutdowncontroller.V1;
using SiLAService = Sila2.Org.Silastandard.Core.Silaservice.V1;
using Boolean = Sila2.Org.Silastandard.Boolean;
using Microsoft.Extensions.DependencyInjection;
using Sila2.Org.Silastandard.Core.Errorrecoveryservice.V2;
using SiLA2.Server.Utils;
using String = Sila2.Org.Silastandard.String;
using Sila2.Dx.Idot.Sila.Dispensing.Platetraycontroller.V1;

public class ClientSample
{
    // Definition of all ávailable IDOT API client service
    private readonly DispensingService.DispensingService.DispensingServiceClient _dispensingServiceClient;
    private readonly InitializationController.InitializationController.InitializationControllerClient _initializationControllerClient;
    private readonly Abortprocesscontroller.AbortProcessController.AbortProcessControllerClient _abortProcessControllerClient;
    private readonly Barcodereaderservice.BarcodeReaderService.BarcodeReaderServiceClient _barcodeReaderServiceClient;
    private readonly Instrumentstatusprovider.InstrumentStatusProvider.InstrumentStatusProviderClient _instrumentStatusProviderClient;
    private readonly PlateLoadingController.PlateTrayController.PlateTrayControllerClient _plateTrayControllerClient;
    private readonly ShutdownController.ShutdownController.ShutdownControllerClient _shutdownControllerClient;
    private readonly ErrorRecoveryService.ErrorRecoveryServiceClient _errorRecoveryClient;
    private readonly SiLAService.SiLAService.SiLAServiceClient _siLAServiceClient;
    private static IConfigurationRoot? _configuration;

    public ClientSample()
    {
        // Sample csv protocol
        string filePath = $"{AppDomain.CurrentDomain.BaseDirectory}Resources{Path.DirectorySeparatorChar}TestSila.csv";
        GrpcChannel serverChannel = FindServerChannel().Result;

        // Initialize client services
        _initializationControllerClient = new InitializationController.InitializationController.InitializationControllerClient(serverChannel);
        _dispensingServiceClient = new DispensingService.DispensingService.DispensingServiceClient(serverChannel);
        _abortProcessControllerClient = new Abortprocesscontroller.AbortProcessController.AbortProcessControllerClient(serverChannel);
        _barcodeReaderServiceClient = new Barcodereaderservice.BarcodeReaderService.BarcodeReaderServiceClient(serverChannel);
        _instrumentStatusProviderClient = new Instrumentstatusprovider.InstrumentStatusProvider.InstrumentStatusProviderClient(serverChannel);
        _plateTrayControllerClient = new PlateLoadingController.PlateTrayController.PlateTrayControllerClient(serverChannel);
        _shutdownControllerClient = new ShutdownController.ShutdownController.ShutdownControllerClient(serverChannel);
        _errorRecoveryClient = new ErrorRecoveryService.ErrorRecoveryServiceClient(serverChannel);

        _siLAServiceClient = new SiLAService.SiLAService.SiLAServiceClient(serverChannel);

        try
        {
            var serverVersion = _siLAServiceClient.Get_ServerVersion(new SiLAService.Get_ServerVersion_Parameters());
            Console.WriteLine($"Server Service Version: {serverVersion}");
        }
        catch (Exception e)
        {
            Console.WriteLine("I.DOT SiLA2 client sample can not connect to the I.DOT SiLA2 server: " + e.Message);
            return;
        }

        // Initialize device and execute sample protocol
        InitIDotDevice(true).Wait();

        // To dispense a protocol with several source and/or target plates instead, use:
        // DispenseMultiPlateProtocol($"{AppDomain.CurrentDomain.BaseDirectory}Resources{Path.DirectorySeparatorChar}TestSilaMultiPlate.csv").Wait();

        int i = 1;
        while (true)
        {
            Console.WriteLine("******************************************Executing   " + i + "*************************************************************");
            OpenTray("Source").Wait();
            OpenTray("Target").Wait();
            CloseTray().Wait();
            bool dispensed = DispenseProtocol(filePath, false).Result;
            CheckStatus("Idle");
            DropDetectionResult();
            if (dispensed)
            {
                // Complete the missed droplets while the plates of this run are still loaded
                RedispenseMissedDrops(filePath).Wait();
            }
            i += 1;
        }
    }

    /// <summary>
    /// This function is responsible for finding the server. By calling SearchForServers function it tries to discover the server first,
    /// and if a server doesn’t detect will try to connect to the server with the IP and port by calling GetChannel SiLA 2 function.
    /// </summary>
    /// <returns></returns>
    internal async Task<GrpcChannel> FindServerChannel()
    {
        GrpcChannel serverChannel;

        IConfigurationBuilder? configBuilder = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", true, true);
        _configuration = configBuilder.Build();
        string? fqhn = _configuration["Connection:FQHN"];
        int port = _configuration.GetValue<int>("Connection:Port");

        var clientSetup = new SiLA2.Client.Configurator(_configuration, new string[] { });
        Console.WriteLine("Starting Server Discovery...");

        var serverMap = await clientSetup.SearchForServers();

        var serverType = "IDot SiLA2 Server";
        var server = serverMap.Values.FirstOrDefault(x => x.ServerType == serverType);
        if (server != null)
        {
            Console.WriteLine($"Connecting to {server}");
            serverChannel = await clientSetup.GetChannel(server.Address, server.Port, acceptAnyServerCertificate: true);
        }
        else
        {
            Console.WriteLine($"No connection automatically discovered. Using Server-URI '{fqhn}:{port}' from appSettings.config");
            serverChannel = await clientSetup.ServiceProvider.GetService<IGrpcChannelProvider>()?.GetChannel(fqhn, port, true)!;
        }

        return serverChannel;
    }

    /// <summary>
    /// This is a helper function to query and wait for a execution command
    /// </summary>
    /// <param name="executionInfo">main executed command stream info output</param>
    /// <returns></returns>
    protected async Task WaitForExecutionCommend(AsyncServerStreamingCall<ExecutionInfo> executionInfo)
    {
        IAsyncStreamReader<ExecutionInfo>? responseStream = executionInfo.ResponseStream;
        while (await responseStream.MoveNext(new CancellationToken()))
        {
            if (responseStream.Current.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedSuccessfully ||
                responseStream.Current.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedWithError)
            {
                break;
            }
        }
    }

    /// <summary>
    /// The IDOT device must be restarted after connecting API to the service and initialize the IDOT device to prepare it for executing a protocol 
    /// </summary>
    /// <param name="simulationMod">Switch server to the simulation mod</param>
    /// <returns></returns>
    public async Task InitIDotDevice(bool simulationMod = false)
    {
        try
        {
            CommandConfirmation? commandReset =
                _initializationControllerClient.Reset(new InitializationController.Reset_Parameters
                    { SimulationMode = new Boolean { Value = simulationMod } });

            using (AsyncServerStreamingCall<ExecutionInfo>? call =
                   _initializationControllerClient.Reset_Info(commandReset.CommandExecutionUUID))
            {
                await WaitForExecutionCommend(call);
                _initializationControllerClient.Reset_Result(commandReset.CommandExecutionUUID);
            }

            CommandConfirmation? commandInitialize =
                _initializationControllerClient.Initialize(new InitializationController.Initialize_Parameters());
            using (AsyncServerStreamingCall<ExecutionInfo>? call =
                   _initializationControllerClient.Initialize_Info(commandInitialize.CommandExecutionUUID))
            {
                await WaitForExecutionCommend(call);
                _initializationControllerClient.Initialize_Result(commandInitialize.CommandExecutionUUID);
            }
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
            throw;
        }
    }

    private void CheckStatus(string expectedStatus)
    {
        var instrumentStatus =
            _instrumentStatusProviderClient.Get_InstrumentStatus(new Instrumentstatusprovider.Get_InstrumentStatus_Parameters());
        var ready = false;
        while (!ready)
        {
            if (instrumentStatus.InstrumentStatus.Value == expectedStatus)
            {
                break;
            }

            Console.ForegroundColor = ConsoleColor.DarkMagenta;
            Console.WriteLine($"current I.DOT state {instrumentStatus.InstrumentStatus.Value}.");
            Console.WriteLine($"I.DOT to execute a protocol  should be in the {expectedStatus} state.");
            Console.ResetColor();
            Thread.Sleep(100);

            ready = true;
        }
    }

    public async Task OpenTray(string plateType)
    {
        try
        {
            CheckStatus("Idle");

            var parameters = new EjectTray_Parameters() { PlateTray = new PlateLoadingController.DataType_TrayType() { TrayType = new String() { Value = plateType } } };

            CommandConfirmation? commandEject = _plateTrayControllerClient.EjectTray(parameters);

            using (AsyncServerStreamingCall<ExecutionInfo>? call = _plateTrayControllerClient.EjectTray_Info(commandEject.CommandExecutionUUID))
            {
                await WaitForExecutionCommend(call);
                _plateTrayControllerClient.EjectTray_Result(commandEject.CommandExecutionUUID);
            }
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
            throw;
        }
    }

    public async Task CloseTray()
    {
        try
        {
            CheckStatus("Idle");

            CommandConfirmation? commandRetract = _plateTrayControllerClient.RetractTrays(new RetractTrays_Parameters());

            using (AsyncServerStreamingCall<ExecutionInfo>? call = _plateTrayControllerClient.RetractTrays_Info(commandRetract.CommandExecutionUUID))
            {
                await WaitForExecutionCommend(call);
                _plateTrayControllerClient.RetractTrays_Result(commandRetract.CommandExecutionUUID);
            }
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
            throw;
        }
    }

    /// <summary>
    /// Dispense a CSV protcol
    /// </summary>
    /// <param name="filePath">CSV protocol file path. This file should exist on the server side</param>
    /// <returns>True when the protocol was dispensed without errors, false otherwise.</returns>
    public async Task<bool> DispenseProtocol(string filePath, bool monitorByPooling)
    {
        try
        {
            CheckStatus("Idle");

            //This command runs asynchronously. To query the result or get the execution status you can use the return Command Execution UUID
            CommandExecutionUUID? commandID = _dispensingServiceClient
                .DispenseProtocol(new DispensingService.DispenseProtocol_Parameters()
                {
                    FileNamePath = new Sila2.Org.Silastandard.String() { Value = filePath }
                })
                .CommandExecutionUUID;

            // Wait for command execution to finish if not for series of back to back dispensing
            if (monitorByPooling)
            {
                // wait for the server to execute first
                Console.Write("wait for the server to execute first");
                Thread.Sleep(5000);

                bool dispensingstatus = true;
                while (dispensingstatus)
                {
                    dispensingstatus = _dispensingServiceClient
                        .Get_DispensingStatus(new DispensingService.Get_DispensingStatus_Parameters()).DispensingStatus
                        .Value;
                    Thread.Sleep(200);
                }

                CheckStatus("Busy");
            }
            else
            {
                using (AsyncServerStreamingCall<ExecutionInfo>? call = _dispensingServiceClient.DispenseProtocol_Info(commandID))
                {
                    IAsyncStreamReader<ExecutionInfo>? responseStream = call.ResponseStream;
                    var cancellationToken = new CancellationTokenSource();

                    while (await responseStream.MoveNext(cancellationToken.Token))
                    {
                        // Query the dispense progress status and display it in the console
                        ExecutionInfo? currentExecutionInfo = responseStream.Current;
                        string? message =
                            $"--> Command DispenseProtocol    -status: {currentExecutionInfo.CommandStatus}   -remaining time: {currentExecutionInfo.EstimatedRemainingTime?.Seconds,3:###}s    -progress: {currentExecutionInfo.ProgressInfo.Value}";
                        Console.ForegroundColor = ConsoleColor.DarkMagenta;
                        Console.WriteLine(message);
                        Console.ResetColor();

                        if (currentExecutionInfo.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedSuccessfully ||
                            currentExecutionInfo.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedWithError)
                        {
                            break;
                        }
                    }
                }
            }

            var result = _dispensingServiceClient.DispenseProtocol_Result(commandID);
            string commandResult = result?.DispenseProtocolResult?.Value ?? string.Empty;
            Console.WriteLine(commandResult);
            return IsCommandResultSuccessful(commandResult);
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
            return false;
        }
    }

    /// <summary>
    /// Checks the CommandResult XML returned by DispenseProtocol, e.g. &lt;CommandResult&gt;&lt;HasErrors&gt;false&lt;/HasErrors&gt;...
    /// An empty result means the run did not finish (for example because it was aborted), so it is not treated as successful.
    /// </summary>
    private static bool IsCommandResultSuccessful(string commandResultXml)
    {
        if (string.IsNullOrWhiteSpace(commandResultXml))
        {
            return false;
        }

        try
        {
            string? hasErrors = XDocument.Parse(commandResultXml).Root?.Element("HasErrors")?.Value;
            return bool.TryParse(hasErrors, out bool value) && !value;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// Prints Drop Detection result to the console
    /// </summary>
    public void DropDetectionResult()
    {
        try
        {
            var result = _dispensingServiceClient.DropDetectionResult(new DispensingService.DropDetectionResult_Parameters());
            var misedDrops = result.DropDetectionResults
                .Where(res => res.DropDetectionResult.DetectedDropCount.Value != res.DropDetectionResult.TargetDropCount.Value)
                .ToList();
            if (misedDrops.Any())
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine("Drop Detection Result: Some drops were missed during dispensing.");
                foreach (var misedDrop in misedDrops)
                {
                    var ddResult = misedDrop.DropDetectionResult;
                    Console.WriteLine($"{ddResult.SourceWell.Value} => {ddResult.TargetWell.Value}: {ddResult.DetectedVolume.Value}nL / {ddResult.TargetVolume.Value}nL ({ddResult.DetectedDropCount.Value} / {ddResult.TargetDropCount.Value} drops).");
                }
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.DarkGreen;
                Console.WriteLine("Drop Detection Result: No missed drops detected.");
            }

            Console.ResetColor();
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
        }
    }

    /// <summary>
    /// A source well -> target well pair of the last dispense run with droplets that drop detection did not detect.
    /// </summary>
    private sealed record MissedDropStep(string SourceWell, string TargetWell, double MissedVolumeNl);

    /// <summary>
    /// Re-dispenses the droplets that drop detection reported as missed in the last DispenseProtocol run, like
    /// "Complete missed droplets" in I.DOT Assay Studio.
    ///
    /// For every dispensing step with missed droplets, the missing volume is
    /// TargetVolume / TargetDropCount * (TargetDropCount - DetectedDropCount).
    /// A new CSV protocol that contains only those steps, with the missing volume, is written next to
    /// <paramref name="protocolFilePath"/> and dispensed with DispenseProtocol. A redispense run produces its own drop
    /// detection results, so if droplets are missed again it is repeated, up to <paramref name="maxAttempts"/> times.
    ///
    /// Call this right after the dispense run, before the trays are ejected: the redispense uses the same source wells
    /// and target plate, so the plates must still be loaded and the source wells must still hold enough liquid.
    /// </summary>
    /// <param name="protocolFilePath">
    /// The CSV protocol of the dispense run that missed droplets. The redispense protocol is written to the same folder,
    /// so this client must be able to write to it and, as for DispenseProtocol, the I.DOT must be able to read it.
    /// </param>
    /// <param name="maxAttempts">Maximum number of redispense runs.</param>
    /// <returns>True when no droplets are missing anymore, false otherwise.</returns>
    public async Task<bool> RedispenseMissedDrops(string protocolFilePath, int maxAttempts = 1)
    {
        string protocolFolder = Path.GetDirectoryName(Path.GetFullPath(protocolFilePath)) ?? string.Empty;
        string protocolName = Path.GetFileNameWithoutExtension(protocolFilePath);
        string lastDispensedProtocol = protocolFilePath;

        for (int attempt = 1; ; attempt++)
        {
            List<MissedDropStep>? missedDropSteps = GetMissedDropSteps();
            if (missedDropSteps == null)
            {
                return false;
            }

            if (missedDropSteps.Count == 0)
            {
                Console.ForegroundColor = ConsoleColor.DarkGreen;
                Console.WriteLine("Redispense: no missed droplets.");
                Console.ResetColor();
                return true;
            }

            if (attempt > maxAttempts)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine($"Redispense: droplets are still missing in {missedDropSteps.Count} step(s) after {maxAttempts} redispense run(s).");
                Console.ResetColor();
                return false;
            }

            string redispenseProtocol = Path.Combine(protocolFolder, $"{protocolName}_redispense{attempt}.csv");
            List<MissedDropStep> redispenseSteps = WriteRedispenseProtocol(lastDispensedProtocol, missedDropSteps, redispenseProtocol);
            if (redispenseSteps.Count == 0)
            {
                return false;
            }

            Console.ForegroundColor = ConsoleColor.DarkMagenta;
            Console.WriteLine($"Redispense {attempt}/{maxAttempts}: dispensing {redispenseSteps.Count} step(s) with missed droplets from {redispenseProtocol}");
            foreach (MissedDropStep step in redispenseSteps)
            {
                Console.WriteLine($"  {step.SourceWell} => {step.TargetWell}: {step.MissedVolumeNl:0.##}nL");
            }
            Console.ResetColor();

            if (!await DispenseProtocol(redispenseProtocol, false))
            {
                Console.ForegroundColor = ConsoleColor.DarkRed;
                Console.WriteLine("Redispense: the redispense run did not finish without errors, so it is not repeated.");
                Console.ResetColor();
                return false;
            }

            lastDispensedProtocol = redispenseProtocol;
        }
    }

    /// <summary>
    /// Reads the drop detection results of the last DispenseProtocol run and returns the missed volume per source well -> target well pair.
    /// Returns null when the missed droplets can't be determined.
    /// </summary>
    private List<MissedDropStep>? GetMissedDropSteps()
    {
        try
        {
            var results = _dispensingServiceClient
                .DropDetectionResult(new DispensingService.DropDetectionResult_Parameters())
                .DropDetectionResults
                .Select(res => res.DropDetectionResult)
                .ToList();

            // When drop detection is switched off, no droplet is detected at all. Redispensing would then dispense
            // the whole protocol a second time, so don't guess.
            if (results.Count > 0 && results.All(res => res.DetectedDropCount.Value == 0))
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                Console.WriteLine("Redispense: no droplet was detected in any step. Drop detection may be switched off, or the source wells are empty. Nothing is redispensed.");
                Console.ResetColor();
                return null;
            }

            return results
                .Where(res => res.TargetDropCount.Value > 0 && res.DetectedDropCount.Value < res.TargetDropCount.Value)
                .GroupBy(res => (Source: CsvProtocol.NormalizeWell(res.SourceWell.Value), Target: CsvProtocol.NormalizeWell(res.TargetWell.Value)))
                .Select(group => new MissedDropStep(
                    group.Key.Source,
                    group.Key.Target,
                    group.Sum(res => res.TargetVolume.Value / res.TargetDropCount.Value * (res.TargetDropCount.Value - res.DetectedDropCount.Value))))
                .ToList();
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
            return null;
        }
    }

    /// <summary>
    /// Writes a copy of <paramref name="sourceProtocolPath"/> that keeps its header and protocol settings but only the steps
    /// in <paramref name="missedDropSteps"/>, with the missed volume as the step volume.
    /// </summary>
    /// <returns>The steps that were written. Empty when nothing could be written.</returns>
    private static List<MissedDropStep> WriteRedispenseProtocol(string sourceProtocolPath, List<MissedDropStep> missedDropSteps, string redispenseProtocolPath)
    {
        try
        {
            CsvProtocol protocol = CsvProtocol.Load(sourceProtocolPath);
            int sourceWellColumn = protocol.GetColumn("Source Well");
            int targetWellColumn = protocol.GetColumn("Target Well");
            int volumeColumn = protocol.FindColumn("Volume");
            int additionalVolumeColumn = protocol.FindColumn("Additional Volume");
            if (volumeColumn < 0)
            {
                Console.ForegroundColor = ConsoleColor.DarkRed;
                Console.WriteLine($"Redispense: {sourceProtocolPath} has no 'Volume [uL]' column.");
                Console.ResetColor();
                return new List<MissedDropStep>();
            }

            var stepsToWrite = missedDropSteps.ToDictionary(step => (step.SourceWell, step.TargetWell));
            var writtenSteps = new List<MissedDropStep>();
            var redispenseRows = new List<string[]>();

            foreach (string[] row in protocol.Steps)
            {
                // A pair is written once with the summed missed volume, even if the protocol has several steps for it
                var key = (CsvProtocol.NormalizeWell(row[sourceWellColumn]), CsvProtocol.NormalizeWell(row[targetWellColumn]));
                if (!stepsToWrite.Remove(key, out MissedDropStep? step))
                {
                    continue;
                }

                string[] fields = (string[])row.Clone();
                fields[volumeColumn] = CsvProtocol.FormatVolume(step.MissedVolumeNl / 1000);
                if (additionalVolumeColumn >= 0)
                {
                    // As in Assay Studio, no additional volume is assumed for a redispense
                    fields[additionalVolumeColumn] = "0";
                }

                redispenseRows.Add(fields);
                writtenSteps.Add(step);
            }

            if (stepsToWrite.Count > 0)
            {
                Console.ForegroundColor = ConsoleColor.DarkYellow;
                foreach (MissedDropStep step in stepsToWrite.Values)
                {
                    Console.WriteLine($"Redispense: {step.SourceWell} => {step.TargetWell} is not a step of {sourceProtocolPath}, so its missed droplets are not redispensed.");
                }
                Console.ResetColor();
            }

            if (writtenSteps.Count > 0)
            {
                protocol.Save(redispenseProtocolPath, redispenseRows);
            }

            return writtenSteps;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            Console.WriteLine($"Redispense: could not write the redispense protocol: {e.Message}");
            Console.ResetColor();
            return new List<MissedDropStep>();
        }
    }

    /// <summary>
    /// Dispenses a CSV protocol that uses several source and/or target plates, as I.DOT Assay Studio creates them.
    /// DispenseProtocol only accepts one source plate and one target plate, so the protocol is split into one protocol per
    /// source plate and target plate pair, in the order the pairs first appear in the file (see <see cref="MultiPlateProtocol.Split"/>).
    /// The parts are dispensed one after the other. Before each part, the plates that change are swapped with <see cref="LoadPlates"/>.
    /// After each part, missed droplets are redispensed while its plates are still loaded.
    /// </summary>
    /// <param name="protocolFilePath">
    /// The multi-plate CSV protocol. The parts are written to the same folder, so this client must be able to write to it and,
    /// as for DispenseProtocol, the I.DOT must be able to read it.
    /// </param>
    /// <param name="startAtPart">The part to start with, to continue a run that stopped.</param>
    /// <param name="maxRedispenseAttempts">Maximum number of redispense runs per part. With 0, missed droplets are only reported.</param>
    /// <returns>True when all parts were dispensed without errors and without missed droplets.</returns>
    public async Task<bool> DispenseMultiPlateProtocol(string protocolFilePath, int startAtPart = 1, int maxRedispenseAttempts = 1)
    {
        List<PlatePairProtocol> parts;
        try
        {
            parts = MultiPlateProtocol.Split(protocolFilePath);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            Console.WriteLine($"Multi-plate: could not split {protocolFilePath}: {e.Message}");
            Console.ResetColor();
            return false;
        }

        Console.WriteLine($"Multi-plate: {protocolFilePath} is dispensed in {parts.Count} part(s):");
        foreach (PlatePairProtocol part in parts)
        {
            Console.WriteLine($"  Part {part.Number}: source plate {part.SourcePlate} => target plate {part.TargetPlate}, {part.StepCount} step(s)");
        }

        CsvPlate? loadedSourcePlate = null;
        CsvPlate? loadedTargetPlate = null;
        var partsWithMissedDrops = new List<int>();
        foreach (PlatePairProtocol part in parts.Where(p => p.Number >= startAtPart))
        {
            bool changeSourcePlate = part.SourcePlate != loadedSourcePlate;
            bool changeTargetPlate = part.TargetPlate != loadedTargetPlate;
            if (changeSourcePlate || changeTargetPlate)
            {
                bool loaded;
                try
                {
                    loaded = await LoadPlates(part, changeSourcePlate, changeTargetPlate);
                }
                catch (Exception e)
                {
                    Console.ForegroundColor = ConsoleColor.DarkRed;
                    Console.WriteLine(ErrorHandling.HandleException(e));
                    Console.ResetColor();
                    loaded = false;
                }

                if (!loaded)
                {
                    ReportMultiPlateStop(parts, part, "its plates were not loaded");
                    return false;
                }

                loadedSourcePlate = part.SourcePlate;
                loadedTargetPlate = part.TargetPlate;
            }

            Console.ForegroundColor = ConsoleColor.DarkMagenta;
            Console.WriteLine($"Multi-plate: dispensing part {part.Number}/{parts.Count} from {part.FilePath}");
            Console.ResetColor();
            if (!await DispenseProtocol(part.FilePath, false))
            {
                ReportMultiPlateStop(parts, part, "it did not finish without errors");
                return false;
            }

            DropDetectionResult();
            if (!await RedispenseMissedDrops(part.FilePath, maxRedispenseAttempts))
            {
                partsWithMissedDrops.Add(part.Number);
            }
        }

        if (partsWithMissedDrops.Count > 0)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"Multi-plate: all parts were dispensed, but part(s) {string.Join(", ", partsWithMissedDrops)} may still have missed droplets.");
            Console.ResetColor();
            return false;
        }

        Console.ForegroundColor = ConsoleColor.DarkGreen;
        Console.WriteLine($"Multi-plate: all {parts.Count} part(s) were dispensed.");
        Console.ResetColor();
        return true;
    }

    private static void ReportMultiPlateStop(List<PlatePairProtocol> parts, PlatePairProtocol stoppedPart, string reason)
    {
        Console.ForegroundColor = ConsoleColor.DarkRed;
        Console.WriteLine($"Multi-plate: stopped at part {stoppedPart.Number} because {reason}. Parts before it were dispensed.");
        Console.WriteLine($"To continue, fix the problem and call DispenseMultiPlateProtocol with startAtPart: {stoppedPart.Number}. " +
                          "If the part stopped while dispensing, remove its dispensed steps from its protocol first:");
        foreach (PlatePairProtocol part in parts.Where(p => p.Number >= stoppedPart.Number))
        {
            Console.WriteLine($"  Part {part.Number}: {part.FilePath}");
        }
        Console.ResetColor();
    }

    /// <summary>
    /// Swaps the plates for the next part of a multi-plate run: ejects the trays whose plate changes, asks the operator to put
    /// the plates in, retracts the trays, and checks the barcodes of the new plates when the protocol has barcodes and the
    /// barcode reader is available. A wrong plate is ejected again.
    ///
    /// Override this method to let a robot or scheduler swap the plates instead of an operator.
    /// </summary>
    /// <returns>False to stop the run.</returns>
    protected virtual async Task<bool> LoadPlates(PlatePairProtocol part, bool changeSourcePlate, bool changeTargetPlate)
    {
        while (true)
        {
            if (changeSourcePlate)
            {
                await OpenTray("Source");
            }

            if (changeTargetPlate)
            {
                await OpenTray("Target");
            }

            Console.ForegroundColor = ConsoleColor.Cyan;
            if (changeSourcePlate)
            {
                Console.WriteLine($"Insert source plate {part.SourcePlate}.");
            }

            if (changeTargetPlate)
            {
                Console.WriteLine($"Insert target plate {part.TargetPlate}.");
            }

            Console.WriteLine("Press Enter when the plates are in place, or Esc to stop.");
            Console.ResetColor();
            if (!WaitForEnterOrEscape())
            {
                return false;
            }

            await CloseTray();

            bool sourcePlateIsRight = !changeSourcePlate || await CheckBarcode("Source", part.SourcePlate);
            bool targetPlateIsRight = !changeTargetPlate || await CheckBarcode("Target", part.TargetPlate);
            if (sourcePlateIsRight && targetPlateIsRight)
            {
                return true;
            }

            changeSourcePlate = !sourcePlateIsRight;
            changeTargetPlate = !targetPlateIsRight;
        }
    }

    private static bool WaitForEnterOrEscape()
    {
        while (true)
        {
            ConsoleKey key = Console.ReadKey(intercept: true).Key;
            if (key == ConsoleKey.Enter)
            {
                return true;
            }

            if (key == ConsoleKey.Escape)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Checks that the plate in a tray has the barcode the protocol expects. Passes when the protocol has no barcode for
    /// the plate or the barcode reader is not available.
    /// </summary>
    /// <param name="plateTray">"Source" or "Target".</param>
    private async Task<bool> CheckBarcode(string plateTray, CsvPlate plate)
    {
        if (string.IsNullOrWhiteSpace(plate.Barcode))
        {
            return true;
        }

        bool barcodeReaderAvailable = _barcodeReaderServiceClient
            .Get_BarcodeReaderAvailability(new Barcodereaderservice.Get_BarcodeReaderAvailability_Parameters())
            .BarcodeReaderAvailability.Value;
        if (!barcodeReaderAvailable)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"The barcode reader is not available, so the barcode of the {plateTray.ToLowerInvariant()} plate is not checked.");
            Console.ResetColor();
            return true;
        }

        CommandConfirmation command = _barcodeReaderServiceClient.ReadBarcodeOnPlate(
            new Barcodereaderservice.ReadBarcodeOnPlate_Parameters { PlateTray = new String { Value = plateTray } });
        using (AsyncServerStreamingCall<ExecutionInfo> call = _barcodeReaderServiceClient.ReadBarcodeOnPlate_Info(command.CommandExecutionUUID))
        {
            await WaitForExecutionCommend(call);
        }

        string barcode = _barcodeReaderServiceClient.ReadBarcodeOnPlate_Result(command.CommandExecutionUUID).Barcode.Value;
        if (barcode == plate.Barcode)
        {
            return true;
        }

        Console.ForegroundColor = ConsoleColor.DarkRed;
        Console.WriteLine($"The {plateTray.ToLowerInvariant()} plate has barcode '{barcode}', but this part needs {plate}.");
        Console.ResetColor();
        return false;
    }

    public async Task SetFillVolume(string xmlSchema)
    {
        try
        {
            var instrumentStatus =
                _instrumentStatusProviderClient.Get_InstrumentStatus(new Instrumentstatusprovider.Get_InstrumentStatus_Parameters());
            if (instrumentStatus.InstrumentStatus.Value != "Idle")
            {
                Console.ForegroundColor = ConsoleColor.DarkMagenta;
                Console.WriteLine("I.DOT to execute a protocol  should be in the Idle state.");
                Console.ResetColor();
                return;
            }

            //This command runs asynchronously. To query the result or get the execution status you can use the return Command Execution UUID
            CommandExecutionUUID? commandID = _dispensingServiceClient
                .SetFillVolume(new DispensingService.SetFillVolume_Parameters()
                {
                    FillVolumes = new Sila2.Org.Silastandard.String() { Value = xmlSchema }
                })
                .CommandExecutionUUID;

            // Wait for command execution to finish
            using (AsyncServerStreamingCall<ExecutionInfo>? call = _dispensingServiceClient.SetFillVolume_Info(commandID))
            {
                IAsyncStreamReader<ExecutionInfo>? responseStream = call.ResponseStream;
                var cancellationToken = new CancellationTokenSource();

                while (await responseStream.MoveNext(cancellationToken.Token))
                {
                    // Query the dispense progress status and display it in the console
                    ExecutionInfo? currentExecutionInfo = responseStream.Current;
                    string? message =
                        $"--> Command DispenseProtocol    -status: {currentExecutionInfo.CommandStatus}   -remaining time: {currentExecutionInfo.EstimatedRemainingTime?.Seconds,3:###}s    -progress: {currentExecutionInfo.ProgressInfo.Value}";
                    Console.ForegroundColor = ConsoleColor.DarkMagenta;
                    Console.WriteLine(message);
                    Console.ResetColor();

                    if (currentExecutionInfo.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedSuccessfully ||
                        currentExecutionInfo.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedWithError)
                    {
                        break;
                    }
                }
            }

            _dispensingServiceClient.SetFillVolume_Result(commandID);
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
        }
    }

    public async Task TransferLiquid(string dispenseXmlSchema, bool optimizeDispenseStepOrder)
    {
        try
        {
            var instrumentStatus =
                _instrumentStatusProviderClient.Get_InstrumentStatus(new Instrumentstatusprovider.Get_InstrumentStatus_Parameters());
            if (instrumentStatus.InstrumentStatus.Value != "Idle")
            {
                Console.ForegroundColor = ConsoleColor.DarkMagenta;
                Console.WriteLine("I.DOT to execute a protocol  should be in the Idle state.");
                Console.ResetColor();
                return;
            }

            //This command runs asynchronously. To query the result or get the execution status you can use the return Command Execution UUID
            CommandExecutionUUID? commandID = _dispensingServiceClient
                .TransferLiquid(new DispensingService.TransferLiquid_Parameters()
                {
                    //FileNamePath = new Sila2.Org.Silastandard.String() { Value = filePath }
                    DispenseStepXmlSchema = new String() { Value = dispenseXmlSchema },
                    OptimizeDispenseStepOrder = new Boolean() { Value = optimizeDispenseStepOrder }
                })
                .CommandExecutionUUID;

            // Wait for command execution to finish
            using (AsyncServerStreamingCall<ExecutionInfo>? call = _dispensingServiceClient.TransferLiquid_Info(commandID))
            {
                IAsyncStreamReader<ExecutionInfo>? responseStream = call.ResponseStream;
                var cancellationToken = new CancellationTokenSource();

                while (await responseStream.MoveNext(cancellationToken.Token))
                {
                    // Query the dispense progress status and display it in the console
                    ExecutionInfo? currentExecutionInfo = responseStream.Current;
                    string? message =
                        $"--> Command TransferLiquid   -status: {currentExecutionInfo.CommandStatus}   -remaining time: {currentExecutionInfo.EstimatedRemainingTime?.Seconds,3:###}s    -progress: {currentExecutionInfo.ProgressInfo.Value}";
                    Console.ForegroundColor = ConsoleColor.DarkMagenta;
                    Console.WriteLine(message);
                    Console.ResetColor();

                    if (currentExecutionInfo.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedSuccessfully ||
                        currentExecutionInfo.CommandStatus == ExecutionInfo.Types.CommandStatus.FinishedWithError)
                    {
                        break;
                    }
                }
            }

            DispensingService.TransferLiquid_Responses? response = _dispensingServiceClient.TransferLiquid_Result(commandID);
            Console.WriteLine(response.TransferLiquidResult.Value);
            Console.WriteLine("\n");
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            string error = ErrorHandling.HandleException(e);
            Console.WriteLine(error);
            Console.ResetColor();
            Console.WriteLine("\n");
        }
    }
}