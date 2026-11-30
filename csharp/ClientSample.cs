using System.Globalization;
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
    /// Re-dispenses the droplets that drop detection reported as missed in the last DispenseProtocol run, like
    /// "Complete missed droplets" in I.DOT Assay Studio. The missed volume of a step is
    /// TargetVolume / TargetDropCount * (TargetDropCount - DetectedDropCount). A copy of the protocol with only these steps
    /// and their missed volume is written next to it ("&lt;name&gt;_redispense.csv") and dispensed.
    ///
    /// Call this right after a successful DispenseProtocol run, while the plates are still loaded. To retry again, call it again.
    /// </summary>
    /// <returns>True when nothing was missed or the redispense run finished without errors.</returns>
    public async Task<bool> RedispenseMissedDrops(string protocolFilePath)
    {
        try
        {
            var results = _dispensingServiceClient
                .DropDetectionResult(new DispensingService.DropDetectionResult_Parameters())
                .DropDetectionResults
                .Select(res => res.DropDetectionResult)
                .ToList();

            // With drop detection switched off no droplet is detected at all. Don't dispense the whole protocol again.
            if (results.All(res => res.DetectedDropCount.Value == 0))
            {
                Console.WriteLine("Redispense: no droplet was detected at all. Is drop detection switched on? Nothing is redispensed.");
                return false;
            }

            // Missed volume in nL per "source well => target well"
            Dictionary<string, double> missedVolumes = results
                .Where(res => res.DetectedDropCount.Value < res.TargetDropCount.Value)
                .GroupBy(res => $"{res.SourceWell.Value.Trim()} => {res.TargetWell.Value.Trim()}")
                .ToDictionary(group => group.Key, group => group.Sum(res =>
                    res.TargetVolume.Value / res.TargetDropCount.Value * (res.TargetDropCount.Value - res.DetectedDropCount.Value)));
            if (missedVolumes.Count == 0)
            {
                Console.WriteLine("Redispense: no missed droplets.");
                return true;
            }

            // Copy the steps with missed droplets, with the missed volume and, as in Assay Studio, no additional volume
            CsvProtocol protocol = CsvProtocol.Load(protocolFilePath);
            int sourceWell = protocol.Column("Source Well");
            int targetWell = protocol.Column("Target Well");
            int volume = protocol.Column("Volume [uL]");
            int additionalVolume = protocol.Column("Additional Volume Per Source Well");
            var redispenseSteps = new List<string[]>();
            Console.WriteLine("Redispense: dispensing the missed droplets:");
            foreach (string[] step in protocol.Steps)
            {
                string wells = $"{step[sourceWell].Trim()} => {step[targetWell].Trim()}";
                if (missedVolumes.Remove(wells, out double missedVolumeNl))
                {
                    string[] redispenseStep = (string[])step.Clone();
                    redispenseStep[volume] = (missedVolumeNl / 1000).ToString("0.######", CultureInfo.InvariantCulture); // nL -> uL
                    redispenseStep[additionalVolume] = "0";
                    redispenseSteps.Add(redispenseStep);
                    Console.WriteLine($"  {wells}: {missedVolumeNl:0.##}nL");
                }
            }

            string redispensePath = Path.ChangeExtension(protocolFilePath, null) + "_redispense.csv";
            protocol.Save(redispensePath, redispenseSteps);
            return await DispenseProtocol(redispensePath, false);
        }
        catch (Exception e)
        {
            Console.ForegroundColor = ConsoleColor.DarkRed;
            Console.WriteLine(ErrorHandling.HandleException(e));
            Console.ResetColor();
            return false;
        }
    }

    /// <summary>
    /// Dispenses a protocol with several source and/or target plates, as I.DOT Assay Studio creates them. DispenseProtocol
    /// accepts only one source plate and one target plate, so the protocol is split into one part per plate pair
    /// (see <see cref="CsvProtocol.SplitByPlates"/>), and the parts are dispensed one after the other. Before a part whose plates
    /// differ from the loaded ones, the operator is asked to change them: replace that with your robot or scheduler.
    /// </summary>
    /// <returns>True when all parts were dispensed without errors.</returns>
    public async Task<bool> DispenseMultiPlateProtocol(string protocolFilePath)
    {
        List<PlatePairProtocol> parts = CsvProtocol.SplitByPlates(protocolFilePath);
        string? loadedSourcePlate = null;
        string? loadedTargetPlate = null;

        for (int i = 0; i < parts.Count; i++)
        {
            PlatePairProtocol part = parts[i];
            Console.WriteLine($"Part {i + 1}/{parts.Count}: source plate {part.SourcePlate} => target plate {part.TargetPlate}");

            bool changeSourcePlate = part.SourcePlate != loadedSourcePlate;
            bool changeTargetPlate = part.TargetPlate != loadedTargetPlate;
            if (changeSourcePlate || changeTargetPlate)
            {
                if (changeSourcePlate)
                {
                    await OpenTray("Source");
                    Console.WriteLine($"Insert source plate {part.SourcePlate}.");
                }

                if (changeTargetPlate)
                {
                    await OpenTray("Target");
                    Console.WriteLine($"Insert target plate {part.TargetPlate}.");
                }

                Console.WriteLine("Press Enter when the plates are in place.");
                Console.ReadLine();
                await CloseTray();
                // To check that the right plates are loaded, compare ReadBarcodeOnPlate with the barcodes in the protocol
                loadedSourcePlate = part.SourcePlate;
                loadedTargetPlate = part.TargetPlate;
            }

            if (!await DispenseProtocol(part.FilePath, false))
            {
                Console.WriteLine($"Part {i + 1} did not finish without errors, so the run stops.");
                return false;
            }

            DropDetectionResult();
            await RedispenseMissedDrops(part.FilePath);
        }

        return true;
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
